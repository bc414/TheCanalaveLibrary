namespace TheCanalaveLibrary.Core;

/// <summary>A reviewed import to store: <paramref name="Drafts"/> as chapters of the story, in their order.</summary>
public record ImportChaptersDto(int StoryId, IReadOnlyList<ImportedChapterDraft> Drafts);
