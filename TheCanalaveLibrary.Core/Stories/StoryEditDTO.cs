namespace TheCanalaveLibrary.Core;

/// <summary>
/// What <see cref="IStoryReadService.GetStoryForEditAsync"/> returns: the editable properties
/// (<see cref="StoryUpdateDTO"/>) plus <b>read echoes</b> the write path never reads: the status and
/// rejection reason, the cover and the takedown flag. The cover is not a property edit (owner ruling).
/// The editor shows it, sets it through <see cref="IStoryWriteService.UploadCoverArtAsync"/> (which
/// persists it) and clears it through <see cref="IStoryWriteService.RemoveCoverArtAsync"/>. Passing a
/// <see cref="StoryEditDTO"/> to <see cref="IStoryWriteService.UpdateStoryAsync"/> is harmless: the
/// echoes ride along unread.
/// </summary>
public class StoryEditDTO : StoryUpdateDTO
{
    /// <summary>
    /// Read echo only — ignored by <c>UpdateStoryAsync</c>. Lifecycle moves go through
    /// <c>TransitionStatusAsync</c> (owner ruling).
    /// </summary>
    public StoryStatusEnum StoryStatusId { get; set; }

    /// <summary>
    /// Read echo only: the moderator's rejection reason while the story is <c>Rejected</c>, null in
    /// every other status — so the author can see why before revising (spec §5.1).
    /// </summary>
    public string? RejectionReason { get; set; }

    /// <summary>The stored relative path of the current cover, or null. Read echo only.</summary>
    public string? CoverArtRelativeUrl { get; set; }

    /// <summary>
    /// Read echo only: a moderator has taken the story down. The author's edit read still returns such
    /// a story (owner ruling: a takedown never blocks the author's delete), and the editor then shows
    /// only its Delete story section — no property edits, no lifecycle moves (a taken-down story's status
    /// is frozen), no download (the export 404s). <c>ChapterEditorPage</c> treats it as not found.
    /// </summary>
    public bool IsTakenDown { get; set; }
}
