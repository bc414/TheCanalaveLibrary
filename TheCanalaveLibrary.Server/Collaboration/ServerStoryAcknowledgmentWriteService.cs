using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side write implementation for Story Acknowledgments (WU-StatBadgeProducers). Inherits the
/// read path via primary-constructor chaining, mirroring <see cref="ServerStoryLineageWriteService"/>.
/// Ownership rule: requesting/revoking requires owning the <b>story</b>; accepting/declining requires
/// <b>being</b> the credited user (see <see cref="IStoryAcknowledgmentWriteService"/>).
///
/// <para><b>Producer of <c>UserStat.AcknowledgedAsBetaReaderCount</c> and the <c>BetaReader</c> badge
/// (role Beta Reader only; other roles carry no counter).</b> Increments on <see cref="AcceptAsync"/>
/// (a genuine Pending→Accepted transition); decrements on <see cref="RevokeAsync"/> only when the
/// credit was Accepted at the time — the transition-delta rule (<c>layer2-services.md</c>). A
/// <see cref="DeclineAsync"/> credit was never counted, so it never decrements.</para>
/// </summary>
public class ServerStoryAcknowledgmentWriteService(
    ApplicationDbContext writeDb,
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    IActiveUserContext activeUser,
    INotificationProducer notifications,
    IBadgeWriteService badges,
    IWriteRateLimitService rateLimit,
    ILogger<ServerStoryAcknowledgmentWriteService> logger)
    : ServerStoryAcknowledgmentReadService(readDbFactory, activeUser), IStoryAcknowledgmentWriteService
{
    /// <summary>Role id whose Accepted count feeds <c>AcknowledgedAsBetaReaderCount</c> and the
    /// <c>BetaReader</c> badge — matches the seeded "Beta Reader" row (StoryConfigurations.cs).</summary>
    private const short BetaReaderRoleId = 1;

    public async Task RequestAcknowledgmentAsync(CreateStoryAcknowledgmentDto dto)
    {
        int userId = RequireAuthenticatedUser();

        List<string> errors = dto.CanSave();
        if (errors.Count > 0) throw new StoryAcknowledgmentValidationException(errors);

        // Ground truth (write context, no filters) — ownership/existence checks must see everything.
        Story? story = await writeDb.Stories.FirstOrDefaultAsync(s => s.StoryId == dto.StoryId);
        if (story is null)
            throw new StoryAcknowledgmentValidationException(["The story could not be found."]);
        if (story.AuthorId != userId)
            throw new UnauthorizedAccessException("You must own the story to credit someone on it.");

        // Anti-self-farm: crediting yourself is meaningless (and would let a single account mint
        // its own beta-reader count) — rejected outright, unlike lineage's self-owned-target
        // auto-approve. There is deliberately no "self-owned" case for a credit.
        if (dto.AcknowledgedUserId == userId)
            throw new StoryAcknowledgmentValidationException(["You cannot credit yourself."]);

        // A user is addressable regardless of ProfileVisibility (settled, WU-StatBadgeProducers)
        // — a plain existence check is the correct gate, not a visibility one.
        bool recipientExists = await writeDb.Users.AnyAsync(u => u.Id == dto.AcknowledgedUserId);
        if (!recipientExists)
            throw new StoryAcknowledgmentValidationException(["The selected user could not be found."]);

        bool roleExists = await writeDb.AcknowledgmentRoles.AnyAsync(r => r.AcknowledgmentRoleId == dto.AcknowledgmentRoleId);
        if (!roleExists)
            throw new StoryAcknowledgmentValidationException(["The selected role is not valid."]);

        DateTime? declinedRequest = await DeclineShownAsync(dto);

        // Owner ruling: every request notifies the credited user (there is no self case), so every
        // request spends a RepeatRequest token — first requests too, because a revoke followed by a
        // fresh request leaves no trace of the repeat. After validation (what is charged is the
        // notification, known only here) and before the write (security.md §"Write Throttling").
        rateLimit.EnsureAllowed(WriteActionKind.RepeatRequest, userId);

        // Re-request after a prior decline reuses the row (composite PK) rather than duplicate-inserting — see
        // IStoryAcknowledgmentWriteService.RequestAcknowledgmentAsync doc. In one statement, so a declined credit
        // revoked meanwhile is asked for anew, and one another tab asked for first, or one declined since the check
        // above, is refused.
        int requested;
        try
        {
            requested = await WriteTransaction.RunAsync(writeDb, () => writeDb.Database.ExecuteSqlAsync($"""
                INSERT INTO story_acknowledgments (story_id, acknowledged_user_id, acknowledgment_role_id, status_id, date_acknowledged)
                VALUES ({dto.StoryId}, {dto.AcknowledgedUserId}, {dto.AcknowledgmentRoleId}, {(short)StoryAcknowledgmentStatus.Pending}, {DateTime.UtcNow})
                ON CONFLICT (story_id, acknowledged_user_id, acknowledgment_role_id) DO UPDATE SET
                    status_id = EXCLUDED.status_id, date_acknowledged = EXCLUDED.date_acknowledged, date_responded = NULL
                WHERE story_acknowledgments.status_id = {(short)StoryAcknowledgmentStatus.Declined}
                    AND story_acknowledgments.date_acknowledged = {declinedRequest}
                """));
        }
        // The story or the credited account was deleted after its check: the same answer as a missing one.
        catch (Exception ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_story_acknowledgments_stories_story_id"))
        {
            throw new StoryAcknowledgmentValidationException(["The story could not be found."]);
        }
        catch (Exception ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation,
                                       "fk_story_acknowledgments_users_acknowledged_user_id"))
        {
            throw new StoryAcknowledgmentValidationException(["The selected user could not be found."]);
        }
        if (requested == 0)
        {
            await DeclineShownAsync(dto);
            throw AlreadyExists(); // what stood in the way is gone again
        }

        // Best-effort post-commit — never let a notification failure roll back the primary action.
        try
        {
            await notifications.NotifyStoryAcknowledgedAsync(dto.AcknowledgedUserId, userId, dto.StoryId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Failed to send NewStoryAcknowledgement notification for story {StoryId} to user {AcknowledgedUserId}",
                dto.StoryId, dto.AcknowledgedUserId);
        }
    }

    private static StoryAcknowledgmentValidationException AlreadyExists() =>
        new(["A credit of this role for this user already exists."]);

    /// <summary>
    /// The date of the declined request that a new one takes the place of, null where there is no such credit. Refuses
    /// one over a credit that stands, and one over a decline the asker's page did not show: nobody is told of a decline,
    /// so storing over it would lose the answer unread and ask the same person again.
    /// </summary>
    private async Task<DateTime?> DeclineShownAsync(CreateStoryAcknowledgmentDto dto)
    {
        var credit = await writeDb.StoryAcknowledgments
            .Where(a => a.StoryId == dto.StoryId && a.AcknowledgedUserId == dto.AcknowledgedUserId
                && a.AcknowledgmentRoleId == dto.AcknowledgmentRoleId)
            .Select(a => new { a.StatusId, a.DateAcknowledged })
            .SingleOrDefaultAsync();
        if (credit is null) return null;
        if (credit.StatusId != StoryAcknowledgmentStatus.Declined) throw AlreadyExists();
        if (credit.DateAcknowledged != dto.RefusedRequestDate)
            throw new StoryAcknowledgmentValidationException(
                ["This credit has been declined since this page showed it. Nothing was sent; send it again if you still want to."]);
        return credit.DateAcknowledged;
    }

    /// <summary>
    /// Stores the credited user's answer to a credit still Pending, as one conditional write: of an accept and a
    /// decline at once the first holds, and the second is refused as it is after the first.
    /// </summary>
    private async Task AnswerAsync(int storyId, int userId, short roleId, StoryAcknowledgmentStatus answer)
    {
        IQueryable<StoryAcknowledgment> credit = writeDb.StoryAcknowledgments.Where(a =>
            a.StoryId == storyId && a.AcknowledgedUserId == userId && a.AcknowledgmentRoleId == roleId);

        DateTime now = DateTime.UtcNow;
        int answered = await WriteTransaction.RunAsync(writeDb, () => credit
            .Where(a => a.StatusId == StoryAcknowledgmentStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.StatusId, answer)
                .SetProperty(a => a.DateResponded, now)));
        if (answered > 0) return;

        if (!await credit.AnyAsync()) throw new KeyNotFoundException("Acknowledgment not found.");
        throw new StoryAcknowledgmentValidationException(["This credit is no longer pending."]);
    }

    public async Task AcceptAsync(int storyId, short roleId)
    {
        int userId = RequireAuthenticatedUser();
        await AnswerAsync(storyId, userId, roleId, StoryAcknowledgmentStatus.Accepted);

        if (roleId != BetaReaderRoleId) return;

        await PostCommitCounter.MoveAsync(logger, nameof(UserStat.AcknowledgedAsBetaReaderCount), userId, () => writeDb.UserStats
            .Where(us => us.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(
                us => us.AcknowledgedAsBetaReaderCount, us => us.AcknowledgedAsBetaReaderCount + 1)));

        try
        {
            // The credit just stored earns it, not the counter, whose move may have failed.
            await badges.AwardAsync(userId, SiteBadges.BetaReader, 1);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "Badge award failed for user {UserId} after AcceptAsync — swallowed.", userId);
        }
    }

    public async Task DeclineAsync(int storyId, short roleId)
    {
        int userId = RequireAuthenticatedUser();

        // Kept as a Declined row (not deleted) — allows a later re-credit to reuse the row. No
        // counter change: a Pending credit was never counted, so there is nothing to undo.
        await AnswerAsync(storyId, userId, roleId, StoryAcknowledgmentStatus.Declined);
    }

    public async Task RevokeAsync(int storyId, int acknowledgedUserId, short roleId)
    {
        int userId = RequireAuthenticatedUser();

        // Ownership BEFORE the credit lookup (WU-AccessGateSweep2). The other
        // order answered a non-owner 403 only when a credit existed and silent success otherwise,
        // which enumerated private credit state (Pending/Declined included). Now a non-owner — or a
        // nonexistent story — always gets the same 403, whatever credits exist.
        bool ownsStory = await writeDb.Stories.AnyAsync(s => s.StoryId == storyId && s.AuthorId == userId);
        if (!ownsStory)
            throw new UnauthorizedAccessException("You must own the story to revoke a credit on it.");

        // Revoke removes the credit assertion entirely — the author retracting a claim, not a
        // decision the recipient made, so there is no reuse-the-row history to preserve (unlike
        // Decline, which stays a row for a future re-credit). One statement returns the status it
        // deleted, so a concurrent revoke's loser deletes nothing and moves no counter, and an
        // absent credit is the owner's idempotent no-op.
        List<bool> wasAccepted = await WriteTransaction.RunAsync(writeDb, () => writeDb.Database.SqlQuery<bool>($"""
            DELETE FROM story_acknowledgments
            WHERE story_id = {storyId} AND acknowledged_user_id = {acknowledgedUserId} AND acknowledgment_role_id = {roleId}
            RETURNING status_id = {(short)StoryAcknowledgmentStatus.Accepted} AS "Value"
            """).ToListAsync());

        if (wasAccepted is not [true] || roleId != BetaReaderRoleId) return;

        // Transition-delta: the credit WAS counted (Accepted), so removing it must undo that —
        // mirrors the UserStoryInteraction-derived counters' rule (layer2-services.md).
        await PostCommitCounter.MoveAsync(logger, nameof(UserStat.AcknowledgedAsBetaReaderCount), acknowledgedUserId, () => writeDb.UserStats
            .Where(us => us.UserId == acknowledgedUserId)
            .ExecuteUpdateAsync(s => s.SetProperty(
                us => us.AcknowledgedAsBetaReaderCount, us => us.AcknowledgedAsBetaReaderCount - 1)));
    }
}
