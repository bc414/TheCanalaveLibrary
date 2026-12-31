using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A write of one statement does all that follows it when the statement landed but its reply was lost. Outside a
/// <c>WriteTransaction</c> an <c>ExecuteUpdate</c> or <c>ExecuteDelete</c> ran again, found its change made, and
/// was refused as already handled or left out the counter; a raw insert was not run again and failed the call
/// before its counter and notification. The scan in <c>LoneStatementTests</c> (Unit) finds a write that goes back
/// to that. The other side, a change that lost a race and is still refused, is in <c>CounterSymmetryTests</c>,
/// <c>StoryLifecycleTests</c> and <c>ModerationServiceTests</c>. Every user has a <c>UserStat</c> row holding the
/// ground truth of what is seeded, so a counter test ends on testing.md's convergence pass. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class StatementReplayTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _authorId;
    private int _readerId;
    private int _modId;
    private int _storyId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _authorId = await SeedUserAsync("Author");
        _readerId = await SeedUserAsync("Reader");
        _modId = await SeedUserAsync("Mod");
        _storyId = await SeedStoryAsync(_authorId);
        await SeedUserStatAsync(_authorId, us => us.StoriesWritten = 1);
        SetActiveUser(_readerId);
    }

    [Fact]
    public async Task FollowThenUnfollow_MovesBothCounters_AndNotifiesOnce()
    {
        await LosingTheReplyAsync<ServerFollowingWriteService>(svc => svc.FollowAsync(_authorId));
        (await StatAsync(_authorId, us => us.FollowerCount)).Should().Be(1);
        (await StatAsync(_readerId, us => us.AuthorsFollowed)).Should().Be(1);
        (await NotificationsAsync(_authorId, NotificationTypeEnum.NewFollowerOnYou)).Should().Be(1);
        await AssertNothingToCorrectAsync();

        await LosingTheReplyAsync<ServerFollowingWriteService>(svc => svc.UnfollowAsync(_authorId));
        (await StatAsync(_authorId, us => us.FollowerCount)).Should().Be(0);
        (await StatAsync(_readerId, us => us.AuthorsFollowed)).Should().Be(0);
        await AssertNothingToCorrectAsync();
    }

    [Fact]
    public async Task Vouch_Notifies()
    {
        await LosingTheReplyAsync<ServerFollowingWriteService>(svc => svc.VouchAsync(_authorId, null));
        (await NotificationsAsync(_authorId, NotificationTypeEnum.NewVouchOnYou)).Should().Be(1);
    }

    [Fact]
    public async Task JoinThenLeave_MovesTheCounter()
    {
        Group group = new() { CreatorId = _authorId, GroupName = "Joined once", DateCreated = DateTime.UtcNow };
        await AddAsync(group);

        await LosingTheReplyAsync<ServerGroupWriteService>(svc => svc.JoinAsync(group.GroupId));
        (await StatAsync(_readerId, us => us.GroupsJoined)).Should().Be(1);
        await AssertNothingToCorrectAsync();

        await LosingTheReplyAsync<ServerGroupWriteService>(svc => svc.LeaveAsync(group.GroupId));
        (await StatAsync(_readerId, us => us.GroupsJoined)).Should().Be(0);
        await AssertNothingToCorrectAsync();
    }

    [Fact]
    public async Task ALikeThenAnUnlikeOfAComment_MovesTheCount()
    {
        ChapterComment comment = new()
        {
            ChapterId = await SeedChapterAsync(_storyId), UserId = _authorId, CommentText = "<p>Hi.</p>", DatePosted = DateTime.UtcNow,
        };
        await AddAsync(comment);
        await SetStatsAsync(_authorId, "comments_written = 1");
        await LikeThenUnlikeAsync<ServerCommentWriteService>((svc, isLiked) => svc.SetLikeAsync(comment.CommentId, isLiked));
    }

    [Fact]
    public async Task ALikeThenAnUnlikeOfABlogPost_MovesTheCount()
    {
        int postId = await SeedProfileBlogPostAsync(_authorId);
        await SetStatsAsync(_authorId, "blog_posts_written = 1");
        await LikeThenUnlikeAsync<ServerBlogPostWriteService>((svc, isLiked) => svc.SetLikeAsync(postId, isLiked));
    }

    [Fact]
    public async Task ALikeThenAnUnlikeOfARecommendation_MovesTheCount()
    {
        int recommendationId = await SeedRecommendationAsync(_authorId, _storyId);
        await SetStatsAsync(_authorId, "recommendations_written = 1, recommendations_received = 1");
        await LikeThenUnlikeAsync<ServerRecommendationWriteService>((svc, isLiked) => svc.SetLikeAsync(recommendationId, isLiked));
    }

    [Fact]
    public async Task ARecommendationThatHelped_IsCounted_AndEarnsItsBadge()
    {
        int recommendationId = await SeedRecommendationAsync(_authorId, _storyId);
        await SeedAttributionAsync(_readerId, _storyId, recommendationId);
        await SetStatsAsync(_authorId, "recommendations_written = 1, recommendations_received = 1");
        // No write moves this one: the pass is its only source.
        await SetStatsAsync(_readerId, "recommendations_found_useful = 1");

        await LosingTheReplyAsync<ServerRecommendationWriteService>(svc => svc.RecordSuccessAsync(recommendationId));

        (await ReadAsync(db => db.Recommendations.Select(r => r.SuccessfulRecCount).SingleAsync())).Should().Be(1);
        (await StatAsync(_authorId, us => us.RecommendationSuccessesEarned)).Should().Be(1);
        (await ReadAsync(db => db.UserBadges.CountAsync(b => b.UserId == _authorId && b.BadgeKey == SiteBadges.Recommender)))
            .Should().Be(1);
        await AssertNothingToCorrectAsync();
    }

    [Fact]
    public async Task ARevokedCredit_IsUncounted()
    {
        await AddAsync(new StoryAcknowledgment
        {
            StoryId = _storyId, AcknowledgedUserId = _readerId, AcknowledgmentRoleId = 1,
            StatusId = StoryAcknowledgmentStatus.Accepted, DateAcknowledged = DateTime.UtcNow,
        });
        await SetStatsAsync(_readerId, "acknowledged_as_beta_reader_count = 1");

        SetActiveUser(_authorId);
        await LosingTheReplyAsync<ServerStoryAcknowledgmentWriteService>(svc => svc.RevokeAsync(_storyId, _readerId, 1));
        (await StatAsync(_readerId, us => us.AcknowledgedAsBetaReaderCount)).Should().Be(0);
        await AssertNothingToCorrectAsync();
    }

    [Fact]
    public async Task ALineageLinkApprovedThenDeleted_IsCountedThenUncounted_AndNotifiesOnce()
    {
        int sourceStoryId = await SeedStoryAsync(_readerId);
        await SetStatsAsync(_readerId, "stories_written = 1");
        await AddAsync(new StoryLineage
        {
            SourceStoryId = sourceStoryId, TargetStoryId = _storyId, RelationshipTypeId = 1,
            StatusId = StoryLineageStatus.Pending, DateCreated = DateTime.UtcNow,
        });

        SetActiveUser(_authorId);
        await LosingTheReplyAsync<ServerStoryLineageWriteService>(svc => svc.ApproveLineageAsync(sourceStoryId, _storyId, 1));
        (await StatAsync(_authorId, us => us.AcknowledgedAsInspirationCount)).Should().Be(1);
        (await NotificationsAsync(_readerId, NotificationTypeEnum.StoryLineageApproved)).Should().Be(1);
        await AssertNothingToCorrectAsync();

        SetActiveUser(_readerId);
        await LosingTheReplyAsync<ServerStoryLineageWriteService>(svc => svc.DeleteLineageAsync(sourceStoryId, _storyId, 1));
        (await StatAsync(_authorId, us => us.AcknowledgedAsInspirationCount)).Should().Be(0);
        await AssertNothingToCorrectAsync();
    }

    [Fact]
    public async Task AChapterMarkedRead_StartsAndCompletesItsStory()
    {
        int storyId = await SeedStoryAsync(_authorId, status: StoryStatusEnum.Completed);
        int chapterId = await SeedChapterAsync(storyId);
        await SetStatsAsync(_authorId, "stories_written = 2");
        // No write moves this one: the pass is its only source.
        await SetStatsAsync(_readerId, "chapters_read = 1");

        await LosingTheReplyAsync<ServerChapterReadMarkWriteService>(svc => svc.SetChapterReadAsync(chapterId, true));

        (await ReadAsync(db => db.UserStoryInteractions.CountAsync(
            i => i.UserId == _readerId && i.StoryId == storyId && i.HasStarted && i.IsCompleted))).Should().Be(1);
        (await StatAsync(_readerId, us => us.StoriesRead)).Should().Be(1);
        await AssertNothingToCorrectAsync();
    }

    /// <summary>The first mark on a story makes its rows in raw statements ahead of the save. The save would lose
    /// its own reply first, so here the connection drops before each statement runs.</summary>
    [Theory]
    [InlineData("INSERT INTO user_story_interactions")]
    [InlineData("INSERT INTO user_story_interaction_dates")]
    public async Task AFirstMarkOnAStory_IsSavedWhenTheConnectionDropsWhileItsRowsAreMade(string statement)
    {
        int storyId = await SeedStoryAsync(_authorId, status: StoryStatusEnum.Completed);
        int chapterId = await SeedChapterAsync(storyId);
        await SetStatsAsync(_authorId, "stories_written = 2");
        InterleavingCommandInterceptor dropped = new(ConnectionString, statement,
            failWith: new NpgsqlException("The connection dropped.", new IOException("connection reset")));
        await RunAsync<ServerUserStoryInteractionWriteService>(dropped, svc => svc.MarkCompletedAsync(storyId, chapterId));

        dropped.Fired.Should().BeTrue();
        (await StatAsync(_readerId, us => us.StoriesRead)).Should().Be(1);
        await AssertNothingToCorrectAsync();
    }

    [Fact]
    public async Task AWriteWithNothingAfterIt_AnswersSuccess()
    {
        SetActiveUser(_authorId);
        CustomList list = new() { UserId = _authorId, ListName = "Shelf", DateCreated = DateTime.UtcNow };
        await AddAsync(list);
        await LosingTheReplyAsync<ServerCustomListWriteService>(svc => svc.AddStoryAsync(list.CustomListId, _storyId));
        (await ReadAsync(db => db.CustomListEntries.CountAsync())).Should().Be(1);

        Series series = new() { AuthorId = _authorId, Name = "Saga", DateCreated = DateTime.UtcNow };
        await AddAsync(series);
        await LosingTheReplyAsync<ServerSeriesWriteService>(svc => svc.AddStoryAsync(series.SeriesId, _storyId));
        (await ReadAsync(db => db.SeriesEntries.CountAsync())).Should().Be(1);

        await LosingTheReplyAsync<ServerDiscoveryFilterSettingsService>(
            svc => svc.SetOverrideAsync(SiteSearchModes.SearchPage, UserStoryInteractionFilters.Completed, true));
        (await ReadAsync(db => db.UserStoryInteractionFilterSettings.CountAsync(s => s.IsEnabled))).Should().Be(1);

        await LosingTheReplyAsync<ServerNotificationWriteService>(
            svc => svc.SetSettingAsync(NotificationTypeEnum.NewFollowerOnYou, emailEnabled: false, collapsed: null));
        (await ReadAsync(db => db.UserNotificationSettings.CountAsync(s => s.EmailEnabled == false))).Should().Be(1);
    }

    [Fact]
    public async Task ARejectedStory_AnswersSuccess_AndNotifiesItsAuthor()
    {
        int pendingId = await SeedStoryAsync(_authorId, status: StoryStatusEnum.PendingApproval);
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await LosingTheReplyAsync<ServerModerationWriteService>(svc => svc.RejectStoryAsync(pendingId, "Not a story."));
        (await NotificationsAsync(_authorId, NotificationTypeEnum.StoryRejected)).Should().Be(1);
    }

    [Theory]
    [InlineData(StoryStatusEnum.Draft, StoryStatusEnum.PendingApproval, 0, StoryStatusEnum.PendingApproval)]
    [InlineData(StoryStatusEnum.Draft, StoryStatusEnum.PendingApproval, 1, StoryStatusEnum.InProgress)]
    [InlineData(StoryStatusEnum.InProgress, StoryStatusEnum.Draft, 0, StoryStatusEnum.Draft)]
    public async Task ASubmittedPublishedOrUnpublishedStory_AnswersItsNewStatus(
        StoryStatusEnum from, StoryStatusEnum target, int approvedBefore, StoryStatusEnum expected)
    {
        int storyId = await SeedStoryAsync(_authorId, status: from);
        await SeedChapterAsync(storyId);
        await ExecuteAsync($"UPDATE \"AspNetUsers\" SET approved_story_submissions = {approvedBefore} WHERE id = {_authorId};");

        SetActiveUser(_authorId);
        StoryStatusEnum? answered = null;
        await LosingTheReplyAsync<ServerStoryWriteService>(async svc => answered = await svc.TransitionStatusAsync(storyId, target, from, null));
        answered.Should().Be(expected);
    }

    [Fact]
    public async Task AReviewedAccount_AnswersSuccess_AndNotifiesItsOwner()
    {
        UserExternalIdentity identity = new()
        {
            UserId = _authorId, ExternalPlatformId = 1, ProfileUrl = "https://example.test/users/a", Handle = "a",
            DateRequested = DateTime.UtcNow,
        };
        await AddAsync(identity);
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await LosingTheReplyAsync<ServerExternalVerificationWriteService>(
            svc => svc.ApproveAccountVerificationAsync(identity.UserExternalIdentityId, new(identity.ProfileUrl, identity.Handle)));
        (await NotificationsAsync(_authorId, NotificationTypeEnum.ExternalAccountVerified)).Should().Be(1);
    }

    [Fact]
    public async Task AReviewedStoryLink_AnswersSuccess_AndNotifiesItsAuthor()
    {
        StoryExternalLink link = new()
        {
            StoryId = _storyId, ExternalPlatformId = 1, Url = "https://archiveofourown.org/works/999",
            DateVerificationRequested = DateTime.UtcNow,
        };
        await AddAsync(link);
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await LosingTheReplyAsync<ServerExternalVerificationWriteService>(
            svc => svc.RejectLinkVerificationAsync(link.StoryExternalLinkId, "The code isn't there."));
        (await NotificationsAsync(_authorId, NotificationTypeEnum.ExternalLinkRejected)).Should().Be(1);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────

    /// <summary>Runs <paramref name="act"/> on a service whose write context loses the reply of its first commit.</summary>
    private async Task LosingTheReplyAsync<TService>(Func<TService, Task> act) where TService : notnull
    {
        StoryDeletionTests.LostCommitAcknowledgement lostAck = new();
        await RunAsync(lostAck, act);
        lostAck.Commits.Should().Be(1, "the commit landed, its acknowledgement was lost, and nothing was replayed");
    }

    private async Task RunAsync<TService>(IInterceptor interceptor, Func<TService, Task> act) where TService : notnull
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        (TService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<TService>(scope, ConnectionString, interceptor);
        await using (writeDb) await act(svc);
    }

    /// <summary>testing.md "Counter convergence": every counter equals its recompute.</summary>
    private async Task AssertNothingToCorrectAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<ContentCounterRecalculator>().RecalculateAllAsync())
            .CountersCorrected.Should().Be(0);
        (await scope.ServiceProvider.GetRequiredService<UserStatRecalculator>().RecalculateAllAsync())
            .Should().Be(new UserStatRecalcResult(RowsInserted: 0, CountersCorrected: 0));
    }

    /// <summary>Counts what a test inserted past the services, as they would have.</summary>
    private Task SetStatsAsync(int userId, string assignments) =>
        ExecuteAsync($"UPDATE user_stats SET {assignments} WHERE user_id = {userId};");

    private async Task LikeThenUnlikeAsync<TService>(Func<TService, bool, Task<LikeResultDto>> setLike) where TService : notnull
    {
        LikeResultDto? answered = null;
        await LosingTheReplyAsync<TService>(async svc => answered = await setLike(svc, true));
        answered.Should().Be(new LikeResultDto(1, true));
        await AssertNothingToCorrectAsync();
        await LosingTheReplyAsync<TService>(async svc => answered = await setLike(svc, false));
        answered.Should().Be(new LikeResultDto(0, false));
        await AssertNothingToCorrectAsync();
    }

    private Task<int> StatAsync(int userId, Expression<Func<UserStat, int>> counter) =>
        ReadAsync(db => db.UserStats.Where(us => us.UserId == userId).Select(counter).SingleAsync());

    private Task<int> NotificationsAsync(int recipientId, NotificationTypeEnum type) =>
        ReadAsync(db => db.Notifications.CountAsync(n => n.RecipientUserId == recipientId && n.NotificationTypeId == type));

    private async Task<T> ReadAsync<T>(Func<ApplicationDbContext, Task<T>> read)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    private async Task AddAsync(object entity)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Add(entity);
        await db.SaveChangesAsync();
    }
}
