using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Layer-5 API surface for <see cref="INotificationReadService"/> / <see cref="INotificationWriteService"/>.
/// Thin pass-throughs: no business logic here — the service is the single
/// enforcement point.
/// <para>
/// <b>Scope — component-reachable surface only.</b> The semantic generation methods live on the
/// server-only <see cref="INotificationProducer"/>, called in-process by other write services after
/// their own commit (<c>layer2-services.md</c> §"Notification Generation"), and get no endpoint here.
/// Mapping them would be a privilege-escalation surface (e.g. a WASM client could otherwise mint
/// arbitrary <c>AccountBanned</c>/<c>StoryApproved</c> notifications for any user).
/// </para>
/// <para>
/// Every endpoint requires authentication (<see cref="INotificationReadService"/>'s own doc comment:
/// "all methods are self-scoped… sourced from IActiveUserContext") — the whole cluster is per-user
/// data, same blanket-gate rationale as <c>UserStoryInteractionEndpoints</c>, rather than the
/// per-endpoint public/private judgment call layer5-wasm.md normally calls for. The service's
/// anonymous-safe zero/empty-return behavior is therefore moot over HTTP: the cookie handler's 401
/// (Program.cs <c>OnRedirectToLogin</c>) always wins before the service runs.
/// </para>
/// <para>
/// Writes wrap in the shared <see cref="EndpointHelpers.ExecuteAsync"/> for exception→status
/// translation (layer5-wasm.md §"The Error-Translation Contract"); it is what turns the settings
/// write's <see cref="UserSettingsValidationException"/> for an unknown type into a 400.
/// </para>
/// </summary>
public static class NotificationEndpoints
{
    public static WebApplication MapNotificationEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/notifications").RequireAuthorization();

        // ── Reads ──

        group.MapGet("/unread-count", async (INotificationReadService notifications) =>
            Results.Ok(await notifications.GetUnreadCountAsync()));

        group.MapGet("/feed", async (
                INotificationReadService notifications, int page, int pageSize, NotificationFeedOrder order) =>
            Results.Ok(await notifications.GetFeedAsync(page, pageSize, order)));

        group.MapGet("/", async (
                INotificationReadService notifications,
                int page,
                int pageSize,
                NotificationFeedOrder order = NotificationFeedOrder.NewestFirst) =>
            Results.Ok(await notifications.GetNotificationsAsync(page, pageSize, order)));

        group.MapGet("/settings", async (INotificationReadService notifications) =>
            Results.Ok(await notifications.GetSettingsAsync()));

        // ── Writes ──

        group.MapPost("/{notificationId:long}/mark-read",
            (INotificationWriteService notifications, long notificationId) =>
                EndpointHelpers.NoContentAsync(() => notifications.MarkAsReadAsync(notificationId)));

        group.MapPost("/mark-all-read", (INotificationWriteService notifications, long newestId) =>
            EndpointHelpers.NoContentAsync(() => notifications.MarkAllAsReadAsync(newestId)));

        group.MapPut("/settings/{notifType}", (
                INotificationWriteService notifications,
                NotificationTypeEnum notifType,
                bool? emailEnabled,
                bool? collapsed) =>
            EndpointHelpers.NoContentAsync(() => notifications.SetSettingAsync(notifType, emailEnabled, collapsed)));

        return app;
    }
}
