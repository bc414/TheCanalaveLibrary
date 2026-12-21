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

    public async Task MarkAllAsReadAsync()
    {
        HttpResponseMessage response =
            await Http.PostAsync("api/notifications/mark-all-read", content: null);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task SetSettingAsync(NotificationTypeEnum notifType, bool emailEnabled, bool collapsed)
    {
        HttpResponseMessage response = await Http.PutAsync(
            $"api/notifications/settings/{(short)notifType}" +
            $"?emailEnabled={(emailEnabled ? "true" : "false")}&collapsed={(collapsed ? "true" : "false")}",
            content: null);
        await ThrowIfWriteFailedAsync(response);
    }

    private static Task ThrowIfWriteFailedAsync(HttpResponseMessage response) =>
        ClientHttpHelpers.ThrowIfWriteFailedAsync(response, errs => new UserSettingsValidationException([.. errs]));
}
