namespace TheCanalaveLibrary.Core;

/// <summary>
/// Pure domain validation for Saved Tag Selections (WU43). No EF dependency — the
/// service layer passes in pre-fetched values (nickname-exists) so these methods
/// are unit-testable directly. Mirrors <c>TagValidations</c>'s "pure rules, service supplies context"
/// shape.
/// </summary>
public static class SavedTagSelectionValidations
{
    public const int MaxNicknameLength = 100;
    public const int MaxDescriptionLength = 280;

    /// <summary>
    /// Validates a <see cref="SavedTagSelectionInput"/> and returns validation errors, or an empty
    /// list when valid. <paramref name="nicknameExists"/> is the caller's pre-fetched
    /// "another selection of this user already has this nickname" check (excluding the row being
    /// updated, when applicable).
    /// </summary>
    public static List<string> CanSave(this SavedTagSelectionInput dto, bool nicknameExists)
    {
        List<string> errors = [];

        if (string.IsNullOrWhiteSpace(dto.Nickname))
            errors.Add("Nickname must not be empty.");
        else if (dto.Nickname.Trim().Length > MaxNicknameLength)
            errors.Add($"Nickname must be {MaxNicknameLength} characters or fewer.");

        if (dto.Description is { Length: > MaxDescriptionLength })
            errors.Add($"Description must be {MaxDescriptionLength} characters or fewer.");

        if (dto.IncludedTagIds.Count == 0 && dto.ExcludedTagIds.Count == 0)
            errors.Add("A saved selection must include or exclude at least one tag.");

        // The filter a selection loads into reads no more than this per list.
        if (dto.IncludedTagIds.Distinct().Count() > StoryFilterDto.MaxTerms)
            errors.Add($"A saved selection can include at most {StoryFilterDto.MaxTerms} tags.");
        if (dto.ExcludedTagIds.Distinct().Count() > StoryFilterDto.MaxTerms)
            errors.Add($"A saved selection can exclude at most {StoryFilterDto.MaxTerms} tags.");

        if (nicknameExists)
            errors.Add($"You already have a saved selection named \"{dto.Nickname.Trim()}\".");

        return errors;
    }
}
