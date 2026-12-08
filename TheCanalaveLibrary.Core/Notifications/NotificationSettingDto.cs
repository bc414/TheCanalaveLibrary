namespace TheCanalaveLibrary.Core;

/// <summary>
/// Display DTO for a single notification type's user-preference setting. Returned by
/// <see cref="INotificationReadService.GetSettingsAsync"/>.
///
/// <para><b>EmailEnabled</b> and <b>Collapsed</b> are effective values, resolved <b>per field</b>
/// (owner ruling): the user's <c>UserNotificationSetting</c> column when it is non-NULL,
/// otherwise the type default (<c>NotificationType.DefaultEmailEnabled</c> /
/// <c>DefaultCollapsed</c>). The sparse-override model stores a field only where the user differs
/// from its default.</para>
/// </summary>
public record NotificationSettingDto(
    NotificationTypeEnum TypeId,
    NotificationCategoryEnum CategoryId,
    string DisplayName,
    string Description,
    /// <summary>Effective email preference (user override or type default).</summary>
    bool EmailEnabled,
    /// <summary>Effective collapsed preference (user override or type default).</summary>
    bool Collapsed
);
