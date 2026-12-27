using Microsoft.EntityFrameworkCore;
using Npgsql;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side write implementation of <see cref="IFollowingWriteService"/>. Inherits
/// <see cref="ServerFollowingReadService"/> for the CQRS-lite read path.
///
/// <b>Sanitization contract:</b> <c>VouchText</c> is rich HTML authored in <c>EditorView</c>;
/// <see cref="VouchAsync"/> sanitizes it via <see cref="IHtmlSanitizationService"/> before persisting
/// (sanitize-once-on-save — <c>layer2-services.md</c>). The stored value in the DTO is therefore
/// already trusted; <c>RichTextView</c> renders it directly without re-sanitizing.
///
/// <b>Notification seam (WU22):</b> <see cref="FollowAsync"/> and <see cref="VouchAsync"/> call
/// <see cref="INotificationProducer"/> after their primary <c>SaveChangesAsync</c> (best-effort
/// post-commit — see <c>layer2-services.md</c> §"Notification Generation"). Any notification failure is
/// logged and swallowed; it never rolls back the primary action.
/// </summary>
public class ServerFollowingWriteService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    ApplicationDbContext writeDb,
    IActiveUserContext activeUser,
    IHtmlSanitizationService sanitizer,
    INotificationProducer notifications,
    ILogger<ServerFollowingWriteService> logger)
    : ServerFollowingReadService(readDbFactory, activeUser), IFollowingWriteService
{
    /// <summary>
    /// Kind (g): the parent here is the target's profile. Without this guard a Private profile
    /// accrued followers and vouches — each bumping the target's public <c>UserStats.FollowerCount</c>
    /// and firing a notification, and in the vouch case persisting attacker-authored HTML onto a
    /// profile the actor cannot open.
    /// <para>
    /// Raises only (owner ruling): <see cref="FollowAsync"/>, <see cref="VouchAsync"/> and
    /// <see cref="SetReceiveAlertsAsync"/> switching alerts on. The clears —
    /// <see cref="UnfollowAsync"/>, <see cref="RemoveVouchAsync"/>, alerts off — are deliberately
    /// unguarded, a recorded conformance enrolled in <c>ParentVisibilityContractTests</c>.
    /// </para>
    /// </summary>
    private async Task RequireProfileVisibleAsync(int targetUserId)
    {
        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();
        if (!await ProfileVisibilityGuard.IsProfileVisibleAsync(readDb, ActiveUser, targetUserId))
            throw new KeyNotFoundException($"User {targetUserId} not found.");
    }

    public async Task<bool> FollowAsync(int targetUserId)
    {
        int actorId = ActiveUser.RequireUserId();

        if (actorId == targetUserId)
            throw new FollowingValidationException(["A user cannot follow themselves."]);

        await RequireProfileVisibleAsync(targetUserId);

        // Idempotent, and declaratively so (the JoinAsync shape): a concurrent double follow's loser
        // lands 0 rows here instead of a 500 on pk_followed_users. Values from a C#-built entity, so its
        // initializers stay the single source of defaults.
        FollowedUser follow = new() { UserId = actorId, FollowedUserId = targetUserId, DateFollowed = DateTime.UtcNow };
        int inserted;
        try
        {
            inserted = await WriteTransaction.RunAsync(writeDb, () => writeDb.Database.ExecuteSqlAsync($"""
                INSERT INTO followed_users (user_id, followed_user_id, receive_alerts, date_followed)
                VALUES ({follow.UserId}, {follow.FollowedUserId}, {follow.ReceiveAlerts}, {follow.DateFollowed})
                ON CONFLICT (user_id, followed_user_id) DO NOTHING
                """));
        }
        catch (Exception ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_followed_users_asp_net_users_followed_user_id"))
        {
            // A missing target passes the visibility check, so this FK is what refuses it, deleted mid-write
            // or never there: the not-found a hidden profile gets.
            throw new KeyNotFoundException($"User {targetUserId} not found.");
        }
        if (inserted == 0) // already following: no counter, no second notification, and its own alerts setting
            return await writeDb.FollowedUsers
                .Where(f => f.UserId == actorId && f.FollowedUserId == targetUserId)
                .Select(f => f.ReceiveAlerts)
                .FirstOrDefaultAsync();

        // Increment UserStats counters for both sides (layer2-services.md §"UserStats Updates").
        await PostCommitCounter.MoveAsync(logger, nameof(UserStat.FollowerCount), targetUserId, () => writeDb.UserStats
            .Where(us => us.UserId == targetUserId)
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.FollowerCount, us => us.FollowerCount + 1)));
        await PostCommitCounter.MoveAsync(logger, nameof(UserStat.AuthorsFollowed), actorId, () => writeDb.UserStats
            .Where(us => us.UserId == actorId)
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.AuthorsFollowed, us => us.AuthorsFollowed + 1)));

        // Best-effort post-commit notification (WU22). Primary save already committed above;
        // a notification failure must not roll back the follow. See layer2-services.md §"Notification Generation".
        try { await notifications.NotifyNewFollowerAsync(targetUserId, actorId); }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "NewFollower notification failed for user {UserId} following {TargetUserId}",
                actorId, targetUserId);
        }

        return follow.ReceiveAlerts;
    }

    public async Task UnfollowAsync(int targetUserId)
    {
        int actorId = ActiveUser.RequireUserId();

        // Set-based, so a concurrent double unfollow's loser deletes 0 rows instead of a 500.
        int deleted = await WriteTransaction.RunAsync(writeDb, () => writeDb.FollowedUsers
            .Where(f => f.UserId == actorId && f.FollowedUserId == targetUserId)
            .ExecuteDeleteAsync());
        if (deleted == 0) return; // idempotent

        // Decrement UserStats counters for both sides (layer2-services.md §"UserStats Updates").
        await PostCommitCounter.MoveAsync(logger, nameof(UserStat.FollowerCount), targetUserId, () => writeDb.UserStats
            .Where(us => us.UserId == targetUserId)
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.FollowerCount, us => us.FollowerCount - 1)));
        await PostCommitCounter.MoveAsync(logger, nameof(UserStat.AuthorsFollowed), actorId, () => writeDb.UserStats
            .Where(us => us.UserId == actorId)
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.AuthorsFollowed, us => us.AuthorsFollowed - 1)));
    }

    public async Task SetReceiveAlertsAsync(int targetUserId, bool receiveAlerts)
    {
        int actorId = ActiveUser.RequireUserId();

        IQueryable<FollowedUser> row = writeDb.FollowedUsers
            .Where(f => f.UserId == actorId && f.FollowedUserId == targetUserId);
        FollowingValidationException notFollowing =
            new(["Cannot set alert preference — you are not following this user."]);

        bool? current = await row.Select(f => (bool?)f.ReceiveAlerts).FirstOrDefaultAsync();
        if (current is null) throw notFollowing;

        // Kind (g), raise only (owner ruling): switching alerts back on re-enrolls the actor in
        // the target's notification fan-out — the same entanglement FollowAsync's guard refuses for
        // a profile the actor can no longer see. Switching them off is a clear and stays unguarded.
        if (receiveAlerts && current == false)
            await RequireProfileVisibleAsync(targetUserId);

        // Set-based, so an unfollow that lands first leaves 0 rows and the refusal it would get after it.
        int updated = await row.ExecuteUpdateAsync(s => s.SetProperty(f => f.ReceiveAlerts, receiveAlerts));
        if (updated == 0) throw notFollowing;
    }

    public async Task<bool> VouchAsync(int targetUserId, string? vouchText)
    {
        int actorId = ActiveUser.RequireUserId();

        if (actorId == targetUserId)
            throw new FollowingValidationException(["A user cannot vouch for themselves."]);

        await RequireProfileVisibleAsync(targetUserId);

        // Sanitize the rich-text vouch note before persisting (sanitize-once-on-save); a blank note is no note.
        string? sanitizedText = RichTextContent.NullIfBlank(sanitizer.Sanitize(vouchText));

        // Kept even though the insert below is idempotent on its own: it fixes the semantic order,
        // so a re-vouch is a no-op even when the user is at the limit (not a VouchLimitException).
        var stored = writeDb.Vouches
            .Where(v => v.VouchingUserId == actorId && v.VouchedUserId == targetUserId)
            .Select(v => new { v.VouchText });
        // A vouch already there keeps its note, so another one typed here was not saved; none typed, none lost.
        bool NoteKept(string? storedNote) => sanitizedText is null || sanitizedText == storedNote;

        if (await stored.FirstOrDefaultAsync() is { } vouched) return NoteKept(vouched.VouchText);

        // Constraint check on writeDb for consistency (layer2-services.md "Write-Side Reads").
        // Check-then-act by design: the 5-limit is a stated-soft policy (owner ruling) — a
        // concurrent overshoot is bounded and the next vouch at the limit is refused.
        int currentCount = await writeDb.Vouches.CountAsync(v => v.VouchingUserId == actorId);
        if (currentCount >= FollowingConstants.MaxVouchesPerUser)
            throw new VouchLimitException();

        // The idempotency half is declarative (owner ruling): a concurrent double vouch used to pass the
        // check above twice and 500 on pk_vouches. Now the loser's insert lands 0 rows.
        Vouch vouch = new()
        {
            VouchingUserId = actorId,
            VouchedUserId = targetUserId,
            VouchText = sanitizedText,
            DateVouched = DateTime.UtcNow
        };
        int inserted;
        try
        {
            inserted = await WriteTransaction.RunAsync(writeDb, () => writeDb.Database.ExecuteSqlAsync($"""
                INSERT INTO vouches (vouching_user_id, vouched_user_id, vouch_text, date_vouched)
                VALUES ({vouch.VouchingUserId}, {vouch.VouchedUserId}, {vouch.VouchText}, {vouch.DateVouched})
                ON CONFLICT (vouching_user_id, vouched_user_id) DO NOTHING
                """));
        }
        catch (Exception ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_vouches_asp_net_users_vouched_user_id"))
        {
            // As in FollowAsync: a missing target passes the visibility check and is refused here.
            throw new KeyNotFoundException($"User {targetUserId} not found.");
        }

        // Only the vouch that landed notifies — the target gets one NewVouchOnYou, not two.
        if (inserted == 0) return NoteKept((await stored.FirstOrDefaultAsync())?.VouchText);

        // Best-effort post-commit notification (WU22). Primary save already committed above;
        // a notification failure must not roll back the vouch. See layer2-services.md §"Notification Generation".
        try { await notifications.NotifyNewVouchAsync(targetUserId, actorId); }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "NewVouch notification failed for user {UserId} vouching for {TargetUserId}",
                actorId, targetUserId);
        }

        return true;
    }

    public async Task<bool> RemoveVouchAsync(int targetUserId, bool withNote)
    {
        int actorId = ActiveUser.RequireUserId();
        IQueryable<Vouch> vouch = writeDb.Vouches
            .Where(v => v.VouchingUserId == actorId && v.VouchedUserId == targetUserId);

        // Idempotent and set-based: a concurrent double removal's loser deletes 0 rows instead of a 500. In one
        // transaction with the look that answers, so one that fails leaves the vouch there.
        return await WriteTransaction.RunAsync(writeDb, async () =>
        {
            await vouch.Where(v => withNote || v.VouchText == null).ExecuteDeleteAsync();
            return !await vouch.AnyAsync();
        });
    }

    // ── helpers ─────────────────────────────────────────────────────────────────

}
