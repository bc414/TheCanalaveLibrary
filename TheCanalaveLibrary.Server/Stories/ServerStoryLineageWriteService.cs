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
/// which enforces a genuine Pending→Approved transition with a conditional write (<c>WHERE status =
/// Pending</c>; anything else is a <see cref="StoryLineageValidationException"/> — WU-CounterSymmetry;
/// before it, approve had no precondition and a double approve counted twice). A self-owned link
/// auto-approves via <see cref="RequestLineageAsync"/> instead, but is always same-author and so never
/// passes the guard, meaning no increment call is needed there. Decrements on
/// <see cref="RejectLineageAsync"/> / <see cref="DeleteLineageAsync"/> only when the row was Approved
/// beforehand — the transition-delta rule (<c>layer2-services.md</c>) — since both methods can act on
/// an already-Approved row by design (revoking or removing an approved link).</para>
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

        StoryLineageValidationException alreadyExists = new(["A lineage link of this type to this story already exists."]);
        if (await writeDb.StoryLineages.AnyAsync(l => l.SourceStoryId == dto.SourceStoryId
                && l.TargetStoryId == dto.TargetStoryId && l.RelationshipTypeId == dto.TypeId
                && l.StatusId != StoryLineageStatus.Rejected))
            throw alreadyExists;

        // Owner ruling: a request that notifies the target's author spends a RepeatRequest token —
        // a first request too, because deleting a Rejected link and asking again leaves no trace of
        // the repeat. Self-owned links never draw the bucket. After validation (what is charged is the
        // notification, known only here) and before the write (security.md §"Write Throttling").
        if (notifies)
            rateLimit.EnsureAllowed(WriteActionKind.RepeatRequest, userId);

        // Re-request after a prior rejection reuses the row (composite PK) rather than duplicate-inserting — see
        // IStoryLineageWriteService.RequestLineageAsync doc. In one statement, so a rejected link removed meanwhile
        // is asked for anew, and one another tab asked for first is refused.
        StoryLineageStatus status = selfOwned ? StoryLineageStatus.Approved : StoryLineageStatus.Pending;
        int requested;
        try
        {
            requested = await WriteTransaction.RunAsync(writeDb, () => writeDb.Database.ExecuteSqlAsync($"""
                INSERT INTO story_lineages (source_story_id, target_story_id, relationship_type_id, status_id, date_created)
                VALUES ({dto.SourceStoryId}, {dto.TargetStoryId}, {dto.TypeId}, {(short)status}, {DateTime.UtcNow})
                ON CONFLICT (source_story_id, target_story_id, relationship_type_id) DO UPDATE SET
                    status_id = EXCLUDED.status_id, date_created = EXCLUDED.date_created
                WHERE story_lineages.status_id = {(short)StoryLineageStatus.Rejected}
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
        if (requested == 0) throw alreadyExists;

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

    public async Task ApproveLineageAsync(int sourceStoryId, int targetStoryId, short typeId)
    {
        int userId = RequireAuthenticatedUser();

        StoryLineage? link = await writeDb.StoryLineages.FindAsync(sourceStoryId, targetStoryId, typeId);
        if (link is null) throw new KeyNotFoundException("Lineage link not found.");

        Story? target = await writeDb.Stories.FirstOrDefaultAsync(s => s.StoryId == targetStoryId);
        if (target is null || target.AuthorId != userId)
            throw new UnauthorizedAccessException("You must own the target story to approve a lineage request.");

        // Read before the write: a read that fails after it would refuse an approval that is stored.
        Story? source = await writeDb.Stories.FirstOrDefaultAsync(s => s.StoryId == sourceStoryId);

        // Pending → Approved only, as one conditional write (the AcceptAsync guard shape, made
        // race-proof). This method used to overwrite the status unconditionally, so a double approve
        // (a double click, or two tabs) incremented AcknowledgedAsInspirationCount twice and sent a
        // second StoryLineageApproved — and approving an already-Approved self-owned link did the same.
        // The loser of a race finds no Pending row and is refused like a sequential re-approve.
        int approved = await WriteTransaction.RunAsync(writeDb, () => writeDb.StoryLineages
            .Where(l => l.SourceStoryId == sourceStoryId && l.TargetStoryId == targetStoryId
                        && l.RelationshipTypeId == typeId && l.StatusId == StoryLineageStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.StatusId, StoryLineageStatus.Approved)));

        if (approved == 0)
            throw new StoryLineageValidationException(["This lineage request is no longer pending."]);

        await AdjustInspirationCounterAsync(typeId, target.AuthorId, source?.AuthorId, delta: 1);

        if (source?.AuthorId is int sourceAuthorId)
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

        StoryLineage? link = await writeDb.StoryLineages.FindAsync(sourceStoryId, targetStoryId, typeId);
        if (link is null) throw new KeyNotFoundException("Lineage link not found.");

        Story? target = await writeDb.Stories.FirstOrDefaultAsync(s => s.StoryId == targetStoryId);
        if (target is null || target.AuthorId != userId)
            throw new UnauthorizedAccessException("You must own the target story to reject a lineage request.");

        // Transition-delta: this method carries no status precondition, so it can act on an
        // already-Approved row — capture that BEFORE mutating, so the counter only unwinds a
        // genuine Approved→Rejected transition, never a Pending→Rejected one (never counted).
        bool wasApproved = link.StatusId == StoryLineageStatus.Approved;
        Story? source = await writeDb.Stories.FirstOrDefaultAsync(s => s.StoryId == sourceStoryId); // before the write, as in ApproveLineageAsync

        // Kept as a Rejected row (not deleted) for the audit trail and so a later re-request reuses
        // the composite key. The row is NOT a spam guard: the source author can delete it and ask
        // again. Re-request notification spam is bounded by the RepeatRequest bucket in
        // RequestLineageAsync (owner ruling). No notification (silent rejection, matching the
        // moderation model).
        link.StatusId = StoryLineageStatus.Rejected;
        await writeDb.SaveChangesAsync();

        if (wasApproved)
            await AdjustInspirationCounterAsync(typeId, target.AuthorId, source?.AuthorId, delta: -1);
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
        Story? target = await writeDb.Stories.FirstOrDefaultAsync(s => s.StoryId == targetStoryId); // before the write, as in ApproveLineageAsync

        // Transition-delta — same reasoning as RejectLineageAsync: the status is the one the delete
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
