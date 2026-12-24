using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// The per-viewer state map kept by a host that renders StoryCard panels beside
/// <see cref="ReadItLaterRecommendationCard"/>s. Each update returns a new map, since the map
/// the read service returns is read-only.
/// </summary>
public static class UserStoryInteractionStateMap
{
    /// <summary>A StoryCard panel's accepted flush: its story's entry follows, so a Read It Later
    /// cleared in the panel re-enables the recommendation card beside it. Null leaves the map as it is.</summary>
    public static IReadOnlyDictionary<int, UserStoryInteractionStateDto> With(
        this IReadOnlyDictionary<int, UserStoryInteractionStateDto> states, UserStoryInteractionStateDto? saved) =>
        saved is null ? states : new Dictionary<int, UserStoryInteractionStateDto>(states) { [saved.StoryId] = saved };

    /// <summary>After a recommendation card's Read It Later (owner ruling): the story's entry becomes
    /// its row in <paramref name="reread"/>, so the StoryCard panel shows the save. A re-read without the row still knows the save, so the entry is
    /// marked locally. The host calls it on its map as it stands after the re-read's await, so an
    /// entry that changed during the read is kept.</summary>
    public static IReadOnlyDictionary<int, UserStoryInteractionStateDto> WithReadItLaterSaved(
        this IReadOnlyDictionary<int, UserStoryInteractionStateDto> states, int storyId,
        IReadOnlyDictionary<int, UserStoryInteractionStateDto> reread) =>
        states.With(reread.GetValueOrDefault(storyId)
            ?? (states.GetValueOrDefault(storyId) ?? UserStoryInteractionStateDto.AllFalse(storyId)) with { IsReadItLater = true });
}
