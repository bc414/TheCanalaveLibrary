using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// In-memory <see cref="INotificationWriteService"/> (and, via inheritance, read service) for
/// bUnit tests (WU-TagFanon added it). Seed
/// <see cref="UnreadCount"/>/<see cref="Settings"/>/<see cref="Notifications"/>; setting writes
/// record into <see cref="SettingCalls"/>; set <see cref="WriteFailure"/> to refuse every write, or
/// <see cref="FeedFailure"/> every read of the feed; enqueue into <see cref="Writes"/> to hold a write or
/// answer it alone.
/// </summary>
public sealed class FakeNotificationWriteService : INotificationWriteService
{
    public int UnreadCount { get; set; }
    public NotificationSettingDto[] Settings { get; set; } = [];
    public NotificationDto[] Notifications { get; set; } = [];
    public Exception? WriteFailure { get; set; }
    public Exception? FeedFailure { get; set; }

    public List<(NotificationTypeEnum Type, bool? Email, bool? Collapsed)> SettingCalls { get; } = [];
    /// <summary>What the next writes answer, in turn; once empty, <see cref="WriteFailure"/> decides.</summary>
    public Queue<Task> Writes { get; } = new();

    // ── Read side ─────────────────────────────────────────────────────────────
    public Task<int> GetUnreadCountAsync() => Task.FromResult(UnreadCount);
    public Task<NotificationDto[]> GetNotificationsAsync(
        int page, int pageSize, NotificationFeedOrder order = NotificationFeedOrder.NewestFirst) =>
        FeedFailure is null ? Task.FromResult(Notifications) : Task.FromException<NotificationDto[]>(FeedFailure);
    public async Task<NotificationFeedDto> GetFeedAsync(int page, int pageSize, NotificationFeedOrder order) =>
        new(await GetNotificationsAsync(page, pageSize, order), Notifications.Length,
            Notifications.Select(n => n.NotificationId).DefaultIfEmpty().Max());
    public Task<NotificationSettingDto[]> GetSettingsAsync() => Task.FromResult(Settings);

    // ── User-facing writes ────────────────────────────────────────────────────
    public Task MarkAsReadAsync(long notificationId) => Write();
    public Task MarkAllAsReadAsync(long newestId) => Write();
    public Task SetSettingAsync(NotificationTypeEnum notifType, bool? emailEnabled, bool? collapsed)
    { SettingCalls.Add((notifType, emailEnabled, collapsed)); return Write(); }

    private Task Write() =>
        Writes.TryDequeue(out Task? write) ? write
        : WriteFailure is null ? Task.CompletedTask : Task.FromException(WriteFailure);
}
