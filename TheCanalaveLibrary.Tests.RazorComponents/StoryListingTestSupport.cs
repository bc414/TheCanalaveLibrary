using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// The plain story listing for tests where only its id and title matter. Tests that assert on
/// other listing fields keep builders of their own.
/// </summary>
internal static class StoryListingTestSupport
{
    public static StoryListingDto MakeStory(int id = 1, string? title = null) =>
        new(id, title ?? $"Story {id}", null, null, null, "Author", 5_000,
            StoryStatusEnum.InProgress, Rating.T, DateTime.UtcNow, []);
}
