using System.ComponentModel.DataAnnotations;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// View model for StoryPropertiesForm. Carries UI-only state (IsLoading, ServerValidationErrors)
/// and shields the form from the wire DTOs' server-only fields (AuthorId, StoryId, Slug).
/// Structured tag collections are built by the form on every selection change and read by the
/// page on submit. Does not implement IEditableStoryProperties: mapping lives at the page layer.
/// </summary>
public class StoryPropertiesViewModel : EditorFormViewModel
{
    [Required(ErrorMessage = "Title is required")]
    [MaxLength(StoryValidations.MaxTitleLength, ErrorMessage = "Title cannot exceed {1} characters.")]
    public string Title { get; set; } = string.Empty;

    [Required(ErrorMessage = "A short description is required.")]
    [MaxLength(StoryValidations.MaxShortDescriptionLength, ErrorMessage = "Short description cannot exceed {1} characters.")]
    public string? ShortDescription { get; set; }

    public Rating Rating { get; set; }

    // No StoryStatusId (WU-StoryLifecycle, owner ruling): the live status is not a form field — it moves only
    // through StoryLifecyclePanel → IStoryWriteService.TransitionStatusAsync.

    [MaxLength(512)]
    public string? CoverArtRelativeUrl { get; set; }

    /// <summary>
    /// Populated from EditorView.GetHtmlAsync() by the page before mapping to the DTO.
    /// Not bound via two-way binding — EditorView uses pull-on-submit.
    /// </summary>
    public string? LongDescription { get; set; }

    /// <summary>"Status when published" — Draft means not chosen yet.</summary>
    public StoryStatusEnum PostApprovalStatus { get; set; }

    /// <summary>
    /// Flat tag associations (Genre/ContentWarning/CrossoverFandom/Setting) with correct priorities.
    /// Built by the form on every selection change; read by the page when building the write DTO.
    /// </summary>
    public List<StoryTagDTO> SelectedFlatTags { get; set; } = new();

    public List<StoryCharacterDto> SelectedCharacters { get; set; } = new();
    public List<StoryCharacterPairingDto> SelectedPairings { get; set; } = new();

    /// <summary>The names of the tags selected, by their ids: a tag deleted since a draft was kept is named from here.</summary>
    public Dictionary<int, string> TagNames { get; set; } = new();

    // ── "Also posted on" external links + original dates (reframe, WU38d) ──
    public List<StoryExternalLinkEditDto> ExternalLinks { get; set; } = new();
    public DateOnly? OriginalPublishedDate { get; set; }
    public DateOnly? OriginalLastUpdatedDate { get; set; }

    // IsLoading and the server-error state (ServerValidationErrors + its session flag) come from
    // EditorFormViewModel: write them through ShowServerError/ClearServerErrors.
}
