using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side write implementation for Story Lineage (WU42). Inherits the read path via
/// primary-constructor chaining, mirroring <see cref="ServerSeriesWriteService"/>. Ownership rule:
/// requesting/deleting requires owning the <b>source</b> story; approving/rejecting requires owning
/// the <b>target</b> story.
///
/// <para><b>Producer of <c>UserStat.AcknowledgedAsInspirationCount</c> (WU-StatBadgeProducers)</b> —
/// type id 1 ("Inspired By") only, counted toward the TARGET story's author (the person who
/// inspired), guarded against same-author links. Increments on <see cref="ApproveLineageAsync"/>,
/// which only ever answers a Pending request. A self-owned link
/// auto-approves via <see cref="RequestLineageAsync"/> instead, but is always same-author and so never
/// passes the guard, meaning no increment call is needed there. Decrements on
/// <see cref="DeleteLineageAsync"/> only when the row was Approved beforehand — the transition-delta
/// rule (<c>layer2-services.md</c>); <see cref="RejectLineageAsync"/> answers a Pending request, which
/// was never counted.</para>
/// </summary>
public class ServerStoryLineageWriteService(
    ApplicationDbContext writeDb,
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    IActiveUserContext activeUser,
    INotificationProducer notifications,
    IWriteRateLimitService rateLimit,
    ILogger<ServerStoryLineageWriteService> logger)
    : ServerStoryLineageReadService(readDbFactory, activeUser), IStoryLineageWriteService
{
    /// <summary>Type id whose Approved count feeds <c>AcknowledgedAsInspirationCount</c> — matches
    /// the seeded "Inspired By" row (StoryConfigurations.cs).</summary>
    private const short InspiredByTypeId = 1;

    /// <summary>Adjusts the TARGET author's inspiration counter by <paramref name="delta"/>,
    /// guarded to Inspired-By links between two different authors — mirrors
    /// <c>UserStatRecalculator.AcknowledgedAsInspirationCountAgg</c>'s <c>IS DISTINCT FROM</c>
    /// exclusion exactly (a null source author is never "the same" as a real target author).</summary>
    private async Task AdjustInspirationCounterAsync(short typeId, int? targetAuthorId, int? sourceAuthorId, int delta)
    {
        if (typeId != InspiredByTypeId) return;
        if (targetAuthorId is not int realTargetAuthorId) return;
        if (realTargetAuthorId == sourceAuthorId) return; // same-author link — not a real inspiration credit

        await PostCommitCounter.MoveAsync(logger, nameof(UserStat.AcknowledgedAsInspirationCount), realTargetAuthorId, () => writeDb.UserStats
            .Where(us => us.UserId == realTargetAuthorId)
            .ExecuteUpdateAsync(s => s.SetProperty(
                us => us.AcknowledgedAsInspirationCount, us => us.AcknowledgedAsInspirationCount + delta)));
    }

    public async Task RequestLineageAsync(CreateStoryLineageDto dto)
    {
        int userId = RequireAuthenticatedUser();

        List<string> errors = dto.CanSave();
        if (errors.Count > 0) throw new StoryLineageValidationException(errors);

        // Ground truth (write context, no filters) — ownership/existence checks must see everything.
        Story? source = await writeDb.Stories.FirstOrDefaultAsync(s => s.StoryId == dto.SourceStoryId);
        if (source is null)
            throw new StoryLineageValidationException(["The source story could not be found."]);
        if (source.AuthorId != userId)
            throw new UnauthorizedAccessException("You must own the source story to request a lineage link.");

        Story? target = await writeDb.Stories.FirstOrDefaultAsync(s => s.StoryId == dto.TargetStoryId);
        if (target is null)
            throw new StoryLineageValidationException(["The target story could not be found."]);

        // Kind (g) on the TARGET (the source is already ownership-gated above). Without it a request
        // could point at someone's unpublished, rejected or taken-down story and notify its author —
        // and the found-vs-not-found distinction was an oracle across the whole Stories keyspace.
        // Same message as a genuinely missing target (non-disclosure).
        if (target.AuthorId != userId)
        {
            await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();
            if (!await StoryVisibilityGuard.IsStoryVisibleAsync(readDb, ActiveUser, dto.TargetStoryId))
                throw new StoryLineageValidationException(["The target story could not be found."]);
        }

        bool typeExists = await writeDb.StoryLineageTypes.AnyAsync(t => t.RelationshipTypeId == dto.TypeId);
        if (!typeExists)
            throw new StoryLineageValidationException(["The selected lineage type is not valid."]);

        bool selfOwned = target.AuthorId == userId;
        // The same condition as the notification below: a self-owned link auto-approves, and an
        // authorless target has nobody to tell.
        bool notifies = !selfOwned && target.AuthorId is not null;

        DateTime? rejectedRequest = await RejectionShownAsync(dto);

        // Owner ruling: a request that notifies the target's author spends a RepeatRequest token —
        // a first request too, because deleting a Rejected link and asking again leaves no trace of
        // the repeat. Self-owned links never draw the bucket. After validation (what is charged is the
        // notification, known only here) and before the write (security.md §"Write Throttling").
        if (notifies)
            rateLimit.EnsureAllowed(WriteActionKind.RepeatRequest, userId);

        // Re-request after a prior rejection reuses the row (composite PK) rather than duplicate-inserting — see
        // IStoryLineageWriteService.RequestLineageAsync doc. In one statement, so a rejected link removed meanwhile
        // is asked for anew, and one another tab asked for first, or one rejected since the check above, is refused.
        StoryLineageStatus status = selfOwned ? StoryLineageStatus.Approved : StoryLineageStatus.Pending;
        int requested;
        try
        {
            requested = await WriteTransaction.RunAsync(writeDb, () => writeDb.Database.ExecuteSqlAsync($"""
                INSERT INTO story_lineages (source_story_id, target_story_id, relationship_type_id, status_id, date_created)
                VALUES ({dto.SourceStoryId}, {dto.TargetStoryId}, {dto.TypeId}, {(short)status}, {DateTime.UtcNow})
                ON CONFLICT (source_story_id, target_story_id, relationship_type_id) DO UPDATE SET
                    status_id = EXCLUDED.status_id, date_created = EXCLUDED.date_created
                WHERE story_lineages.status_id = {(short)StoryLineageStatus.Rejected} AND story_lineages.date_created = {rejectedRequest}
                """));
        }
        // A story was deleted after its check: the same answer as a missing one.
        catch (Exception ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_story_lineages_stories_source_story_id"))
        {
            throw new StoryLineageValidationException(["The source story could not be found."]);
        }
        catch (Exception ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_story_lineages_stories_target_story_id"))
        {
            throw new StoryLineageValidationException(["The target story could not be found."]);
        }
        if (requested == 0)
        {
            await RejectionShownAsync(dto);
            throw AlreadyExists(); // what stood in the way is gone again
        }

        // Best-effort post-commit — never let a notification failure roll back the primary action.
        if (notifies && target.AuthorId is int targetAuthorId)
        {
            try
            {
                await notifications.NotifyStoryLineageRequestedAsync(targetAuthorId, userId, dto.SourceStoryId);
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "Failed to send StoryLineageRequested notification for source story {SourceStoryId} to user {TargetAuthorId}",
                    dto.SourceStoryId, targetAuthorId);
            }
        }
    }

    private static StoryLineageValidationException AlreadyExists() =>
        new(["A lineage link of this type to this story already exists."]);

    /// <summary>
    /// The date of the rejected request that a new one takes the place of, null where there is no such link. Refuses one
    /// over a link that stands, and one over a rejection the asker's page did not show: nobody is told of a rejection,
    /// so storing over it would lose the answer unread and ask the same person again.
    /// </summary>
    private async Task<DateTime?> RejectionShownAsync(CreateStoryLineageDto dto)
    {
        var link = await writeDb.StoryLineages
            .Where(l => l.SourceStoryId == dto.SourceStoryId && l.TargetStoryId == dto.TargetStoryId && l.RelationshipTypeId == dto.TypeId)
            .Select(l => new { l.StatusId, l.DateCreated })
            .SingleOrDefaultAsync();
        if (link is null) return null;
        if (link.StatusId != StoryLineageStatus.Rejected) throw AlreadyExists();
        if (link.DateCreated != dto.RefusedRequestDate)
            throw new StoryLineageValidationException(
                ["This link has been rejected since this page showed it. Nothing was sent; request it again if you still want to."]);
        return link.DateCreated;
    }

    /// <summary>
    /// Stores the answer of the target story's owner to a request still Pending, as one conditional write, and returns
    /// the source story's author. Of two answers at once (a double click, or two tabs) the first holds: the second
    /// finds no Pending row and is refused as it is after the first, before it moves a counter or tells anyone.
    /// </summary>
    private async Task<int?> AnswerAsync(int sourceStoryId, int targetStoryId, short typeId, int userId, StoryLineageStatus answer)
    {
        IQueryable<StoryLineage> link = writeDb.StoryLineages.Where(l =>
            l.SourceStoryId == sourceStoryId && l.TargetStoryId == targetStoryId && l.RelationshipTypeId == typeId);

        // Read before the write: a read that fails after it would refuse an answer that is stored.
        var stories = await link.Select(l => new { SourceAuthorId = l.SourceStory.AuthorId, TargetAuthorId = l.TargetStory.AuthorId })
            .SingleOrDefaultAsync();
        if (stories is null) throw new KeyNotFoundException("Lineage link not found.");
        if (stories.TargetAuthorId != userId)
            throw new UnauthorizedAccessException("You must own the target story to answer a lineage request.");

        int answered = await WriteTransaction.RunAsync(writeDb, () => link
            .Where(l => l.StatusId == StoryLineageStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.StatusId, answer)));
        if (answered > 0) return stories.SourceAuthorId;

        if (!await link.AnyAsync()) throw new KeyNotFoundException("Lineage link not found.");
        throw new StoryLineageValidationException(["This lineage request is no longer pending."]);
    }

    public async Task ApproveLineageAsync(int sourceStoryId, int targetStoryId, short typeId)
    {
        int userId = RequireAuthenticatedUser();
        int? requesterId = await AnswerAsync(sourceStoryId, targetStoryId, typeId, userId, StoryLineageStatus.Approved);

        await AdjustInspirationCounterAsync(typeId, userId, requesterId, delta: 1);

        if (requesterId is int sourceAuthorId)
        {
            try
            {
                await notifications.NotifyStoryLineageApprovedAsync(sourceAuthorId, userId, targetStoryId);
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "Failed to send StoryLineageApproved notification for target story {TargetStoryId} to user {SourceAuthorId}",
                    targetStoryId, sourceAuthorId);
            }
        }
    }

    public async Task RejectLineageAsync(int sourceStoryId, int targetStoryId, short typeId)
    {
        int userId = RequireAuthenticatedUser();

        // Kept as a Rejected row (not deleted) for the audit trail and so a later re-request reuses
        // the composite key. The row is NOT a spam guard: the source author can delete it and ask
        // again. Re-request notification spam is bounded by the RepeatRequest bucket in
        // RequestLineageAsync (owner ruling). No notification (silent rejection, matching the
        // moderation model), and no counter: a Pending link was never counted.
        await AnswerAsync(sourceStoryId, targetStoryId, typeId, userId, StoryLineageStatus.Rejected);
    }

    public async Task DeleteLineageAsync(int sourceStoryId, int targetStoryId, short typeId)
    {
        int userId = RequireAuthenticatedUser();

        bool exists = await writeDb.StoryLineages.AnyAsync(l => l.SourceStoryId == sourceStoryId
                                                                && l.TargetStoryId == targetStoryId
                                                                && l.RelationshipTypeId == typeId);
        if (!exists) return; // idempotent — no-op if not present

        Story? source = await writeDb.Stories.FirstOrDefaultAsync(s => s.StoryId == sourceStoryId);
        if (source is null || source.AuthorId != userId)
            throw new UnauthorizedAccessException("You must own the source story to remove a lineage link.");
        Story? target = await writeDb.Stories.FirstOrDefaultAsync(s => s.StoryId == targetStoryId); // before the write, as in AnswerAsync

        // Transition-delta: only an Approved link was counted. The status is the one the delete
        // removed, returned by the delete itself, so a concurrent delete's loser removes nothing and
        // moves no counter.
        List<bool> wasApproved = await WriteTransaction.RunAsync(writeDb, () => writeDb.Database.SqlQuery<bool>($"""
            DELETE FROM story_lineages
            WHERE source_story_id = {sourceStoryId} AND target_story_id = {targetStoryId} AND relationship_type_id = {typeId}
            RETURNING status_id = {(short)StoryLineageStatus.Approved} AS "Value"
            """).ToListAsync());

        if (wasApproved is [true])
            await AdjustInspirationCounterAsync(typeId, target?.AuthorId, source.AuthorId, delta: -1);
    }
}
