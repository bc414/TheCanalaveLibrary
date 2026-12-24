namespace TheCanalaveLibrary.Core;

/// <summary>
/// Full payload for the chapter reading page. Bundles prev/next chapter numbers and the story's
/// rating so the L3 logic can render the "chapter rating exceeds story rating → skip to next"
/// warning without a second service call.
/// </summary>
public record ChapterReadingDto(
    int ChapterId,
    int StoryId,
    int ChapterNumber,
    string Title,
    /// <summary>Sanitized HTML — trusted stored content; never re-sanitize on display.</summary>
    string ChapterText,
    string? TopAuthorsNote,
    string? BottomAuthorsNote,
    int WordCount,
    /// <summary>
    /// Effective rating — resolved as <c>RawRating ?? StoryRating</c>. Always non-nullable;
    /// used by the reading page for warning display.
    /// </summary>
    Rating Rating,
    int? AuthorId,
    string AuthorName,
    /// <summary>The <c>SortOrder</c> of the version being displayed. 0 is the first version made,
    /// which need not be the primary.</summary>
    int VersionOrder,
    string? VersionName,
    /// <summary>This version's provenance (<c>ChapterContent.PublishDate</c>): when it became publicly
    /// readable; null while the chapter has never been published (an author's own draft). Not the
    /// chapter's publish anchor — that is <c>Chapter.FirstPublishedDate</c> (owner ruling).</summary>
    DateTime? PublishDate,
    /// <summary>False for a draft, for which <see cref="IChapterReadService.GetChapterForReadingAsync"/> answers
    /// null, even to its author.</summary>
    bool IsPublished,
    int? PreviousChapterNumber,
    int? NextChapterNumber,
    /// <summary>
    /// The parent story's rating — used by the reader page to decide whether to show a
    /// content-rating warning when this chapter's rating exceeds the story's ceiling.
    /// </summary>
    Rating StoryRating,
    /// <summary>
    /// Raw nullable rating from the DB — null means this version inherits the story's rating.
    /// Populated only by <see cref="IChapterReadService.GetChapterForEditAsync"/> for the
    /// edit-form's "Same as story" vs explicit-override display. Null on reading-page loads.
    /// </summary>
    Rating? RawRating = null,
    /// <summary>
    /// The viewer's <c>UserStoryInteraction.IsCompleted</c> for this story (false for anonymous
    /// viewers or no row). Feeds <c>CommentSection.UserHasCompletedStory</c> — the F26
    /// spoiler-reveal completion gate (2026-07-24; layer2-services.md
    /// §"<c>IsCompleted</c> auto-producer").
    /// </summary>
    bool ViewerHasCompletedStory = false,
    /// <summary>
    /// <c>Story.StoryStatusId == StoryStatusEnum.Completed</c>. Gates the reading page's
    /// <c>MarkCompletedAsync</c> trigger — the auto-producer only fires on Completed stories,
    /// never ongoing ones (2026-07-24).
    /// </summary>
    bool StoryIsComplete = false
);
