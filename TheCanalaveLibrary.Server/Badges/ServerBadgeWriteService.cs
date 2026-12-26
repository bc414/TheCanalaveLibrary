using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side write implementation for badges (WU36).
/// Inherits the read path via primary-constructor chaining.
///
/// <para><b>AwardAsync idempotency:</b> Checks for an existing row before inserting — no-op and
/// returns <c>false</c> if already earned, by another award at this moment too (<see cref="WriteTransaction"/>
/// starts it over). Callers do not need a prior existence check; they can
/// call <c>AwardAsync</c> on every qualifying event without risk of duplicates.</para>
///
/// <para><b>Default visibility:</b> Newly awarded badges receive a <c>DisplayOrder</c> past every
/// other, so they appear in the profile badge bar without the user visiting Settings first.</para>
///
/// <para><b>SetDisplayOrderAsync:</b> Loads all earned badges into the change tracker (small set —
/// typically &lt;10 rows) and updates DisplayOrder in one <c>SaveChangesAsync</c>. Validates that
/// every requested key is owned before persisting.</para>
/// </summary>
public class ServerBadgeWriteService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    ApplicationDbContext writeDb,
    IActiveUserContext activeUser)
    : ServerBadgeReadService(readDbFactory, activeUser), IBadgeWriteService
{
    /// <inheritdoc/>
    public Task<bool> AwardAsync(int userId, string badgeKey, int earnedCount) => WriteTransaction.RunAsync(writeDb, async () =>
    {
        // Idempotency: on a repeat qualifying event, just keep EarnedCount in step — no second
        // insert, no DisplayOrder churn.
        UserBadge? existing = await writeDb.UserBadges
            .FirstOrDefaultAsync(ub => ub.UserId == userId && ub.BadgeKey == badgeKey);

        // The counter as it stands now: another award may have moved it, and stored the badge, since the caller read it.
        // Not locked, so two at once can still leave the count behind until UserStatRecalculator's next pass.
        if (SiteBadges.CounterColumnByBadge.TryGetValue(badgeKey, out string? counter))
        {
            string sql = $"SELECT {counter} AS \"Value\" FROM user_stats WHERE user_id = {{0}}";
            earnedCount = (await writeDb.Database.SqlQueryRaw<int>(sql, userId).ToListAsync()).FirstOrDefault(earnedCount);
        }

        if (existing is not null)
        {
            if (existing.EarnedCount != earnedCount)
            {
                existing.EarnedCount = earnedCount;
                await writeDb.SaveChangesAsync();
            }
            return false;
        }

        // Visible-by-default: slot after the highest DisplayOrder stored for this user, and after the highest a
        // SetDisplayOrderAsync running now can store, which numbers the badges held from 1.
        List<int> orders = await writeDb.UserBadges
            .Where(ub => ub.UserId == userId)
            .Select(ub => ub.DisplayOrder)
            .ToListAsync();
        int newDisplayOrder = orders.Append(orders.Count).Max() + 1;

        writeDb.UserBadges.Add(new UserBadge
        {
            UserId       = userId,
            BadgeKey     = badgeKey,
            DisplayOrder = newDisplayOrder,
            EarnedCount  = earnedCount
            // DateEarned defaults to CURRENT_TIMESTAMP via EF HasDefaultValueSql.
        });

        await writeDb.SaveChangesAsync();
        return true;
    });

    /// <inheritdoc/>
    public Task SetDisplayOrderAsync(BadgeDisplayDto display) => WriteTransaction.RunAsync(writeDb, async () =>
    {
        int userId = ActiveUser.RequireUserId();

        // Locked until the commit, before they are read: a second order waits, then replaces all that the first stored.
        await writeDb.Database.ExecuteSqlAsync($"SELECT 1 FROM user_badges WHERE user_id = {userId} ORDER BY badge_key FOR NO KEY UPDATE");

        // Load all earned badges into the change tracker (typically ≤10 rows; safe for SaveChanges).
        List<UserBadge> earned = await writeDb.UserBadges
            .Where(ub => ub.UserId == userId)
            .OrderBy(ub => ub.DisplayOrder)
            .ToListAsync();

        // Validate: every requested key must be owned by this user.
        HashSet<string> earnedSet = [.. earned.Select(ub => ub.BadgeKey)];
        foreach (string key in display.OrderedVisibleKeys.Concat(display.HiddenKeys))
        {
            if (!earnedSet.Contains(key))
                throw new BadgeValidationException(
                    [$"Badge '{key}' has not been earned by user {userId} and cannot be shown or hidden."]);
        }

        // A visible badge in neither list, one earned since the page was opened, follows the ones the user ordered.
        List<string> visible =
        [
            .. display.OrderedVisibleKeys.Union(
                earned.Where(ub => ub.DisplayOrder > 0).Select(ub => ub.BadgeKey).Except(display.HiddenKeys))
        ];

        // Visible keys get 1..n; the rest, not found, get 0 (hidden).
        foreach (UserBadge ub in earned)
            ub.DisplayOrder = visible.IndexOf(ub.BadgeKey) + 1;

        await writeDb.SaveChangesAsync();
    });
}
