using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// What is deleted goes off the counts of everyone it stood in, at once, and the recompute then finds nothing to
/// correct: a story, a blog post of each subtype, a recommendation, a comment and an account, by their owner and by a
/// moderator's hard delete. Until the daily pass a profile counted a story that was gone, its author's as written and a
/// reader's as finished, and a group or site post was not counted at all.
/// <para>Seeding: the rows are inserted directly, so each test runs the recompute before it deletes
/// (<see cref="ReconcileAsync"/>). The Other wrote and follows more than what goes, so that a count set to 0 shows.</para>
/// Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class DeletedContentCounterTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _authorId;
    private int _otherId;
    private int _thirdId;
    private int _modId;
    private int _keptStoryId;
    private int _keptChapterId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _authorId = await SeedUserAsync("Author");
        _otherId = await SeedUserAsync("Other");
        _thirdId = await SeedUserAsync("Third");
        _modId = await SeedUserAsync("Mod");
        _keptStoryId = await SeedStoryAsync(_authorId);
        _keptChapterId = await SeedChapterAsync(_keptStoryId);
        await SeedRecommendationAsync(_otherId, _keptStoryId);
        await AddAsync(On(_keptChapterId, _otherId));
        await ExecuteAsync($"UPDATE stories SET word_count = 7 WHERE story_id = {_keptStoryId};");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStory_GoesWithItsWords_ItsComments_ItsRecommendations_AndItsReadersMarks(bool byModerator)
    {
        int storyId = await SeedStoryAsync(_authorId);
        await ExecuteAsync($"UPDATE stories SET word_count = 100 WHERE story_id = {storyId};");
        int first = await SeedChapterAsync(storyId), second = await SeedChapterAsync(storyId, chapterNumber: 2);
        await AddAsync(On(first, _otherId), On(second, _otherId), On(second, _thirdId), On(first, _authorId), On(first, null));
        await SeedRecommendationAsync(_otherId, storyId);
        await SeedRecommendationAsync(_thirdId, storyId);
        await SeedRecommendationAsync(null, storyId);
        await AddAsync(
            new UserStoryInteraction { UserId = _otherId, StoryId = storyId, HasStarted = true, IsCompleted = true, IsFavorite = true },
            new UserStoryInteraction { UserId = _thirdId, StoryId = storyId, HasStarted = true, IsIgnored = true },
            new UserStoryInteraction { UserId = _authorId, StoryId = storyId, IsFavorite = true },
            new UserStoryInteraction { UserId = _otherId, StoryId = _keptStoryId, IsCompleted = true, IsFavorite = true });
        await ReconcileAsync();
        (await CountsAsync(_authorId)).Should().Be(new Counts(Stories: 2, Words: 107, Comments: 1, RecsReceived: 4, Favorites: 3));
        (await CountsAsync(_otherId)).Should().Be(new Counts(Comments: 3, RecsGiven: 2, Read: 2));
        (await CountsAsync(_thirdId)).Should().Be(new Counts(Comments: 1, RecsGiven: 1, InProgress: 1, Ignored: 1));

        if (byModerator) await HardDeleteAsync(ReportedEntityType.Story, storyId);
        else await AsAsync<IStoryWriteService>(_authorId, s => s.DeleteStoryAsync(storyId));

        (await CountsAsync(_authorId)).Should().Be(new Counts(Stories: 1, Words: 7, RecsReceived: 1, Favorites: 1));
        (await CountsAsync(_otherId)).Should().Be(new Counts(Comments: 1, RecsGiven: 1, Read: 1));
        (await CountsAsync(_thirdId)).Should().Be(new Counts());
        await NothingIsCorrectedAsync();
    }

    [Theory]
    [InlineData("profile", false)]
    [InlineData("profile", true)]
    [InlineData("group", false)]
    [InlineData("group", true)]
    [InlineData("site", false)]
    [InlineData("site", true)]
    public async Task ABlogPost_IsCountedOnceMade_AndGoesWithItsComments(string subtype, bool byHardDelete)
    {
        await ReconcileAsync();
        SetActiveUser(FakeActiveUserContext.Moderator(_thirdId)); // whom the author of a site post has to be
        int postId;
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            IBlogPostWriteService posts = scope.ServiceProvider.GetRequiredService<IBlogPostWriteService>();
            postId = subtype switch
            {
                "profile" => await posts.CreateProfileBlogPostAsync(new() { Title = "A post", Content = "<p>Hi.</p>" }),
                "group" => await posts.CreateGroupBlogPostAsync(new()
                {
                    GroupId = await scope.ServiceProvider.GetRequiredService<IGroupWriteService>().CreateGroupAsync(new() { GroupName = "Trainers" }),
                    Title = "A post", Content = "<p>Hi.</p>",
                }),
                _ => await posts.CreateSiteBlogPostAsync(new() { Title = "A post", Content = "<p>Hi.</p>" }),
            };
        }
        int groups = subtype == "group" ? 1 : 0;
        (await CountsAsync(_thirdId)).Should().Be(new Counts(Posts: 1, Groups: groups));
        await NothingIsCorrectedAsync();

        await AddAsync(Of(postId, _otherId), Of(postId, _otherId), Of(postId, _authorId));
        await ReconcileAsync();
        if (byHardDelete) await HardDeleteAsync(ReportedEntityType.BlogPost, postId);
        else if (subtype == "profile") await AsAsync<IBlogPostWriteService>(_thirdId, s => s.DeleteBlogPostAsync(postId));
        else if (subtype == "group") await AsAsync<IBlogPostWriteService>(_thirdId, s => s.DeleteGroupBlogPostAsync(postId));
        else
        {
            // Not its author: any moderator may.
            SetActiveUser(FakeActiveUserContext.Moderator(_modId));
            await InScopeAsync<IBlogPostWriteService>(s => s.DeleteSiteBlogPostAsync(postId));
        }

        (await CountsAsync(_thirdId)).Should().Be(new Counts(Groups: groups));
        (await CountsAsync(_otherId)).Should().Be(new Counts(Comments: 1, RecsGiven: 1));
        (await CountsAsync(_modId)).Should().Be(new Counts());
        await NothingIsCorrectedAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARecommendation_GoesFromBothEnds(bool byModerator)
    {
        int recommendationId = await SeedRecommendationAsync(_thirdId, _keptStoryId);
        await ReconcileAsync();

        if (byModerator) await HardDeleteAsync(ReportedEntityType.Recommendation, recommendationId);
        else await AsAsync<IRecommendationWriteService>(_thirdId, s => s.DeleteAsync(recommendationId));

        (await CountsAsync(_thirdId)).Should().Be(new Counts());
        (await CountsAsync(_authorId)).Should().Be(new Counts(Stories: 1, Words: 7, RecsReceived: 1));
        await NothingIsCorrectedAsync();
    }

    /// <summary>By its writer, or by a moderator or the story's author, who are not its writer.</summary>
    [Theory]
    [InlineData("writer")]
    [InlineData("author")]
    [InlineData("moderator")]
    public async Task AComment_GoesFromItsWriter(string by)
    {
        ChapterComment comment = On(_keptChapterId, _otherId);
        await AddAsync(comment, On(_keptChapterId, _authorId));
        await ReconcileAsync();

        if (by == "moderator") await HardDeleteAsync(ReportedEntityType.Comment, comment.CommentId);
        else await AsAsync<ICommentWriteService>(by == "writer" ? _otherId : _authorId, s => s.DeleteCommentAsync(comment.CommentId, comment.DateEdited));

        (await CountsAsync(_otherId)).Should().Be(new Counts(Comments: 1, RecsGiven: 1));
        (await CountsAsync(_authorId)).Should().Be(new Counts(Stories: 1, Words: 7, Comments: 1, RecsReceived: 1));
        await NothingIsCorrectedAsync();
    }

    [Fact]
    public async Task AnAccount_GoesWithItsFollowsBothWays_TheCommentsOnItsProfile_AndItsFavorites()
    {
        await SeedFollowAsync(_otherId, _thirdId);
        await SeedFollowAsync(_otherId, _authorId);
        await SeedFollowAsync(_thirdId, _authorId);
        await AddAsync(new UserProfileComment { ProfileUserId = _thirdId, UserId = _otherId, CommentText = "hi", DatePosted = DateTime.UtcNow });
        await FavoriteAsync(_thirdId, _keptStoryId);
        await FavoriteAsync(_thirdId, await SeedStoryAsync(_authorId));
        await FavoriteAsync(_thirdId, await SeedStoryAsync(_otherId));
        await FavoriteAsync(_thirdId, await SeedStoryAsync(_thirdId));
        await FavoriteAsync(_otherId, _keptStoryId);
        await ReconcileAsync();
        (await CountsAsync(_otherId)).Should().Be(new Counts(Stories: 1, Comments: 2, RecsGiven: 1, Following: 2, Favorites: 1));
        (await CountsAsync(_authorId)).Should().Be(new Counts(Stories: 2, Words: 7, RecsReceived: 1, Followers: 2, Favorites: 3));

        await InScopeAsync<UserDeletionService>(async s => (await s.DeleteUserAsync(_thirdId)).Should().BeTrue());

        (await CountsAsync(_otherId)).Should().Be(new Counts(Stories: 1, Comments: 1, RecsGiven: 1, Following: 1));
        (await CountsAsync(_authorId)).Should().Be(new Counts(Stories: 2, Words: 7, RecsReceived: 1, Followers: 1, Favorites: 1));
        await NothingIsCorrectedAsync();
    }

    /// <summary>What an account liked, and what it said had helped it, stay, and their own counts lose it.</summary>
    [Fact]
    public async Task AnAccount_GoesFromTheCountsOfWhatItLiked_AndOfTheRecommendationThatHelpedIt()
    {
        ChapterComment unliked = On(_keptChapterId, _authorId);
        await AddAsync(unliked);
        (long commentId, int postId, int recommendationId) = await SeedLikedByAsync(_otherId, _thirdId);
        await ReconcileContentAsync();
        (await LikesAsync()).Should().Be((2, 0, 2, 2, 2));

        await InScopeAsync<UserDeletionService>(async s => (await s.DeleteUserAsync(_thirdId)).Should().BeTrue());

        (await LikesAsync()).Should().Be((1, 0, 1, 1, 1));
        (await ReconcileContentAsync()).Should().Be(new ContentCounterRecalcResult(0));

        async Task<(int Comment, int Unliked, int Post, int Recommendation, int Helped)> LikesAsync()
        {
            using IServiceScope scope = Factory.Services.CreateScope();
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Recommendation rec = await db.Recommendations.SingleAsync(r => r.RecommendationId == recommendationId);
            return ((await db.BaseComments.SingleAsync(c => c.CommentId == commentId)).LikeCount,
                (await db.BaseComments.SingleAsync(c => c.CommentId == unliked.CommentId)).LikeCount,
                (await db.BlogPosts.SingleAsync(b => b.BlogPostId == postId)).LikeCount, rec.LikeCount, rec.SuccessfulRecCount);
        }
    }

    /// <summary>What a member takes back moves its count, so the deletion under way does not move it again.</summary>
    [Theory]
    [InlineData("DELETE FROM followed_users", "UPDATE user_stats SET follower_count = 0")]
    [InlineData("UPDATE user_story_interactions SET is_favorite = false", "UPDATE user_stats SET favorites_on_stories = 0")]
    [InlineData("DELETE FROM comment_likes", "UPDATE base_comments SET like_count = 0")]
    [InlineData("DELETE FROM blog_post_likes", "UPDATE base_blog_posts SET like_count = 0")]
    [InlineData("DELETE FROM recommendation_likes", "UPDATE recommendations SET like_count = 0")]
    public async Task WhatIsTakenBackWhileItsAccountIsDeleted_GoesOffItsCountOnce(string takeBack, string count)
    {
        await SeedFollowAsync(_thirdId, _authorId);
        await FavoriteAsync(_thirdId, _keptStoryId);
        await SeedLikedByAsync(_thirdId);
        await ReconcileContentAsync();
        await ReconcileAsync();

        await WhileUncommittedAsync($"{takeBack} WHERE user_id = {_thirdId}; {count};",
            () => InScopeAsync<UserDeletionService>(s => s.DeleteUserAsync(_thirdId)));

        (await ReconcileContentAsync()).Should().Be(new ContentCounterRecalcResult(0));
        await NothingIsCorrectedAsync();
    }

    /// <summary>
    /// A row that goes with an account by the foreign key moves no count by itself: once an account's follows and
    /// favorites were seen to, its likes still stayed counted. A counter new to this list, which is of all but the open
    /// reports', is moved in <see cref="UserDeletionService"/> and asked for above, unless it goes with the account too.
    /// </summary>
    [Fact]
    public async Task EveryCounterOfWhatGoesWithAnAccount_IsKnown()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        List<string> gone = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.SqlQuery<string>($"""
            WITH RECURSIVE gone(id) AS (
                SELECT '"AspNetUsers"'::regclass::oid
                UNION
                SELECT f.conrelid FROM pg_constraint f JOIN gone ON f.confrelid = gone.id
                WHERE f.contype = 'f' AND f.confdeltype = 'c')
            SELECT c.relname::text AS "Value" FROM gone JOIN pg_class c ON c.oid = gone.id
            """).ToListAsync();

        new[] { typeof(UserStatRecalculator), typeof(ContentCounterRecalculator) }
            .SelectMany(recalculator => recalculator.GetFields(BindingFlags.NonPublic | BindingFlags.Static))
            .Where(f => f.IsLiteral && f.Name.EndsWith("Agg") && Regex.Matches((string)f.GetRawConstantValue()!, @"\b(?:FROM|JOIN) (\w+)")
                .Any(table => gone.Contains(table.Groups[1].Value)))
            .Select(f => f.Name)
            .Should().BeEquivalentTo(
            [
                "FollowerCountAgg", "AuthorsFollowedAgg", "FavoritesOnStoriesAgg", // moved
                "CommentLikesAgg", "BlogPostLikesAgg", "RecommendationLikesAgg", "RecommendationSuccessesAgg", // moved
                "RecommendationSuccessesEarnedAgg", // left to the daily recompute (owner ruling)
                // The account's own, which go with it.
                "StoriesReadAgg", "StoriesInProgressAgg", "StoriesIgnoredAgg", "GroupsJoinedAgg", "ChaptersReadAgg", "WordsReadAgg",
                "RecommendationsFoundUsefulAgg", "AcknowledgedAsBetaReaderCountAgg",
            ], "until the daily recompute each other counter would count what went with the account");
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────

    /// <summary>A comment, a blog post and a recommendation that each of them likes, the recommendation having helped them.</summary>
    private async Task<(long CommentId, int PostId, int RecommendationId)> SeedLikedByAsync(params int[] userIds)
    {
        ChapterComment comment = On(_keptChapterId, _authorId);
        await AddAsync(comment);
        int postId = await SeedProfileBlogPostAsync(_authorId);
        int recommendationId = await SeedRecommendationAsync(null, _keptStoryId);
        foreach (int userId in userIds)
            await AddAsync(
                new CommentLike { CommentId = comment.CommentId, UserId = userId },
                new BlogPostLike { BlogPostId = postId, UserId = userId },
                new RecommendationLike { RecommendationId = recommendationId, UserId = userId },
                new RecommendationSuccess { RecommendationId = recommendationId, UserId = userId, DateRecorded = DateTime.UtcNow });
        return (comment.CommentId, postId, recommendationId);
    }

    private async Task<ContentCounterRecalcResult> ReconcileContentAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ContentCounterRecalculator>().RecalculateAllAsync();
    }

    private sealed record Counts(int Stories = 0, long Words = 0, int Posts = 0, int Comments = 0, int RecsGiven = 0,
        int RecsReceived = 0, int Followers = 0, int Following = 0, int Groups = 0, int Favorites = 0, int Read = 0,
        int InProgress = 0, int Ignored = 0);

    private async Task<Counts> CountsAsync(int userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        UserStat stat = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .UserStats.SingleAsync(us => us.UserId == userId);
        return new(stat.StoriesWritten, stat.WordsWritten, stat.BlogPostsWritten, stat.CommentsWritten, stat.RecommendationsWritten,
            stat.RecommendationsReceived, stat.FollowerCount, stat.AuthorsFollowed, stat.GroupsJoined, stat.FavoritesOnStories,
            stat.StoriesRead, stat.StoriesInProgress, stat.StoriesIgnored);
    }

    private async Task<UserStatRecalcResult> ReconcileAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserStatRecalculator>().RecalculateAllAsync();
    }

    private async Task NothingIsCorrectedAsync() => (await ReconcileAsync()).Should().Be(new UserStatRecalcResult(0, 0));

    private static ChapterComment On(int chapterId, int? writerId) =>
        new() { ChapterId = chapterId, UserId = writerId, CommentText = "hi", DatePosted = DateTime.UtcNow };

    private static BlogPostComment Of(int postId, int writerId) =>
        new() { BlogPostId = postId, UserId = writerId, CommentText = "hi", DatePosted = DateTime.UtcNow };

    private async Task AddAsync(params object[] rows)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.AddRange(rows);
        await db.SaveChangesAsync();
    }

    private async Task HardDeleteAsync(ReportedEntityType type, long id)
    {
        long reportId = await SeedReportAsync(type, id, reporterId: null);
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await InScopeAsync<IModerationWriteService>(s => s.ResolveWithRemovalAsync(reportId, "Illegal content.", hardDelete: true));
    }

    private Task AsAsync<TService>(int userId, Func<TService, Task> write) where TService : notnull
    {
        SetActiveUser(userId);
        return InScopeAsync(write);
    }

    private async Task InScopeAsync<TService>(Func<TService, Task> write) where TService : notnull
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        await write(scope.ServiceProvider.GetRequiredService<TService>());
    }
}
