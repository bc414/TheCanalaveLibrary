namespace TheCanalaveLibrary.Core;

/// <summary>
/// Write side of the Series service contract (WU41). Every method requires an
/// authenticated user; membership mutations additionally require
/// <c>Series.AuthorId == Story.AuthorId == ActiveUser.UserId</c> — a series holds only the owner's
/// own stories (WU41 settled decision, owner ruling).
/// </summary>
public interface ISeriesWriteService : ISeriesReadService
{
    /// <summary>Creates a new series owned by the current user. Throws <see cref="SeriesValidationException"/>
    /// on invalid input or a duplicate name for this author, and <see cref="WriteRateLimitExceededException"/>
    /// (<see cref="WriteActionKind.ContentCreate"/>, owner ruling) when the caller's bucket is empty —
    /// checked first, after the auth guard.</summary>
    Task<int> CreateSeriesAsync(CreateSeriesDto dto);

    /// <summary>Renames/redescribes a series. Owner-only — throws <see cref="UnauthorizedAccessException"/>
    /// otherwise.</summary>
    Task UpdateSeriesAsync(UpdateSeriesDto dto);

    /// <summary>Deletes a series (cascade clears its <c>SeriesEntry</c> rows; member stories are
    /// untouched). Owner-only.</summary>
    Task DeleteSeriesAsync(int seriesId);

    /// <summary>
    /// Appends <paramref name="storyId"/> to the end of the series (next <c>OrderIndex</c>).
    /// Idempotent — a no-op if already a member. Throws <see cref="UnauthorizedAccessException"/>
    /// unless the caller owns both the series and the story.
    /// </summary>
    Task AddStoryAsync(int seriesId, int storyId);

    /// <summary>Removes a story from a series. Owner-only. Idempotent — a no-op if not a member.</summary>
    Task RemoveStoryAsync(int seriesId, int storyId);

    /// <summary>
    /// Exchanges the places of two stories the owner's list shows one right below the other. Owner-only.
    /// The caller names only the pair, never its whole order, which another tab may have changed since.
    /// Throws <see cref="SeriesValidationException"/>, moving nothing, when the pair no longer stands so.
    /// A taken-down story between the two, which that list does not show, keeps its place.
    /// </summary>
    Task SwapStoriesAsync(int seriesId, int upperStoryId, int lowerStoryId);
}
