using Microsoft.Extensions.Logging;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// The viewer's interaction marks, as every page and section that shows them beside a story reads
/// them. A WASM tab whose session expired after the page loaded still reads as signed in, and the
/// read's refusal must never reach the error boundary that holds the page or section, so a
/// <see cref="SessionExpiredException"/> logs a Warning and the stories render unmarked. Only that
/// refusal: the panel writes all six bits from what it was handed, and an expired session's write is
/// refused too, while after any other failure an unmarked panel would write false over every mark
/// the viewer holds on the story, so that failure reaches the boundary.
/// </summary>
public static class UserStoryInteractionMarks
{
    /// <summary>The marks of <paramref name="storyIds"/>, or none after an expired session's refusal.</summary>
    public static async Task<IReadOnlyDictionary<int, UserStoryInteractionStateDto>> GetStatesOrUnmarkedAsync(
        this IUserStoryInteractionReadService reads, IReadOnlyList<int> storyIds, ILogger logger)
    {
        try
        {
            return await reads.GetStatesByStoryIdsAsync(storyIds);
        }
        catch (SessionExpiredException ex)
        {
            logger.LogWarning(ex, "Interaction-mark read refused for {StoryCount} stories — they render unmarked",
                storyIds.Count);
            return new Dictionary<int, UserStoryInteractionStateDto>();
        }
    }

    /// <summary>One story's marks, or null, which the interaction panel shows as all-false, after an
    /// expired session's refusal.</summary>
    public static async Task<UserStoryInteractionStateDto?> GetStateOrUnmarkedAsync(
        this IUserStoryInteractionReadService reads, int storyId, ILogger logger)
    {
        try
        {
            return await reads.GetStateAsync(storyId);
        }
        catch (SessionExpiredException ex)
        {
            logger.LogWarning(ex, "Interaction-mark read refused for story {StoryId} — it renders unmarked", storyId);
            return null;
        }
    }
}
