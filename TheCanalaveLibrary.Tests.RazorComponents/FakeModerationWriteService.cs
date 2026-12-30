using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// No-op stand-in for <see cref="IModerationWriteService"/> for tests that render a moderator page
/// but do not exercise its actions. (Component trees containing <c>ReportDialog</c> register
/// <see cref="FakeReportSubmissionService"/> instead — the dialog injects the narrow
/// <see cref="IReportSubmissionService"/> since the owner ruling's split.) Reads return empty; writes
/// throw <see cref="NotImplementedException"/> so any unexpected invocation is surfaced immediately.
/// </summary>
public class FakeModerationWriteService : IModerationWriteService
{
    // ── Read ─────────────────────────────────────────────────────────────────────────────────────

    public Task<ReportQueueItemDto[]> GetReportQueueAsync(bool includeResolved = false) =>
        Task.FromResult(Array.Empty<ReportQueueItemDto>());

    public Task<StorySubmissionQueueItemDto[]> GetPendingSubmissionsAsync() =>
        Task.FromResult(Array.Empty<StorySubmissionQueueItemDto>());

    public Task<UserModerationHistoryDto?> GetUserModerationHistoryAsync(int userId) =>
        Task.FromResult<UserModerationHistoryDto?>(null);

    // ── Write ────────────────────────────────────────────────────────────────────────────────────

    public Task ClaimReportAsync(long reportId) =>
        throw new NotImplementedException("FakeModerationWriteService.ClaimReportAsync not expected in this test.");

    public Task ResolveNoActionAsync(long reportId, string? actionNotes) =>
        throw new NotImplementedException("FakeModerationWriteService.ResolveNoActionAsync not expected in this test.");

    public Task ResolveWithRemovalAsync(long reportId, string removalReason, bool hardDelete = false) =>
        throw new NotImplementedException("FakeModerationWriteService.ResolveWithRemovalAsync not expected in this test.");

    public Task ApplyAccountActionAsync(long reportId, ModeratorActionType action,
        string reason, AccountStatusDto shown, DateTime? suspendedUntilUtc = null) =>
        throw new NotImplementedException("FakeModerationWriteService.ApplyAccountActionAsync not expected in this test.");

    public Task ApplyAccountActionToUserAsync(int targetUserId, short reasonId,
        ModeratorActionType action, string reason, AccountStatusDto shown, DateTime? suspendedUntilUtc = null) =>
        throw new NotImplementedException("FakeModerationWriteService.ApplyAccountActionToUserAsync not expected in this test.");

    public Task ApproveStoryAsync(int storyId, DateTime? submittedShown) =>
        throw new NotImplementedException("FakeModerationWriteService.ApproveStoryAsync not expected in this test.");

    public Task RejectStoryAsync(int storyId, string reason, DateTime? submittedShown) =>
        throw new NotImplementedException("FakeModerationWriteService.RejectStoryAsync not expected in this test.");

    public Task SetCanAutoApproveAsync(int targetUserId, bool canAutoApprove, short reasonId, string reason) =>
        throw new NotImplementedException("FakeModerationWriteService.SetCanAutoApproveAsync not expected in this test.");

    public Task ReinstateUserAsync(int targetUserId, string reason, AccountStatusDto shown) =>
        throw new NotImplementedException("FakeModerationWriteService.ReinstateUserAsync not expected in this test.");

    // ── Group rescue (opt-in recording for GroupAdminRescuePanel's tests) ─────────────────────────

    /// <summary>Set to a list to record <see cref="AssignGroupAdminAsync"/> calls; null (the default)
    /// keeps the throw-on-unexpected contract above.</summary>
    public List<(int GroupId, int TargetUserId, string Notes)>? AssignGroupAdminCalls { get; set; }

    /// <summary>When set (and recording is on), <see cref="AssignGroupAdminAsync"/> throws it.</summary>
    public Exception? AssignGroupAdminException { get; set; }

    public Task AssignGroupAdminAsync(int groupId, int targetUserId, string notes)
    {
        if (AssignGroupAdminCalls is null)
            throw new NotImplementedException("FakeModerationWriteService.AssignGroupAdminAsync not expected in this test.");
        if (AssignGroupAdminException is not null) throw AssignGroupAdminException;
        AssignGroupAdminCalls.Add((groupId, targetUserId, notes));
        return Task.CompletedTask;
    }
}
