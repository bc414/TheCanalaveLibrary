using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A moderator's actions on an account, and decisions on a submission, as from a page read right before the press, for
/// tests that are not about a page left open since: each names the standing the account, or the date the submission, has
/// by then. A test about an older page names it itself, and so does one that an action refuses a non-moderator, whom the
/// read before it refuses first.
/// </summary>
internal static class AccountActionTestSupport
{
    private static readonly AccountStatusDto Active = new(AccountStatusEnum.Active, null);

    public static async Task ApplyAccountActionAsync(this IModerationWriteService moderation, long reportId,
        ModeratorActionType action, string reason, DateTime? suspendedUntilUtc = null) =>
        await moderation.ApplyAccountActionAsync(reportId, action, reason,
            (await moderation.GetReportQueueAsync(includeResolved: true)).SingleOrDefault(r => r.ReportId == reportId)?.AccountStanding ?? Active,
            suspendedUntilUtc);

    public static async Task ApplyAccountActionToUserAsync(this IModerationWriteService moderation, int targetUserId, short reasonId,
        ModeratorActionType action, string reason, DateTime? suspendedUntilUtc = null) =>
        await moderation.ApplyAccountActionToUserAsync(targetUserId, reasonId, action, reason,
            await StandingAsync(moderation, targetUserId), suspendedUntilUtc);

    public static async Task ReinstateUserAsync(this IModerationWriteService moderation, int targetUserId, string reason) =>
        await moderation.ReinstateUserAsync(targetUserId, reason, await StandingAsync(moderation, targetUserId));

    public static async Task ApproveStoryAsync(this IModerationWriteService moderation, int storyId) =>
        await moderation.ApproveStoryAsync(storyId, await SubmittedAsync(moderation, storyId));

    public static async Task RejectStoryAsync(this IModerationWriteService moderation, int storyId, string reason) =>
        await moderation.RejectStoryAsync(storyId, reason, await SubmittedAsync(moderation, storyId));

    private static async Task<AccountStatusDto> StandingAsync(IModerationWriteService moderation, int userId) =>
        await moderation.GetUserModerationHistoryAsync(userId) is { } user ? new(user.AccountStatus, user.SuspendedUntilUtc) : Active;

    private static async Task<DateTime?> SubmittedAsync(IModerationWriteService moderation, int storyId) =>
        (await moderation.GetPendingSubmissionsAsync()).SingleOrDefault(s => s.StoryId == storyId)?.SubmittedDate;
}
