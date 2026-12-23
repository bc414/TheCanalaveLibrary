namespace TheCanalaveLibrary.Core;

/// <summary>
/// Write side of the Story Arcs contract (WU45). All methods are author-gated: the
/// caller must be the story's author. Range rules (Start ≥ 1, Start ≤ End, no overlap with any
/// other arc of the same story, unique title per story) are enforced here — deliberately
/// service-layer business logic, not DB constraints (WU45 settled, owner ruling).
/// Chapter reorder/delete adjusts arc bounds in <c>IChapterWriteService</c>, not here.
/// </summary>
public interface IStoryArcWriteService : IStoryArcReadService
{
    /// <returns>The new <c>StoryArc.StoryArcId</c>.</returns>
    /// <exception cref="StoryArcValidationException">Range/title validation failed, or the chapters were
    /// renumbered since the list the range was picked from.</exception>
    /// <exception cref="KeyNotFoundException">Story not found.</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not the story's author.</exception>
    /// <exception cref="WriteRateLimitExceededException">The caller's <see cref="WriteActionKind.ContentCreate"/>
    /// bucket is empty (owner ruling) — checked first, after the auth guard.</exception>
    Task<int> CreateArcAsync(CreateStoryArcDto dto);

    /// <exception cref="StoryArcValidationException">Range/title validation failed, or the chapters were
    /// renumbered since the list the range was picked from.</exception>
    /// <exception cref="KeyNotFoundException">Arc not found.</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not the story's author.</exception>
    Task UpdateArcAsync(UpdateStoryArcDto dto);

    /// <summary>Deletes an arc. The chapters it covered simply become arc-less (gap) chapters.</summary>
    /// <exception cref="KeyNotFoundException">Arc not found.</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not the story's author.</exception>
    Task DeleteArcAsync(int storyArcId);
}
