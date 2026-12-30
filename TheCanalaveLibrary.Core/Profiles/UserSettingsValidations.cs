namespace TheCanalaveLibrary.Core;

/// <summary>
/// Tier-2 validation for the profile, reader, privacy and author settings DTOs: the write service throws
/// <see cref="UserSettingsValidationException"/> when a <c>CanSave</c> list is not empty. The bounds are
/// also those of the forms' inputs, of the tagline's column and of the <c>ck_users_*</c> checks, but for
/// <see cref="DefaultSearchSorts"/>, whose check is wider.
/// </summary>
public static class UserSettingsValidations
{
    public const int MaxTaglineLength = 256;
    public const int MaxFontNameLength = 100;
    public const int MinFontSize = 12;
    public const int MaxFontSize = 32;
    public const float MinLineHeight = 1f;
    public const float MaxLineHeight = 3f;
    public const int MinTextWidth = 400;
    public const int MaxTextWidth = 1400;

    /// <summary>
    /// The sorts Discover can open with. The database's check admits every <see cref="DefaultSortOrder"/>, since /settings
    /// once saved any of them: a stored one that is not among these counts as <see cref="DefaultSortOrder.Random"/>.
    /// </summary>
    public static readonly IReadOnlyList<DefaultSortOrder> DefaultSearchSorts =
        [DefaultSortOrder.Random, DefaultSortOrder.DatePublished];

    public static List<string> CanSave(this UpdateProfileDto dto) =>
        dto.Tagline?.Trim().Length > MaxTaglineLength
            ? [$"The tagline must be {MaxTaglineLength} characters or fewer."]
            : [];

    /// <summary>The page size is not checked here: its ceiling is the server's own paging limit.</summary>
    public static List<string> CanSave(this ReaderSettingsDto dto)
    {
        List<string> errors = [];
        if (dto.FontName?.Length > MaxFontNameLength)
            errors.Add($"The font name must be {MaxFontNameLength} characters or fewer.");
        if (dto.FontSize is < MinFontSize or > MaxFontSize)
            errors.Add($"The font size must be between {MinFontSize} and {MaxFontSize}.");
        if (dto.LineHeight is not (>= MinLineHeight and <= MaxLineHeight)) // refuses NaN too
            errors.Add($"The line height must be between {MinLineHeight} and {MaxLineHeight}.");
        if (dto.TextWidth is < MinTextWidth or > MaxTextWidth)
            errors.Add($"The max text width must be between {MinTextWidth} and {MaxTextWidth}.");
        if (!DefaultSearchSorts.Contains(dto.DefaultSearchSort))
            errors.Add("Choose a valid default search sort.");
        if (!Enum.IsDefined(dto.ReadingBackground))
            errors.Add("Choose a valid reading background.");
        if (!Enum.IsDefined(dto.SavedTagSelectionSort))
            errors.Add("Choose a valid saved tag selections sort.");
        return errors;
    }

    public static List<string> CanSave(this PrivacySettingsDto dto)
    {
        List<string> errors = [];
        if (!Enum.IsDefined(dto.ProfileVisibility))
            errors.Add("Choose a valid profile visibility.");
        if (!Enum.IsDefined(dto.AllowProfileComments))
            errors.Add("Choose a valid profile comment wall setting.");
        if (!Enum.IsDefined(dto.AllowPrivateMessages))
            errors.Add("Choose a valid private messages setting.");
        return errors;
    }

    /// <summary>The pinned story is not checked here: that needs the database.</summary>
    public static List<string> CanSave(this AuthorSettingsDto dto) =>
        Enum.IsDefined(dto.DefaultStoryRating) ? [] : ["Choose a valid default story rating."];
}
