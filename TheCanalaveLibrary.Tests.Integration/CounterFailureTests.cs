using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A write that was stored answers as accepted when a statement after it fails. A counter's failure reached the
/// caller as the write's own, so the author of a deleted chapter was told that something went wrong, and whoever
/// tried a comment again posted it twice. That each counter's statement is held is <c>PostCommitCounterTests</c>'
/// (Unit) to find; here each service has one fail, and the chapters' has each of its two word counts.
/// Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class CounterFailureTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _authorId;
    private int _readerId;
    private int _otherId;
    private int _storyId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _authorId = await SeedUserAsync("Author");
        _readerId = await SeedUserAsync("Reader");
        _otherId = await SeedUserAsync("Other");
        _storyId = await SeedStoryAsync(_authorId);
        SetActiveUser(_readerId);
    }

    /// <summary>Keyed "table.column · write".</summary>
    private static readonly Dictionary<string, Func<CounterFailureTests, string, Task>> Writes = new()
    {
        ["user_stats.comments_written · PostChapterComment"] = async (t, counter) =>
        {
            int chapterId = await t.SeedChapterAsync(t._storyId);
            await t.IsAcceptedAsync<ServerCommentWriteService>(counter, t._readerId, before: 0, after: 1,
                s => s.PostChapterCommentAsync(new() { ChapterId = chapterId, CommentText = "<p>Hi.</p>" }));
        },
        ["base_blog_posts.like_count · SetLike"] = async (t, counter) =>
        {
            int postId = await t.SeedProfileBlogPostAsync(t._authorId);
            await t.IsAcceptedAsync<ServerBlogPostWriteService>(counter, postId, before: 0, after: 1,
                async s => (await s.SetLikeAsync(postId, true)).Should().Be(new LikeResultDto(0, true)));
        },
        ["user_stats.recommendation_successes_earned · RecordSuccess"] = async (t, counter) =>
        {
            int recommendationId = await t.SeedRecommendationAsync(t._otherId, t._storyId);
            await t.SeedAttributionAsync(t._readerId, t._storyId, recommendationId);
            await t.IsAcceptedAsync<ServerRecommendationWriteService>(counter, t._otherId, before: 0, after: 1,
                s => s.RecordSuccessAsync(recommendationId));
        },
        ["user_stats.groups_joined · CreateGroup"] = (t, counter) =>
            t.IsAcceptedAsync<ServerGroupWriteService>(counter, t._readerId, before: 0, after: 1, s => s.CreateGroupAsync(new() { GroupName = "Made" })),
        ["user_stats.stories_written · CreateStory"] = async (t, counter) =>
        {
            Tag setting = await t.AddAsync(new Tag { TagName = "Sinnoh", TagTypeId = TagTypeEnum.Setting });
            Tag genre = await t.AddAsync(new Tag { TagName = "Adventure", TagTypeId = TagTypeEnum.Genre });
            await t.IsAcceptedAsync<ServerStoryWriteService>(counter, t._readerId, before: 0, after: 1, s => s.CreateStoryAsync(new()
            {
                Title = "Made", ShortDescription = "test", LongDescription = "test", Rating = Rating.E,
                PostApprovalStatus = StoryStatusEnum.InProgress,
                StoryTags =
                [
                    new StoryTagDTO { TagId = setting.TagId, TagTypeEnum = TagTypeEnum.Setting, Priority = TagPriority.Primary },
                    new StoryTagDTO { TagId = genre.TagId, TagTypeEnum = TagTypeEnum.Genre, Priority = TagPriority.Primary },
                ],
            }));
        },
        ["user_stats.words_written · SetPublished"] = async (t, counter) =>
        {
            int chapterId = await t.WriteChapterAsync(publish: false);
            await t.IsAcceptedAsync<ServerChapterWriteService>(counter, t._authorId, before: 0, after: 2, s => s.SetPublishedAsync(chapterId, true));
        },
        ["stories.word_count · DeleteChapter"] = async (t, counter) =>
        {
            int chapterId = await t.WriteChapterAsync(publish: true);
            await t.IsAcceptedAsync<ServerChapterWriteService>(counter, t._storyId, before: 2, after: 0, s => s.DeleteChapterAsync(chapterId));
        },
        ["user_stats.acknowledged_as_beta_reader_count · Accept"] = async (t, counter) =>
        {
            await t.AddAsync(new StoryAcknowledgment
            {
                StoryId = t._storyId, AcknowledgedUserId = t._readerId, AcknowledgmentRoleId = 1, StatusId = StoryAcknowledgmentStatus.Pending, DateAcknowledged = DateTime.UtcNow,
            });
            await t.IsAcceptedAsync<ServerStoryAcknowledgmentWriteService>(counter, t._readerId, before: 0, after: 1, s => s.AcceptAsync(t._storyId, 1));
        },
        ["user_stats.acknowledged_as_inspiration_count · ApproveLineage"] = async (t, counter) =>
        {
            int sourceId = await t.SeedStoryAsync(t._readerId);
            await t.AddAsync(new StoryLineage
            {
                SourceStoryId = sourceId, TargetStoryId = t._storyId, RelationshipTypeId = 1, StatusId = StoryLineageStatus.Pending, DateCreated = DateTime.UtcNow,
            });
            t.SetActiveUser(t._authorId);
            await t.IsAcceptedAsync<ServerStoryLineageWriteService>(counter, t._authorId, before: 0, after: 1,
                s => s.ApproveLineageAsync(sourceId, t._storyId, 1));
        },
        ["user_stats.favorites_on_stories · SetUserStoryInteractionState"] = (t, counter) =>
            t.IsAcceptedAsync<ServerUserStoryInteractionWriteService>(counter, t._authorId, before: 0, after: 1,
                s => s.SetUserStoryInteractionStateAsync(t._storyId, new(IsFavorite: true))),
        ["user_stats.stories_in_progress · SetChapterRead"] = async (t, counter) =>
        {
            int chapterId = await t.SeedChapterAsync(t._storyId);
            await t.IsAcceptedAsync<ServerChapterReadMarkWriteService>(counter, t._readerId, before: 0, after: 1, s => s.SetChapterReadAsync(chapterId, true));
        },
        ["stories.active_report_count · SubmitReport"] = async (t, counter) =>
        {
            await t.IsAcceptedAsync<ServerModerationWriteService>(counter, t._storyId, before: 0, after: 1,
                s => s.SubmitReportAsync(new(ReportedEntityType.Story, t._storyId, 1, null)));
            (await t.NotificationsAsync(t._readerId, NotificationTypeEnum.ReportReceived)).Should().Be(1);
        },
    };

    public static TheoryData<string> WriteNames => new(Writes.Keys);

    [Theory]
    [MemberData(nameof(WriteNames))]
    public Task AStoredWriteWhoseCounterFails_IsAccepted_AndCountedByTheNextPass(string name) => Writes[name](this, name.Split(" · ")[0]);

    /// <summary>There it is asked for its badge.</summary>
    [Fact]
    public void EachCounterOfABadge_FailsInAWriteAbove() =>
        SiteBadges.CounterColumnByBadge.Values.Should().OnlyContain(column => Writes.Keys.Any(name => name.StartsWith($"user_stats.{column} · ")));

    [Fact]
    public async Task AFollowWhoseFirstCounterFails_MovesTheSecond_AndNotifies()
    {
        await FailingAsync<ServerFollowingWriteService>("SET follower_count = ", s => s.FollowAsync(_authorId));
        (await ValueAsync("user_stats.follower_count", _authorId)).Should().Be(0);
        (await ValueAsync("user_stats.authors_followed", _readerId)).Should().Be(1);
        (await NotificationsAsync(_authorId, NotificationTypeEnum.NewFollowerOnYou)).Should().Be(1);
    }

    [Fact]
    public async Task AChapterPublishedWhileItsWordCountFails_StillNotifiesTheStorysFollowers()
    {
        int chapterId = await WriteChapterAsync(publish: false);
        await AddAsync(new UserStoryInteraction { UserId = _readerId, StoryId = _storyId, IsFollowed = true });

        await FailingAsync<ServerChapterWriteService>("SET word_count = ", s => s.SetPublishedAsync(chapterId, true));
        (await NotificationsAsync(_readerId, NotificationTypeEnum.NewChapterOnFollowedStory)).Should().Be(1);
        (await ValueAsync("stories.word_count", _storyId)).Should().Be(0, "the save of the notification does not store what the counter could not");
    }

    /// <summary>The cleanup of a row left with no mark is no counter, and follows the save as one does.</summary>
    [Fact]
    public async Task AMarkClearedWhileItsRowsCleanupFails_IsCleared_AndUncounted()
    {
        await FavoriteAsync(_readerId, _storyId);
        await ExecuteAsync($"UPDATE user_stats SET favorites_on_stories = 1 WHERE user_id = {_authorId};");

        await FailingAsync<ServerUserStoryInteractionWriteService>("DELETE FROM user_story_interactions",
            s => s.SetUserStoryInteractionStateAsync(_storyId, new(IsFavorite: false)));
        (await CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM user_story_interactions WHERE NOT is_favorite")).Should().Be(1);
        (await ValueAsync("user_stats.favorites_on_stories", _authorId)).Should().Be(0);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────

    /// <summary>Runs <paramref name="write"/> while no statement can move <paramref name="counter"/>, which stays at
    /// <paramref name="before"/>. The recompute counts what is stored, so <paramref name="after"/> says that the write was.</summary>
    private async Task IsAcceptedAsync<TService>(string counter, long subjectId, int before, int after, Func<TService, Task> write) where TService : notnull
    {
        string[] column = counter.Split('.');
        await ExecuteAsync($"UPDATE {column[0]} SET {column[1]} = {before} WHERE {Keys[column[0]]} = {subjectId};");

        (await FailingAsync($"SET {column[1]} = ", write)).Should().ContainEquivalentOf(column[1].Replace("_", ""), "the warning names what was not moved");
        (await ValueAsync(counter, subjectId)).Should().Be(before);
        // Before the recompute, which awards no badge: one that waited for its counter came only with a second credit.
        foreach ((string badge, string _) in SiteBadges.CounterColumnByBadge.Where(b => counter == $"user_stats.{b.Value}"))
            (await CountAsync($"SELECT COALESCE(MAX(earned_count), 0) AS \"Value\" FROM user_badges WHERE user_id = {subjectId} AND badge_key = {badge}"))
                .Should().Be(1, "what was just stored earned the badge, and one that counts 0 is not shown");

        using IServiceScope scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ContentCounterRecalculator>().RecalculateAllAsync();
        await scope.ServiceProvider.GetRequiredService<UserStatRecalculator>().RecalculateAllAsync();
        (await ValueAsync(counter, subjectId)).Should().Be(after);
    }

    /// <summary>Runs <paramref name="write"/> with the statement that holds <paramref name="marker"/> failing, and
    /// returns the one warning that logs it.</summary>
    private async Task<string> FailingAsync<TService>(string marker, Func<TService, Task> write) where TService : notnull
    {
        InterleavingCommandInterceptor fails = new(ConnectionString, marker, failWith: new DbUpdateException("The statement failed."));
        FakeLogger<TService> logger = new();
        using IServiceScope scope = Factory.Services.CreateScope();
        (TService service, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<TService>(scope, ConnectionString, fails, logger);
        await using (writeDb) await write(service);

        fails.Fired.Should().BeTrue();
        FakeLogRecord logged = logger.Collector.GetSnapshot().Should().ContainSingle(r => r.Level > LogLevel.Information).Subject;
        logged.Level.Should().Be(LogLevel.Warning);
        logged.Exception.Should().BeSameAs(fails.FailWith);
        return logged.Message;
    }

    private static readonly Dictionary<string, string> Keys = new()
    {
        ["user_stats"] = "user_id", ["base_blog_posts"] = "blog_post_id", ["stories"] = "story_id",
    };

    private Task<int> ValueAsync(string counter, long subjectId)
    {
        string[] column = counter.Split('.');
        return CountAsync(FormattableStringFactory.Create(
            $"SELECT {column[1]}::int AS \"Value\" FROM {column[0]} WHERE {Keys[column[0]]} = {subjectId}"));
    }

    private Task<int> NotificationsAsync(int recipientId, NotificationTypeEnum type) =>
        CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM notifications WHERE recipient_user_id = {recipientId} AND notification_type_id = {(short)type}");

    /// <summary>A two-word chapter of the author's story, who is the active user from here on.</summary>
    private async Task<int> WriteChapterAsync(bool publish)
    {
        SetActiveUser(_authorId);
        using IServiceScope scope = Factory.Services.CreateScope();
        IChapterWriteService chapters = scope.ServiceProvider.GetRequiredService<IChapterWriteService>();
        int chapterId = await chapters.CreateChapterAsync(new() { StoryId = _storyId, ChapterText = "<p>two words</p>" });
        if (publish) await chapters.SetPublishedAsync(chapterId, true);
        return chapterId;
    }

    private async Task<T> AddAsync<T>(T entity) where T : class
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Add(entity);
        await db.SaveChangesAsync();
        return entity;
    }
}
