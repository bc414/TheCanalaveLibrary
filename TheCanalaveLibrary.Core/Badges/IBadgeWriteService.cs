namespace TheCanalaveLibrary.Core;

/// <summary>
/// Write interface for the badge feature (WU36). Handles synchronous inline award
/// checks (called best-effort from other write services after a qualifying event) and user-driven
/// curation of which earned badges are displayed on their profile and UserCards.
/// </summary>
public interface IBadgeWriteService : IBadgeReadService
{
    /// <summary>
    /// Idempotent award: inserts a <c>UserBadge</c> row for (<paramref name="userId"/>,
    /// <paramref name="badgeKey"/>) if it does not already exist. The new row is visible by
    /// default, after every badge the user already holds.
    /// <para>
    /// No-tiers model (WU-StatBadgeProducers): <c>UserBadge.EarnedCount</c> is brought up to the
    /// producing counter's current value in the same call — on both first award AND on every
    /// subsequent qualifying event, so the displayed count never drifts from the counter that
    /// earned it. <paramref name="earnedCount"/> is the least it can be, 1 for the event the caller
    /// has just stored: the counter falls short of it where its move failed, and a badge with a
    /// counter is not shown at 0. Callers never write <c>EarnedCount</c> directly.
    /// </para>
    /// <para>
    /// Returns <c>true</c> if newly awarded; <c>false</c> if the user already held this badge
    /// (the count is still updated). Never throws for a duplicate award — safe to call on every
    /// qualifying event without a prior existence check.
    /// </para>
    /// </summary>
    Task<bool> AwardAsync(int userId, string badgeKey, int earnedCount);

    /// <summary>
    /// Owner curation of the active user's earned badges. The visible keys of <paramref name="display"/>
    /// receive <c>DisplayOrder = 1, 2, … n</c> in list order; its hidden keys receive
    /// <c>DisplayOrder = 0</c> (hidden from profile and UserCards). An earned badge in neither list stays
    /// visible or hidden as it is stored, a visible one after those listed.
    /// </summary>
    /// <exception cref="BadgeValidationException">
    /// Thrown if any key in <paramref name="display"/> has not been earned by this user
    /// (a business-rule rejection → 400, distinct from the unauthenticated-caller
    /// <see cref="InvalidOperationException"/> → 401).
    /// </exception>
    Task SetDisplayOrderAsync(BadgeDisplayDto display);
}
