namespace TheCanalaveLibrary.Core;

/// <summary>
/// Input for editing an existing recommendation. <see cref="Text"/> is raw HTML from the editor;
/// the write service re-sanitizes it before persisting. <see cref="RevisionNoteShown"/> is the note of the revision
/// request that the page showed as answered by this edit, null where it showed none.
/// </summary>
public record UpdateRecommendationDto(int RecommendationId, string Text, string? RevisionNoteShown);
