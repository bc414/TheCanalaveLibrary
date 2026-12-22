namespace TheCanalaveLibrary.Core;

/// <summary>
/// What one save changes of a <see cref="SavedTagSelection"/>, sent to
/// <see cref="ISavedTagSelectionWriteService.UpdateAsync"/>. A null value keeps what is stored: the sender
/// names only what the user changed, since the rest may have changed after its page read it. An empty
/// <see cref="Description"/> clears the note.
/// </summary>
public record SavedTagSelectionUpdate(
    string? Nickname = null,
    string? Description = null,
    bool? IsPublic = null,
    IReadOnlyList<int>? IncludedTagIds = null,
    IReadOnlyList<int>? ExcludedTagIds = null);
