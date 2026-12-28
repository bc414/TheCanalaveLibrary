using System.Net.Http.Json;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Client;

/// <summary>
/// WASM-side <see cref="IFollowingWriteService"/>. Inherits the read impl (CQRS-lite), mirroring
/// ServerFollowingWriteService : ServerFollowingReadService. Auth rides the same-origin Identity
/// cookie — WASM's fetch-backed HttpClient sends it automatically for same-origin requests.
/// <para>
/// Standard mapping, delegated to <see cref="ClientHttpHelpers.ThrowIfWriteFailedAsync"/>: 400 →
/// <see cref="FollowingValidationException"/> carrying <c>ProblemDetails.Detail</c> — this covers
/// every business-rule rejection the service produces (self-follow, self-vouch, the no-op-alert
/// "you don't follow this user" guard) but the 6th vouch, whose <see cref="VouchLimitException"/> is
/// known by its fixed message. 401/403/404 are the shared helper's standard arms
/// (WU-ErrorHandling2, 2026-07-30).
/// </para>
/// </summary>
public sealed class ClientFollowingWriteService(HttpClient http)
    : ClientFollowingReadService(http), IFollowingWriteService
{
    public async Task<bool> FollowAsync(int targetUserId)
    {
        HttpResponseMessage response = await Http.PostAsync($"api/following/{targetUserId}", content: null);
        await ThrowIfWriteFailedAsync(response);
        return await response.Content.ReadFromJsonAsync<bool>();
    }

    public async Task UnfollowAsync(int targetUserId)
    {
        HttpResponseMessage response = await Http.DeleteAsync($"api/following/{targetUserId}");
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task SetReceiveAlertsAsync(int targetUserId, bool receiveAlerts)
    {
        HttpResponseMessage response = await Http.PutAsync(
            $"api/following/{targetUserId}/alerts?receiveAlerts={(receiveAlerts ? "true" : "false")}",
            content: null);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task<bool> VouchAsync(int targetUserId, string? vouchText)
    {
        HttpResponseMessage response =
            await Http.PostCreateAsJsonAsync($"api/following/vouches/{targetUserId}", vouchText);
        await ThrowIfWriteFailedAsync(response);
        return await response.Content.ReadFromJsonAsync<bool>();
    }

    public async Task<bool> RemoveVouchAsync(int targetUserId, bool withNote)
    {
        HttpResponseMessage response = await Http.DeleteAsync(
            $"api/following/vouches/{targetUserId}?withNote={(withNote ? "true" : "false")}");
        await ThrowIfWriteFailedAsync(response);
        return await response.Content.ReadFromJsonAsync<bool>();
    }

    private static Task ThrowIfWriteFailedAsync(HttpResponseMessage response) =>
        ClientHttpHelpers.ThrowIfWriteFailedAsync(response, errs =>
        {
            // Kept apart from the other refusals, a note too large for one request (413) among them: VouchButton
            // shows the limit on this type.
            VouchLimitException limit = new();
            return errs.Contains(limit.Message) ? limit : new FollowingValidationException([.. errs]);
        });
}
