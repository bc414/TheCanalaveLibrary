namespace TheCanalaveLibrary.Core;

/// <summary>
/// Write side of the Notifications feature cluster: the current user's own mutations. Inherits the
/// read interface so components/services that need both read and write can inject a single service.
/// The producers are on the server's <c>INotificationProducer</c>.
/// </summary>
public interface INotificationWriteService : INotificationReadService
{
    // ── Read-side mutations ──────────────────────────────────────────────────────

    /// <summary>
    /// Marks a single notification as read. Silently no-ops if the notification
    /// does not belong to the current user or is already read.
    /// </summary>
    Task MarkAsReadAsync(long notificationId);

    /// <summary>
    /// Marks all unread notifications belonging to the current user as read.
    /// </summary>
    Task MarkAllAsReadAsync();

    // ── Settings ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Sets the current user's preference override for <paramref name="notifType"/>.
    ///
    /// <para><b>Sparse model, per field (owner ruling):</b> the two arguments are effective
    /// values. Each one equal to its type default is stored as NULL (NULL = use the default), so a
    /// later default change reaches that field; the override row is deleted when both are NULL and
    /// upserted otherwise.</para>
    /// </summary>
    /// <exception cref="UserSettingsValidationException">The type is not a seeded notification type.</exception>
    Task SetSettingAsync(NotificationTypeEnum notifType, bool emailEnabled, bool collapsed);
}
