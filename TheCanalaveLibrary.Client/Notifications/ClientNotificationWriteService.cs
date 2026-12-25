using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Client;

/// <summary>
/// WASM-side <see cref="INotificationWriteService"/>. Inherits the read impl (CQRS-lite), mirroring
/// ServerNotificationWriteService : ServerNotificationReadService. Auth rides the same-origin
/// Identity cookie — WASM's fetch-backed HttpClient sends it automatically for same-origin requests.
/// Each method calls NotificationEndpoints.cs and delegates the standard status-code mapping to
/// <see cref="ClientHttpHelpers.ThrowIfWriteFailedAsync"/>; the settings write's 400 (an unknown
/// type) rebuilds as <see cref="UserSettingsValidationException"/>, its server type.
/// </summary>
public sealed class ClientNotificationWriteService(HttpClient http)
    : ClientNotificationReadService(http), INotificationWriteService
{
    public async Task MarkAsReadAsync(long notificationId)
    {
        HttpResponseMessage response =
            await Http.PostAsync($"api/notifications/{notificationId}/mark-read", content: null);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task MarkAllAsReadAsync(long newestId)
    {
        HttpResponseMessage response =
            await Http.PostAsync($"api/notifications/mark-all-read?newestId={newestId}", content: null);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task SetSettingAsync(NotificationTypeEnum notifType, bool? emailEnabled, bool? collapsed)
    {
        // A field the caller leaves null stays out of the query, which the endpoint reads as null.
        HttpResponseMessage response = await Http.PutAsync(
            $"api/notifications/settings/{(short)notifType}?" +
            (emailEnabled is bool email ? $"emailEnabled={email}&" : "") +
            (collapsed is bool fold ? $"collapsed={fold}" : ""),
            content: null);
        await ThrowIfWriteFailedAsync(response);
    }

    private static Task ThrowIfWriteFailedAsync(HttpResponseMessage response) =>
        ClientHttpHelpers.ThrowIfWriteFailedAsync(response, errs => new UserSettingsValidationException([.. errs]));
}
