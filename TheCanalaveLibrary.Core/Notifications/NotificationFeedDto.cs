namespace TheCanalaveLibrary.Core;

/// <summary>
/// One page of the viewer's notifications, with how many they have in all, read and unread, and the newest of them:
/// what <see cref="INotificationWriteService.MarkAllAsReadAsync"/> goes up to, 0 without any.
/// </summary>
public record NotificationFeedDto(NotificationDto[] Items, int TotalCount, long NewestId);
