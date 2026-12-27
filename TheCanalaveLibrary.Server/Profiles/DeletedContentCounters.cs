using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Takes what a hard delete removed off the counts of the members it stood in, after its commit
/// (<see cref="PostCommitCounter"/>), whether they, the author of what it stood on or a moderator deleted it: until the
/// daily recompute their profiles would count what is gone. What is left to that recompute:
/// <c>layer2-services.md</c> §"What a hard delete takes off".
/// </summary>
internal static class DeletedContentCounters
{
    internal static async Task StoryAsync(
        ILogger logger, ApplicationDbContext writeDb, int storyId, int? authorId, DeletedStory story)
    {
        int favorites = story.Readers.Count(r => r.IsFavorite);
        await PostCommitCounter.MoveAsync(logger,
            $"{nameof(UserStat.StoriesWritten)}, {nameof(UserStat.WordsWritten)}, {nameof(UserStat.RecommendationsReceived)} and {nameof(UserStat.FavoritesOnStories)}",
            storyId, () => writeDb.UserStats
                .Where(us => us.UserId == authorId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(us => us.StoriesWritten, us => us.StoriesWritten - 1)
                    .SetProperty(us => us.WordsWritten, us => us.WordsWritten - story.WordCount)
                    .SetProperty(us => us.RecommendationsReceived, us => us.RecommendationsReceived - story.Recommenders.Count)
                    .SetProperty(us => us.FavoritesOnStories, us => us.FavoritesOnStories - favorites)));
        // One each: nobody recommends a story twice.
        await PostCommitCounter.MoveAsync(logger, nameof(UserStat.RecommendationsWritten), storyId, () => writeDb.UserStats
            .Where(us => story.Recommenders.Contains(us.UserId))
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.RecommendationsWritten, us => us.RecommendationsWritten - 1)));
        await PostCommitCounter.MoveAsync(logger,
            $"{nameof(UserStat.StoriesRead)}, {nameof(UserStat.StoriesInProgress)} and {nameof(UserStat.StoriesIgnored)}",
            storyId, async () =>
            {
                // One statement for all who had marked the story alike.
                foreach (IGrouping<(bool Read, bool InProgress, bool Ignored), int> alike in story.Readers
                    .GroupBy(r => (r.IsCompleted, r.IsInProgress, r.IsIgnored), r => r.UserId)
                    .Where(alike => alike.Key != default))
                {
                    List<int> ids = [.. alike];
                    int read = alike.Key.Read ? 1 : 0, inProgress = alike.Key.InProgress ? 1 : 0, ignored = alike.Key.Ignored ? 1 : 0;
                    await writeDb.UserStats
                        .Where(us => ids.Contains(us.UserId))
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(us => us.StoriesRead, us => us.StoriesRead - read)
                            .SetProperty(us => us.StoriesInProgress, us => us.StoriesInProgress - inProgress)
                            .SetProperty(us => us.StoriesIgnored, us => us.StoriesIgnored - ignored));
                }
            });
        await CommentsAsync(logger, writeDb, storyId, story.CommentWriters);
    }

    internal static async Task BlogPostAsync(
        ILogger logger, ApplicationDbContext writeDb, int blogPostId, int? authorId, List<int?> commentWriters)
    {
        await PostCommitCounter.MoveAsync(logger, nameof(UserStat.BlogPostsWritten), blogPostId, () => writeDb.UserStats
            .Where(us => us.UserId == authorId)
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.BlogPostsWritten, us => us.BlogPostsWritten - 1)));
        await CommentsAsync(logger, writeDb, blogPostId, commentWriters);
    }

    internal static async Task RecommendationAsync(ILogger logger, ApplicationDbContext writeDb, Recommendation deleted)
    {
        await PostCommitCounter.MoveAsync(logger, nameof(UserStat.RecommendationsWritten), deleted.RecommendationId, () => writeDb.UserStats
            .Where(us => us.UserId == deleted.RecommenderId)
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.RecommendationsWritten, us => us.RecommendationsWritten - 1)));
        await PostCommitCounter.MoveAsync(logger, nameof(UserStat.RecommendationsReceived), deleted.RecommendationId, () => writeDb.UserStats
            .Where(us => writeDb.Stories.Any(s => s.StoryId == deleted.StoryId && s.AuthorId == us.UserId))
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.RecommendationsReceived, us => us.RecommendationsReceived - 1)));
    }

    /// <param name="logger">The calling service's.</param>
    /// <param name="writeDb">The calling service's.</param>
    /// <param name="deletedId">The comment, or what the comments stood on.</param>
    /// <param name="writers">The writer of each comment, as often as they wrote one; null where the account is gone.</param>
    internal static Task CommentsAsync(ILogger logger, ApplicationDbContext writeDb, long deletedId, List<int?> writers) =>
        PostCommitCounter.MoveAsync(logger, nameof(UserStat.CommentsWritten), deletedId, () => EachAsync(writeDb, writers, (stats, lost) => stats
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.CommentsWritten, us => us.CommentsWritten - lost))));

    /// <param name="logger">The calling service's.</param>
    /// <param name="writeDb">The calling service's.</param>
    /// <param name="deletedUserId">The account whose favorites went with it.</param>
    /// <param name="authors">The author of each story it had as a favorite; null where that account is gone.</param>
    internal static Task FavoritesAsync(ILogger logger, ApplicationDbContext writeDb, int deletedUserId, List<int?> authors) =>
        PostCommitCounter.MoveAsync(logger, nameof(UserStat.FavoritesOnStories), deletedUserId, () => EachAsync(writeDb, authors, (stats, lost) => stats
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.FavoritesOnStories, us => us.FavoritesOnStories - lost))));

    /// <summary>Takes from each member as many as they are named times, in one statement for all who lose the same number.</summary>
    private static async Task EachAsync(ApplicationDbContext writeDb, List<int?> members, Func<IQueryable<UserStat>, int, Task> take)
    {
        foreach (IGrouping<int, int> losing in members.OfType<int>().CountBy(id => id).GroupBy(m => m.Value, m => m.Key))
        {
            List<int> ids = [.. losing];
            await take(writeDb.UserStats.Where(us => ids.Contains(us.UserId)), losing.Key);
        }
    }
}
