using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// In-memory <see cref="INotificationWriteService"/> (and, via inheritance, read service) for
/// bUnit tests (WU-TagFanon added it). Seed
/// <see cref="UnreadCount"/>/<see cref="Settings"/>; setting writes record into
/// <see cref="SettingCalls"/>.
/// </summary>
public sealed class FakeNotificationWriteService : INotificationWriteService
{
    public int UnreadCount { get; set; }
    public NotificationSettingDto[] Settings { get; set; } = [];

    public List<(NotificationTypeEnum Type, bool Email, bool Collapsed)> SettingCalls { get; } = [];

    // ── Read side ─────────────────────────────────────────────────────────────
    public Task<int> GetUnreadCountAsync() => Task.FromResult(UnreadCount);
    public Task<int> GetTotalCountAsync() => Task.FromResult(0);
    public Task<NotificationDto[]> GetNotificationsAsync(
        int page, int pageSize, NotificationFeedOrder order = NotificationFeedOrder.NewestFirst) =>
        Task.FromResult(Array.Empty<NotificationDto>());
    public Task<NotificationSettingDto[]> GetSettingsAsync() => Task.FromResult(Settings);

    // ── User-facing writes ────────────────────────────────────────────────────
    public Task MarkAsReadAsync(long notificationId) => Task.CompletedTask;
    public Task MarkAllAsReadAsync() => Task.CompletedTask;
    public Task SetSettingAsync(NotificationTypeEnum notifType, bool emailEnabled, bool collapsed)
    { SettingCalls.Add((notifType, emailEnabled, collapsed)); return Task.CompletedTask; }
}
