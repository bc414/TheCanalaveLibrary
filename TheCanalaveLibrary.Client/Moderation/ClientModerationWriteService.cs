using System.Net.Http.Json;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Client;

/// <summary>
/// WASM-side <see cref="IModerationWriteService"/>. Inherits the read impl (CQRS-lite), mirroring
/// ServerModerationWriteService : ServerModerationReadService. Auth rides the same-origin Identity
/// cookie — WASM's fetch-backed HttpClient sends it automatically for same-origin requests.
/// <para>
/// Standard mapping, delegated to <see cref="ClientHttpHelpers.ThrowIfWriteFailedAsync"/>: 400 →
/// <see cref="ModerationValidationException"/> over <c>ProblemDetails.Detail</c>, so the server's
/// user-facing guard text (approve/reject "already handled", the live-author and entry-status
/// guards, account-action and auto-approve validation — WU-StoryLifecycle, 2026-09-30)
/// reaches the moderator verbatim on WASM instead of collapsing
/// to the generic error. 401/403/404 are the shared helper's standard arms (WU-ErrorHandling2,
/// 2026-07-30). Since WU-ModerationIntegrity (2026-09-30) every server guard here answers with its
/// real status — 400 for a business rule (an already-resolved report, the account-status transition
/// table), 404 for an unknown id — so no guard still arrives as 401. Report submission is not here:
/// it is <see cref="ClientReportSubmissionService"/> (owner ruling's split).
/// </para>
/// </summary>
public sealed class ClientModerationWriteService(HttpClient http)
    : ClientModerationReadService(http), IModerationWriteService
{
    public async Task ClaimReportAsync(long reportId)
    {
        HttpResponseMessage response =
            await Http.PostAsync($"api/moderation/reports/{reportId}/claim", content: null);
        await ThrowIfWriteFailedAsync(response);
    }

    // A moderator's free text (notes, a reason) is always the JSON body, never the query string:
    // a URL is what proxies and access logs record.

    public async Task ResolveNoActionAsync(long reportId, string? actionNotes)
    {
        HttpResponseMessage response = await Http.PostAsJsonAsync(
            $"api/moderation/reports/{reportId}/resolve-no-action", actionNotes);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task ResolveWithRemovalAsync(long reportId, string removalReason, bool hardDelete = false)
    {
        HttpResponseMessage response = await Http.PostAsJsonAsync(
            $"api/moderation/reports/{reportId}/resolve-removal?hardDelete={hardDelete}", removalReason);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task ApplyAccountActionAsync(long reportId, ModeratorActionType action,
        string reason, AccountStatusDto shown, DateTime? suspendedUntilUtc = null)
    {
        string query = $"?action={action}&{ShownQuery(shown)}{DateQuery("&suspendedUntilUtc", suspendedUntilUtc)}";
        HttpResponseMessage response = await Http.PostCreateAsJsonAsync(
            $"api/moderation/reports/{reportId}/account-action{query}", reason);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task ApplyAccountActionToUserAsync(int targetUserId, short reasonId,
        ModeratorActionType action, string reason, AccountStatusDto shown, DateTime? suspendedUntilUtc = null)
    {
        string query = $"?reasonId={reasonId}&action={action}&{ShownQuery(shown)}{DateQuery("&suspendedUntilUtc", suspendedUntilUtc)}";
        HttpResponseMessage response = await Http.PostCreateAsJsonAsync(
            $"api/moderation/users/{targetUserId}/account-action{query}", reason);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task ReinstateUserAsync(int targetUserId, string reason, AccountStatusDto shown)
    {
        HttpResponseMessage response = await Http.PostAsJsonAsync(
            $"api/moderation/users/{targetUserId}/reinstate?{ShownQuery(shown)}", reason);
        await ThrowIfWriteFailedAsync(response);
    }

    private static string ShownQuery(AccountStatusDto shown) =>
        $"shownStatus={shown.Status}{DateQuery("&shownUntilUtc", shown.SuspendedUntilUtc)}";

    private static string DateQuery(string name, DateTime? date) =>
        date is DateTime d ? $"{name}={Uri.EscapeDataString(d.ToString("o"))}" : "";

    public async Task AssignGroupAdminAsync(int groupId, int targetUserId, string notes)
    {
        HttpResponseMessage response = await Http.PostAsJsonAsync(
            $"api/moderation/groups/{groupId}/assign-admin", new AssignGroupAdminRequest(targetUserId, notes));
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task ApproveStoryAsync(int storyId, DateTime? submittedShown)
    {
        HttpResponseMessage response = await Http.PostAsync(
            $"api/moderation/submissions/{storyId}/approve{DateQuery("?submittedShown", submittedShown)}", content: null);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task RejectStoryAsync(int storyId, string reason, DateTime? submittedShown)
    {
        HttpResponseMessage response = await Http.PostAsJsonAsync(
            $"api/moderation/submissions/{storyId}/reject{DateQuery("?submittedShown", submittedShown)}", reason);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task SetCanAutoApproveAsync(int targetUserId, bool canAutoApprove, short reasonId, string reason)
    {
        HttpResponseMessage response = await Http.PostAsJsonAsync(
            $"api/moderation/users/{targetUserId}/auto-approve?enabled={canAutoApprove}&reasonId={reasonId}", reason);
        await ThrowIfWriteFailedAsync(response);
    }

    private static Task ThrowIfWriteFailedAsync(HttpResponseMessage response) =>
        ClientHttpHelpers.ThrowIfWriteFailedAsync(response, errs => new ModerationValidationException([.. errs]));
}
