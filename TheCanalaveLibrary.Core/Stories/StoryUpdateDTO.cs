using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Core;

/// <summary>
/// Data Transfer Object for sending a story's edited properties back to the server. The edit read,
/// <c>GetStoryForEditAsync</c>, returns <see cref="StoryEditDTO"/>: these plus the read echoes.
/// </summary>
public class StoryUpdateDTO : IEditableStoryProperties
{
    public int StoryId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? ShortDescription { get; set; } = string.Empty;
    public Rating Rating { get; set; }

    // No StoryStatusId, RejectionReason or CoverArtRelativeUrl (owner rulings): UpdateStoryAsync
    // changes neither status nor cover. The editor reads them from StoryEditDTO's read echoes.
    public string? LongDescription { get; set; }
    public StoryStatusEnum PostApprovalStatus { get; set; }
    public List<IStoryTag> StoryTags { get; set; } = new();
    public List<StoryCharacterDto> StoryCharacters { get; set; } = new();
    public List<StoryCharacterPairingDto> StoryCharacterPairings { get; set; } = new();

    // "Also posted on" links + original dates (WU38d). Deliberately NOT on
    // IEditableStoryProperties — links are separate rows the write service syncs, not story
    // properties the shared mapper copies.
    public List<StoryExternalLinkEditDto> ExternalLinks { get; set; } = new();
    public DateOnly? OriginalPublishedDate { get; set; }
    public DateOnly? OriginalLastUpdatedDate { get; set; }
}
