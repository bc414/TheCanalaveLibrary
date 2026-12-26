using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// The check-then-act sites an owner ruling hardens (WU-CounterSymmetry): <c>JoinAsync</c>, the vouch
/// insert, every <c>ServerUserStoryInteractionWriteService</c> create site and its date partition — each
/// now an <c>INSERT … ON CONFLICT DO NOTHING</c> — plus the lineage approve guard (a conditional
/// <c>WHERE status = Pending</c>), and every other write whose loser to the same user's concurrent
/// write answered a 500: it now lands 0 rows, starts over (an interaction write) or waits its turn (a
/// chapter number).
/// <para>
/// Each race is made deterministic with <see cref="InterleavingCommandInterceptor"/> (testing.md
/// §"Testing a check-then-act guard: interleave, don't race"): the competing row lands on a separate
/// connection immediately before the service's own <c>INSERT INTO &lt;table&gt;</c>, i.e. after its
/// pre-read said "no row". <c>interceptReaders: true</c> makes the marker also match the pre-fix shape
/// (an EF <c>SaveChangesAsync</c> insert), so against that code each test fails with the 23505 the fix
/// removes. Every interleaved test asserts <c>interceptor.Fired</c>. Two tests are sequential, with no
/// interceptor: the partition-creation regression guard (<c>SetState_OnAHasStartedOnlyRow_*</c>) and the
/// sequential double approve (<c>ApproveLineage_Twice_*</c>, which also runs testing.md's convergence pass).
/// The interleaved tests skip that pass: their competing rows bypass the counter by design.
/// </para>
/// <para>
/// <b>Per-test seeding:</b> users, stories and the recommendation via the base helpers; <c>UserStat</c>
/// rows for every user whose counter is asserted (SeedUserAsync never creates one); the group via the
/// real service; the pre-existing USI row inline.
/// </para>
/// Tier: Integration (Testcontainers Postgres).
/// </summary>
[Collection("Postgres")]
public class CounterSymmetryTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _authorId;
    private int _readerId;
    private int _storyId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _authorId = await SeedUserAsync("Author");
        _readerId = await SeedUserAsync("Reader");
        _storyId = await SeedStoryAsync(_authorId);
        await SeedUserStatAsync(_authorId);
        await SeedUserStatAsync(_readerId);
    }

    // ── group_members (owner rulings) ────────────────────────────────────────────

    [Fact]
    public async Task Join_ACompetingJoinLandingBeforeTheInsert_IsANoOp_AndTheLoserCountsNothing()
    {
        SetActiveUser(_authorId);
        int groupId;
        using (IServiceScope create = Factory.Services.CreateScope())
            groupId = await create.ServiceProvider.GetRequiredService<IGroupWriteService>()
                .CreateGroupAsync(new CreateGroupDto { GroupName = "Contended" });

        SetActiveUser(_readerId);
        InterleavingCommandInterceptor interceptor = new(ConnectionString, "INSERT INTO group_members",
            interleavedSql: $"""
                INSERT INTO group_members (user_id, group_id, role, notify_for_new_story, notify_for_new_blog_post, date_joined)
                VALUES ({_readerId}, {groupId}, 0, true, false, now());
                """,
            interceptReaders: true);
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerGroupWriteService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerGroupWriteService>(scope, ConnectionString, interceptor);
        await using (writeDb)
        {
            await FluentActions.Awaiting(() => svc.JoinAsync(groupId)).Should().NotThrowAsync(
                "a join that lost the race is a no-op, never a 500 on pk_group_members");
        }
        interceptor.Fired.Should().BeTrue();

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(verify);
        (await db.GroupMembers.CountAsync(m => m.GroupId == groupId && m.UserId == _readerId)).Should().Be(1);
        (await db.UserStats.Where(us => us.UserId == _readerId).Select(us => us.GroupsJoined).SingleAsync())
            .Should().Be(0, "the +1 runs only for the insert that landed a row — the winner owns the one count");
    }

    // ── vouches (the owner ruling's idempotency half) ────────────────────────────

    [Fact]
    public async Task Vouch_ACompetingVouchLandingBeforeTheInsert_IsANoOp_AndSendsNoSecondNotification()
    {
        SetActiveUser(_readerId);
        InterleavingCommandInterceptor interceptor = new(ConnectionString, "INSERT INTO vouches",
            interleavedSql: $"""
                INSERT INTO vouches (vouching_user_id, vouched_user_id, vouch_text, date_vouched)
                VALUES ({_readerId}, {_authorId}, NULL, now());
                """,
            interceptReaders: true);
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerFollowingWriteService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerFollowingWriteService>(scope, ConnectionString, interceptor);
        await using (writeDb)
        {
            (await FluentActions.Awaiting(() => svc.VouchAsync(_authorId, "<p>Vouched.</p>")).Should().NotThrowAsync(
                "a double vouch is idempotent, never a 500 on pk_vouches")).Which.Should().BeFalse("the vouch that landed has no note");
        }
        interceptor.Fired.Should().BeTrue();

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(verify);
        (await db.Vouches.CountAsync(v => v.VouchingUserId == _readerId && v.VouchedUserId == _authorId)).Should().Be(1);
        (await db.Notifications.CountAsync(n => n.RecipientUserId == _authorId
                                               && n.NotificationTypeId == NotificationTypeEnum.NewVouchOnYou))
            .Should().Be(0, "only the vouch that landed notifies — the competing raw insert sent none, so the loser must not either");
    }

    // ── user_story_interactions + its date partition (owner ruling) ─────────────

    [Fact]
    public async Task SetState_ACompetingFirstFavorite_IsAdopted_NotA500_AndTheFlipIsNotCountedTwice()
    {
        SetActiveUser(_readerId);
        InterleavingCommandInterceptor interceptor = new(ConnectionString, "INSERT INTO user_story_interactions",
            interleavedSql: $"""
                INSERT INTO user_story_interactions (user_id, story_id, has_started, is_completed, is_favorite,
                    is_hidden_favorite, is_followed, is_read_it_later, is_ignored)
                VALUES ({_readerId}, {_storyId}, false, false, true, false, false, false, false);
                INSERT INTO user_story_interaction_dates (user_id, story_id, favorite_date) VALUES ({_readerId}, {_storyId}, now());
                """,
            interceptReaders: true);
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerUserStoryInteractionWriteService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerUserStoryInteractionWriteService>(scope, ConnectionString, interceptor);
        await using (writeDb)
        {
            await FluentActions.Awaiting(() => svc.SetUserStoryInteractionStateAsync(_storyId, Favorite))
                .Should().NotThrowAsync("the loser re-reads the winner's row instead of 500ing on the PK");
        }
        interceptor.Fired.Should().BeTrue();

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(verify);
        (await db.UserStoryInteractions.CountAsync(i => i.UserId == _readerId && i.StoryId == _storyId)).Should().Be(1);
        (await db.UserStoryInteractionDates.CountAsync(d => d.UserId == _readerId && d.StoryId == _storyId)).Should().Be(1);
        (await db.UserStats.Where(us => us.UserId == _authorId).Select(us => us.FavoritesOnStories).SingleAsync())
            .Should().Be(0, "the loser captured wasFavorite from the re-read row, so it moved no counter");
    }

    [Fact]
    public async Task SetState_ACompetingDatePartition_IsLoaded_NotA500()
    {
        // A reading-path row (HasStarted only) has no date partition yet; a favorite needs one.
        await SeedInteractionAsync(new UserStoryInteraction { UserId = _readerId, StoryId = _storyId, HasStarted = true });

        SetActiveUser(_readerId);
        InterleavingCommandInterceptor interceptor = new(ConnectionString, "INSERT INTO user_story_interaction_dates",
            interleavedSql: $"INSERT INTO user_story_interaction_dates (user_id, story_id) VALUES ({_readerId}, {_storyId});",
            interceptReaders: true);
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerUserStoryInteractionWriteService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerUserStoryInteractionWriteService>(scope, ConnectionString, interceptor);
        await using (writeDb)
        {
            await FluentActions.Awaiting(() => svc.SetUserStoryInteractionStateAsync(_storyId, Favorite))
                .Should().NotThrowAsync("moving the PK race to the partition table would only move the 500");
        }
        interceptor.Fired.Should().BeTrue();

        using IServiceScope verify = Factory.Services.CreateScope();
        UserStoryInteractionDate dates = await Db(verify).UserStoryInteractionDates
            .SingleAsync(d => d.UserId == _readerId && d.StoryId == _storyId);
        dates.FavoriteDate.Should().NotBeNull("the stamp lands on the partition the competitor created");
    }

    [Fact]
    public async Task SetState_OnAHasStartedOnlyRow_CreatesThePartition()
    {
        await SeedInteractionAsync(new UserStoryInteraction { UserId = _readerId, StoryId = _storyId, HasStarted = true });

        SetActiveUser(_readerId);
        using (IServiceScope scope = Factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IUserStoryInteractionWriteService>()
                .SetUserStoryInteractionStateAsync(_storyId, Favorite);

        using IServiceScope verify = Factory.Services.CreateScope();
        UserStoryInteraction row = await Db(verify).UserStoryInteractions
            .Include(i => i.InteractionDatePartition)
            .SingleAsync(i => i.UserId == _readerId && i.StoryId == _storyId);
        row.HasStarted.Should().BeTrue("the panel never touches HasStarted");
        row.IsFavorite.Should().BeTrue();
        row.InteractionDatePartition!.FavoriteDate.Should().NotBeNull();
    }

    [Fact]
    public async Task SetState_TheEnsuredRowDeletedBeforeItsReRead_IsEnsuredAgain_NotA401()
    {
        // The same user's all-false panel write in another tab sparse-deletes the row this call has just
        // ensured, between the ensure-insert and the re-read. The old re-read was FirstAsync, whose
        // InvalidOperationException EndpointHelpers maps to a 401 ("session expired").
        SetActiveUser(_readerId);
        InterleavingCommandInterceptor interceptor = new(ConnectionString, "FROM user_story_interactions AS",
            interleavedSql: $"DELETE FROM user_story_interactions WHERE user_id = {_readerId} AND story_id = {_storyId};",
            interceptReaders: true,
            fireOnMatch: 2); // match 1 is the initial load (no row yet); match 2 is the identical re-read
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerUserStoryInteractionWriteService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerUserStoryInteractionWriteService>(scope, ConnectionString, interceptor);
        await using (writeDb)
        {
            await FluentActions.Awaiting(() => svc.SetUserStoryInteractionStateAsync(_storyId, Favorite))
                .Should().NotThrowAsync("the ensure runs once more when its re-read finds the row gone");
        }
        interceptor.Fired.Should().BeTrue();

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(verify);
        UserStoryInteraction row = await db.UserStoryInteractions
            .Include(i => i.InteractionDatePartition)
            .SingleAsync(i => i.UserId == _readerId && i.StoryId == _storyId);
        row.IsFavorite.Should().BeTrue("the raise lands on the re-ensured row");
        row.InteractionDatePartition!.FavoriteDate.Should().NotBeNull();
        (await db.UserStats.Where(us => us.UserId == _authorId).Select(us => us.FavoritesOnStories).SingleAsync())
            .Should().Be(1, "one genuine false-to-true flip");
    }

    [Fact]
    public async Task SetState_TheRowDeletedBeforeItsPartitionRead_StartsOver_AndLandsOnARecreatedRow()
    {
        // A partition only disappears with its parent (FK cascade). Here the parent is deleted between the
        // partition's ensure-insert and its read, so this attempt cannot land (the update-vs-delete case):
        // it never re-creates an orphan partition, and the write starts over from the deleted state.
        await SeedInteractionAsync(new UserStoryInteraction { UserId = _readerId, StoryId = _storyId, HasStarted = true });

        SetActiveUser(_readerId);
        await LoseRaceAsync<ServerUserStoryInteractionWriteService>("FROM user_story_interaction_dates AS",
            $"DELETE FROM user_story_interactions WHERE user_id = {_readerId} AND story_id = {_storyId};",
            svc => svc.SetUserStoryInteractionStateAsync(_storyId, Favorite));

        using IServiceScope verify = Factory.Services.CreateScope();
        UserStoryInteraction row = await Db(verify).UserStoryInteractions
            .Include(i => i.InteractionDatePartition)
            .SingleAsync(i => i.UserId == _readerId && i.StoryId == _storyId);
        row.IsFavorite.Should().BeTrue("the write that finished last wins");
        row.HasStarted.Should().BeFalse("the re-created row starts from nothing; the panel never sets HasStarted");
        row.InteractionDatePartition!.FavoriteDate.Should().NotBeNull();
    }

    [Fact]
    public async Task MarkStarted_ACompetingFirstStart_IsAdopted_AndStoriesInProgressIsNotCountedTwice()
    {
        SetActiveUser(_readerId);
        InterleavingCommandInterceptor interceptor = new(ConnectionString, "INSERT INTO user_story_interactions",
            interleavedSql: $"""
                INSERT INTO user_story_interactions (user_id, story_id, has_started, is_completed, is_favorite,
                    is_hidden_favorite, is_followed, is_read_it_later, is_ignored)
                VALUES ({_readerId}, {_storyId}, true, false, false, false, false, false, false);
                """,
            interceptReaders: true);
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerUserStoryInteractionWriteService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerUserStoryInteractionWriteService>(scope, ConnectionString, interceptor);
        await using (writeDb)
        {
            await FluentActions.Awaiting(() => svc.MarkStartedAsync(_storyId)).Should().NotThrowAsync();
        }
        interceptor.Fired.Should().BeTrue();

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(verify);
        (await db.UserStoryInteractions.CountAsync(i => i.UserId == _readerId && i.StoryId == _storyId)).Should().Be(1);
        (await db.UserStats.Where(us => us.UserId == _readerId).Select(us => us.StoriesInProgress).SingleAsync())
            .Should().Be(0, "alreadyStarted was captured from the winner's row — no second +1");
    }

    [Fact]
    public async Task MarkCompleted_ACompetingFirstCompletion_ReturnsEarly_AndStoriesReadIsNotCountedTwice()
    {
        int storyId = await SeedStoryAsync(_authorId, status: StoryStatusEnum.Completed);
        int chapterId = await SeedChapterAsync(storyId);
        SetActiveUser(_readerId);
        InterleavingCommandInterceptor interceptor = new(ConnectionString, "INSERT INTO user_story_interactions",
            interleavedSql: $"""
                INSERT INTO user_story_interactions (user_id, story_id, has_started, is_completed, is_favorite,
                    is_hidden_favorite, is_followed, is_read_it_later, is_ignored)
                VALUES ({_readerId}, {storyId}, false, true, false, false, false, false, false);
                INSERT INTO user_story_interaction_dates (user_id, story_id, completed_date) VALUES ({_readerId}, {storyId}, now());
                """,
            interceptReaders: true);
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerUserStoryInteractionWriteService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerUserStoryInteractionWriteService>(scope, ConnectionString, interceptor);
        await using (writeDb)
        {
            (await svc.MarkCompletedAsync(storyId, chapterId)).Should().BeTrue();
        }
        interceptor.Fired.Should().BeTrue();

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(verify);
        (await db.UserStoryInteractions.CountAsync(i => i.UserId == _readerId && i.StoryId == storyId)).Should().Be(1);
        (await db.UserStoryInteractionDates.CountAsync(d => d.UserId == _readerId && d.StoryId == storyId)).Should().Be(1);
        (await db.UserStats.Where(us => us.UserId == _readerId).Select(us => us.StoriesRead).SingleAsync())
            .Should().Be(0, "the already-complete early return is evaluated on the re-read row");
    }

    [Fact]
    public async Task ReadItLaterFromCard_ACompetingSave_IsAdopted_AndRecordsNoAttribution()
    {
        int recommenderId = await SeedUserAsync("Recommender");
        int recId = await SeedRecommendationAsync(recommenderId: recommenderId, storyId: _storyId);

        SetActiveUser(_readerId);
        InterleavingCommandInterceptor interceptor = new(ConnectionString, "INSERT INTO user_story_interactions",
            interleavedSql: $"""
                INSERT INTO user_story_interactions (user_id, story_id, has_started, is_completed, is_favorite,
                    is_hidden_favorite, is_followed, is_read_it_later, is_ignored)
                VALUES ({_readerId}, {_storyId}, false, false, false, false, false, true, false);
                """,
            interceptReaders: true);
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerUserStoryInteractionWriteService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerUserStoryInteractionWriteService>(scope, ConnectionString, interceptor);
        await using (writeDb)
        {
            await FluentActions.Awaiting(() => svc.SetReadItLaterFromRecommendationAsync(recId)).Should().NotThrowAsync();
        }
        interceptor.Fired.Should().BeTrue();

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(verify);
        UserStoryInteraction row = await db.UserStoryInteractions
            .Include(i => i.InteractionDatePartition)
            .SingleAsync(i => i.UserId == _readerId && i.StoryId == _storyId);
        row.IsReadItLater.Should().BeTrue();
        row.InteractionDatePartition!.ReadItLaterDate.Should().NotBeNull();
        (await db.UserStoryRecommendationSources.CountAsync(s => s.UserId == _readerId))
            .Should().Be(0, "the bit was already set by the winner, so this card did not set it (the owner ruling's defining sentence)");
    }

    // ── Atomic counters: VersionCount (owner ruling) and the like toggles' landed value ──

    [Fact]
    public async Task AddAlternateVersion_AConcurrentIncrementLandingBeforeTheIncrement_IsNotLost()
    {
        SetActiveUser(_authorId);
        int chapterId;
        using (IServiceScope create = Factory.Services.CreateScope())
            chapterId = await create.ServiceProvider.GetRequiredService<IChapterWriteService>().CreateChapterAsync(
                new CreateChapterDto { StoryId = _storyId, ChapterText = "<p>Primary.</p>" });

        // Another version's +1 lands after this call loaded the chapter (VersionCount 1) and before its
        // increment. The old tracked `++` wrote back 2 — the competitor's increment was lost. It lands
        // after the version's commit, since until then the add holds the chapter row.
        InterleavingCommandInterceptor interceptor = new(ConnectionString, "UPDATE chapters",
            interleavedSql: $"UPDATE chapters SET version_count = version_count + 1 WHERE chapter_id = {chapterId};",
            interceptReaders: true);
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerChapterWriteService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerChapterWriteService>(scope, ConnectionString, interceptor);
        await using (writeDb)
        {
            await svc.AddAlternateVersionAsync(chapterId, new CreateChapterDto { StoryId = _storyId, ChapterText = "<p>Alternate.</p>" });
        }
        interceptor.Fired.Should().BeTrue();

        using IServiceScope verify = Factory.Services.CreateScope();
        (await Db(verify).Chapters.Where(c => c.ChapterId == chapterId).Select(c => c.VersionCount).SingleAsync())
            .Should().Be(3, "1 + the competitor's +1 + this call's atomic +1 — none lost");
    }

    [Fact]
    public async Task CommentLike_ReturnsTheLandedCount_IncludingALikeThatLandedMeanwhile()
    {
        long commentId = await SeedCommentOnAPublishedChapterAsync();
        int otherLiker = await SeedUserAsync("OtherLiker");

        // Another user's like (row + counter) lands between this call's load of the comment
        // (LikeCount 0) and its own counter statement. The old return was "loaded value + delta" = 1.
        SetActiveUser(_readerId);
        InterleavingCommandInterceptor interceptor = new(ConnectionString, "UPDATE base_comments",
            interleavedSql: $"""
                INSERT INTO comment_likes (comment_id, user_id) VALUES ({commentId}, {otherLiker});
                UPDATE base_comments SET like_count = like_count + 1 WHERE comment_id = {commentId};
                """);
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerCommentWriteService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerCommentWriteService>(scope, ConnectionString, interceptor);
        LikeResultDto result;
        await using (writeDb)
        {
            result = await svc.ToggleLikeAsync(commentId);
        }
        interceptor.Fired.Should().BeTrue();

        result.IsLiked.Should().BeTrue();
        result.LikeCount.Should().Be(2, "the response re-reads the landed value (the blog-post like's fix, applied to this sibling)");
    }

    [Fact]
    public async Task RecommendationLike_ReturnsTheLandedCount_IncludingALikeThatLandedMeanwhile()
    {
        int recId = await SeedRecommendationAsync(recommenderId: await SeedUserAsync("Recommender"), storyId: _storyId);
        int otherLiker = await SeedUserAsync("OtherLiker");

        SetActiveUser(_readerId);
        InterleavingCommandInterceptor interceptor = new(ConnectionString, "UPDATE recommendations",
            interleavedSql: $"""
                INSERT INTO recommendation_likes (recommendation_id, user_id) VALUES ({recId}, {otherLiker});
                UPDATE recommendations SET like_count = like_count + 1 WHERE recommendation_id = {recId};
                """);
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerRecommendationWriteService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerRecommendationWriteService>(scope, ConnectionString, interceptor);
        LikeResultDto result;
        await using (writeDb)
        {
            result = await svc.ToggleLikeAsync(recId);
        }
        interceptor.Fired.Should().BeTrue();

        result.IsLiked.Should().BeTrue();
        result.LikeCount.Should().Be(2, "the response re-reads the landed value, not 'loaded value + delta'");
    }

    // ── Lost races that answered a 500: the loser lands 0 rows, or starts over ────
    // Each competing write below is the same user's own, landing just before this call's statement.

    [Fact]
    public async Task Follow_ACompetingFollowLandingBeforeTheInsert_IsANoOp_AndCountsAndNotifiesNothing()
    {
        SetActiveUser(_readerId);
        await LoseRaceAsync<ServerFollowingWriteService>("INSERT INTO followed_users",
            $"INSERT INTO followed_users (user_id, followed_user_id, receive_alerts, date_followed) VALUES ({_readerId}, {_authorId}, true, now());",
            svc => svc.FollowAsync(_authorId));

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(verify);
        (await db.FollowedUsers.CountAsync(f => f.UserId == _readerId && f.FollowedUserId == _authorId)).Should().Be(1);
        (await db.UserStats.Where(us => us.UserId == _authorId).Select(us => us.FollowerCount).SingleAsync())
            .Should().Be(0, "only the insert that landed a row counts, and the competing raw insert counted nothing");
        (await db.Notifications.CountAsync(n => n.NotificationTypeId == NotificationTypeEnum.NewFollowerOnYou)).Should().Be(0);
    }

    [Fact]
    public async Task Unfollow_ACompetingUnfollowLandingBeforeTheDelete_IsANoOp_AndUncountsNothing()
    {
        await SeedFollowAsync(_readerId, _authorId);
        SetActiveUser(_readerId);
        await LoseRaceAsync<ServerFollowingWriteService>("DELETE FROM followed_users",
            $"DELETE FROM followed_users WHERE user_id = {_readerId} AND followed_user_id = {_authorId};",
            svc => svc.UnfollowAsync(_authorId));

        using IServiceScope verify = Factory.Services.CreateScope();
        (await Db(verify).UserStats.Where(us => us.UserId == _authorId).Select(us => us.FollowerCount).SingleAsync())
            .Should().Be(0, "only the delete that removed a row uncounts");
    }

    [Fact]
    public async Task RemoveVouch_ACompetingRemovalLandingBeforeTheDelete_IsANoOp()
    {
        await SeedVouchAsync(_readerId, _authorId);
        SetActiveUser(_readerId);
        await LoseRaceAsync<ServerFollowingWriteService>("DELETE FROM vouches",
            $"DELETE FROM vouches WHERE vouching_user_id = {_readerId} AND vouched_user_id = {_authorId};",
            svc => svc.RemoveVouchAsync(_authorId, withNote: false));

        using IServiceScope verify = Factory.Services.CreateScope();
        (await Db(verify).Vouches.AnyAsync(v => v.VouchingUserId == _readerId)).Should().BeFalse();
    }

    [Fact]
    public async Task Leave_ACompetingLeaveLandingBeforeTheDelete_IsANoOp_AndUncountsNothing()
    {
        SetActiveUser(_authorId);
        int groupId;
        using (IServiceScope create = Factory.Services.CreateScope())
            groupId = await create.ServiceProvider.GetRequiredService<IGroupWriteService>()
                .CreateGroupAsync(new CreateGroupDto { GroupName = "Left twice" });
        SetActiveUser(_readerId);
        using (IServiceScope join = Factory.Services.CreateScope())
            await join.ServiceProvider.GetRequiredService<IGroupWriteService>().JoinAsync(groupId);

        await LoseRaceAsync<ServerGroupWriteService>("DELETE FROM group_members",
            $"DELETE FROM group_members WHERE group_id = {groupId} AND user_id = {_readerId};",
            svc => svc.LeaveAsync(groupId));

        using IServiceScope verify = Factory.Services.CreateScope();
        (await Db(verify).UserStats.Where(us => us.UserId == _readerId).Select(us => us.GroupsJoined).SingleAsync())
            .Should().Be(1, "the join counted once, and the competing raw delete uncounted nothing, so neither does the loser");
    }

    [Fact]
    public async Task CommentLike_ACompetingLikeLandingBeforeTheInsert_AnswersLiked_AndCountsNothing()
    {
        long commentId = await SeedCommentOnAPublishedChapterAsync();
        SetActiveUser(_readerId);
        LikeResultDto result = await LoseRaceAsync<ServerCommentWriteService, LikeResultDto>("INSERT INTO comment_likes",
            $"INSERT INTO comment_likes (comment_id, user_id) VALUES ({commentId}, {_readerId});",
            svc => svc.ToggleLikeAsync(commentId));

        result.Should().Be(new LikeResultDto(0, true), "liked, as alone; the competing raw insert counted nothing, so neither does the loser");
    }

    [Fact]
    public async Task CommentUnlike_ACompetingUnlikeLandingBeforeTheDelete_AnswersUnliked_AndUncountsNothing()
    {
        long commentId = await SeedCommentOnAPublishedChapterAsync();
        await ExecuteAsync($"""
            INSERT INTO comment_likes (comment_id, user_id) VALUES ({commentId}, {_readerId});
            UPDATE base_comments SET like_count = 1 WHERE comment_id = {commentId};
            """);
        SetActiveUser(_readerId);
        LikeResultDto result = await LoseRaceAsync<ServerCommentWriteService, LikeResultDto>("DELETE FROM comment_likes",
            $"DELETE FROM comment_likes WHERE comment_id = {commentId} AND user_id = {_readerId};",
            svc => svc.ToggleLikeAsync(commentId));

        result.Should().Be(new LikeResultDto(1, false));
    }

    [Fact]
    public async Task RecommendationLike_ACompetingLikeLandingBeforeTheInsert_AnswersLiked_AndCountsNothing()
    {
        int recId = await SeedRecommendationAsync(recommenderId: await SeedUserAsync("Recommender"), storyId: _storyId);
        SetActiveUser(_readerId);
        LikeResultDto result = await LoseRaceAsync<ServerRecommendationWriteService, LikeResultDto>("INSERT INTO recommendation_likes",
            $"INSERT INTO recommendation_likes (recommendation_id, user_id) VALUES ({recId}, {_readerId});",
            svc => svc.ToggleLikeAsync(recId));

        result.Should().Be(new LikeResultDto(0, true));
    }

    [Fact]
    public async Task RecommendationUnlike_ACompetingUnlikeLandingBeforeTheDelete_AnswersUnliked_AndUncountsNothing()
    {
        int recId = await SeedRecommendationAsync(recommenderId: await SeedUserAsync("Recommender"), storyId: _storyId);
        await ExecuteAsync($"""
            INSERT INTO recommendation_likes (recommendation_id, user_id) VALUES ({recId}, {_readerId});
            UPDATE recommendations SET like_count = 1 WHERE recommendation_id = {recId};
            """);
        SetActiveUser(_readerId);
        LikeResultDto result = await LoseRaceAsync<ServerRecommendationWriteService, LikeResultDto>("DELETE FROM recommendation_likes",
            $"DELETE FROM recommendation_likes WHERE recommendation_id = {recId} AND user_id = {_readerId};",
            svc => svc.ToggleLikeAsync(recId));

        result.Should().Be(new LikeResultDto(1, false));
    }

    [Fact]
    public async Task BlogPostLike_ACompetingLikeLandingBeforeTheInsert_AnswersLiked_AndCountsNothing()
    {
        int postId = await SeedProfileBlogPostAsync(_authorId);
        SetActiveUser(_readerId);
        LikeResultDto result = await LoseRaceAsync<ServerBlogPostWriteService, LikeResultDto>("INSERT INTO blog_post_likes",
            $"INSERT INTO blog_post_likes (blog_post_id, user_id) VALUES ({postId}, {_readerId});",
            svc => svc.ToggleLikeAsync(postId));

        result.Should().Be(new LikeResultDto(0, true));
    }

    [Fact]
    public async Task BlogPostUnlike_ACompetingUnlikeLandingBeforeTheDelete_AnswersUnliked_AndUncountsNothing()
    {
        int postId = await SeedProfileBlogPostAsync(_authorId);
        await ExecuteAsync($"""
            INSERT INTO blog_post_likes (blog_post_id, user_id) VALUES ({postId}, {_readerId});
            UPDATE base_blog_posts SET like_count = 1 WHERE blog_post_id = {postId};
            """);
        SetActiveUser(_readerId);
        LikeResultDto result = await LoseRaceAsync<ServerBlogPostWriteService, LikeResultDto>("DELETE FROM blog_post_likes",
            $"DELETE FROM blog_post_likes WHERE blog_post_id = {postId} AND user_id = {_readerId};",
            svc => svc.ToggleLikeAsync(postId));

        result.Should().Be(new LikeResultDto(1, false));
    }

    [Fact]
    public async Task CustomListAdd_ACompetingAddLandingBeforeTheInsert_IsANoOp()
    {
        SetActiveUser(_readerId);
        int listId;
        using (IServiceScope create = Factory.Services.CreateScope())
            listId = await create.ServiceProvider.GetRequiredService<ICustomListWriteService>().CreateListAsync("Shelf", isPublic: false);

        await LoseRaceAsync<ServerCustomListWriteService>("INSERT INTO custom_list_entries",
            $"INSERT INTO custom_list_entries (list_id, story_id) VALUES ({listId}, {_storyId});",
            svc => svc.AddStoryAsync(listId, _storyId));

        using IServiceScope verify = Factory.Services.CreateScope();
        (await Db(verify).CustomListEntries.CountAsync(e => e.ListId == listId)).Should().Be(1);
    }

    [Fact]
    public async Task SeriesAdd_ACompetingAddLandingBeforeTheInsert_IsANoOp()
    {
        SetActiveUser(_authorId);
        int seriesId;
        using (IServiceScope create = Factory.Services.CreateScope())
            seriesId = await create.ServiceProvider.GetRequiredService<ISeriesWriteService>()
                .CreateSeriesAsync(new CreateSeriesDto { Name = "Twice added" });

        await LoseRaceAsync<ServerSeriesWriteService>("INSERT INTO series_entries",
            $"INSERT INTO series_entries (series_id, story_id, order_index) VALUES ({seriesId}, {_storyId}, 0);",
            svc => svc.AddStoryAsync(seriesId, _storyId));

        using IServiceScope verify = Factory.Services.CreateScope();
        (await Db(verify).SeriesEntries.CountAsync(e => e.SeriesId == seriesId)).Should().Be(1);
    }

    [Fact]
    public async Task MarkChapterRead_ACompetingMarkLandingBeforeTheInsert_LandsOnItsRow()
    {
        int chapterId = await SeedPublishedChapterAsync();
        SetActiveUser(_readerId);
        await LoseRaceAsync<ServerChapterReadMarkWriteService>("INSERT INTO user_chapter_interactions",
            $"INSERT INTO user_chapter_interactions (user_id, chapter_id, is_read, read_progress, last_interaction_date) VALUES ({_readerId}, {chapterId}, false, 0.5, now());",
            svc => svc.SetChapterReadAsync(chapterId, true));

        using IServiceScope verify = Factory.Services.CreateScope();
        UserChapterInteraction row = await Db(verify).UserChapterInteractions.SingleAsync(i => i.UserId == _readerId);
        row.IsRead.Should().BeTrue();
        row.ReadProgress.Should().Be(1f);
    }

    [Fact]
    public async Task MarkAllChaptersRead_ACompetingMarkLandingBeforeTheInsert_LandsOnItsRow()
    {
        int chapterId = await SeedPublishedChapterAsync();
        SetActiveUser(_readerId);
        await LoseRaceAsync<ServerChapterReadMarkWriteService>("INSERT INTO user_chapter_interactions",
            $"INSERT INTO user_chapter_interactions (user_id, chapter_id, is_read, read_progress, last_interaction_date) VALUES ({_readerId}, {chapterId}, false, 0.5, now());",
            svc => svc.SetAllChaptersReadAsync(_storyId, [chapterId], true));

        using IServiceScope verify = Factory.Services.CreateScope();
        (await Db(verify).UserChapterInteractions.SingleAsync(i => i.UserId == _readerId)).IsRead.Should().BeTrue();
    }

    [Fact]
    public async Task MarkChapterRead_AConcurrentClearDeletingTheStorysRowBeforeItsStart_LandsOnARecreatedRow()
    {
        int chapterId = await SeedPublishedChapterAsync();
        await SeedInteractionAsync(new UserStoryInteraction { UserId = _readerId, StoryId = _storyId, IsFavorite = true });
        SetActiveUser(_readerId);
        await LoseRaceAsync<ServerChapterReadMarkWriteService>("UPDATE user_story_interactions",
            $"DELETE FROM user_story_interactions WHERE user_id = {_readerId} AND story_id = {_storyId};",
            svc => svc.SetChapterReadAsync(chapterId, true));

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(verify);
        (await db.UserChapterInteractions.SingleAsync(i => i.UserId == _readerId)).IsRead.Should().BeTrue();
        UserStoryInteraction row = await db.UserStoryInteractions.SingleAsync(i => i.UserId == _readerId && i.StoryId == _storyId);
        (row.HasStarted, row.IsFavorite).Should().Be((true, false));
        (await db.UserStats.Where(us => us.UserId == _readerId).Select(us => us.StoriesInProgress).SingleAsync())
            .Should().Be(1, "one genuine start, counted once");
    }

    [Fact]
    public async Task RecordSuccess_ACompetingYesLandingBeforeTheRecord_AnswersAsAlreadyRecorded_AndCountsNothing()
    {
        int recId = await SeedRecommendationAsync(recommenderId: await SeedUserAsync("Recommender"), storyId: _storyId);
        await SeedInteractionAsync(new UserStoryInteraction { UserId = _readerId, StoryId = _storyId, HasStarted = true });
        await ExecuteAsync($"INSERT INTO user_story_recommendation_sources (user_id, story_id, source_recommendation_id) VALUES ({_readerId}, {_storyId}, {recId});");
        SetActiveUser(_readerId);
        await LoseRaceAsync<ServerRecommendationWriteService>("recommendation_successes (user_id",
            $"""
            DELETE FROM user_story_recommendation_sources WHERE user_id = {_readerId};
            INSERT INTO recommendation_successes (user_id, recommendation_id) VALUES ({_readerId}, {recId});
            """,
            svc => svc.RecordSuccessAsync(recId));

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(verify);
        (await db.RecommendationSuccesses.CountAsync(s => s.UserId == _readerId)).Should().Be(1);
        (await db.UserStoryRecommendationSources.AnyAsync(s => s.UserId == _readerId)).Should().BeFalse();
        (await db.Recommendations.Where(r => r.RecommendationId == recId).Select(r => r.SuccessfulRecCount).SingleAsync())
            .Should().Be(0, "the competing raw record counted nothing, and the loser recorded nothing to count");
    }

    [Fact]
    public async Task SetReceiveAlerts_AnUnfollowLandingBeforeTheWrite_IsRefusedAsNotFollowing()
    {
        await SeedFollowAsync(_readerId, _authorId);
        SetActiveUser(_readerId);
        await FluentActions.Awaiting(() => LoseRaceAsync<ServerFollowingWriteService>("UPDATE followed_users",
                $"DELETE FROM followed_users WHERE user_id = {_readerId} AND followed_user_id = {_authorId};",
                svc => svc.SetReceiveAlertsAsync(_authorId, false)))
            .Should().ThrowAsync<FollowingValidationException>().WithMessage("*not following*");
    }

    [Fact]
    public async Task RevokeCredit_ACompetingRevokeLandingBeforeTheDelete_IsANoOp_AndUncountsNothing()
    {
        using (IServiceScope seed = Factory.Services.CreateScope())
        {
            Db(seed).StoryAcknowledgments.Add(new StoryAcknowledgment
            {
                StoryId = _storyId, AcknowledgedUserId = _readerId, AcknowledgmentRoleId = 1,
                StatusId = StoryAcknowledgmentStatus.Accepted, DateAcknowledged = DateTime.UtcNow,
            });
            await Db(seed).SaveChangesAsync();
        }
        await ExecuteAsync($"UPDATE user_stats SET acknowledged_as_beta_reader_count = 1 WHERE user_id = {_readerId};");
        SetActiveUser(_authorId);
        await LoseRaceAsync<ServerStoryAcknowledgmentWriteService>("DELETE FROM story_acknowledgments",
            $"DELETE FROM story_acknowledgments WHERE story_id = {_storyId};",
            svc => svc.RevokeAsync(_storyId, _readerId, 1));

        using IServiceScope verify = Factory.Services.CreateScope();
        (await Db(verify).UserStats.Where(us => us.UserId == _readerId).Select(us => us.AcknowledgedAsBetaReaderCount).SingleAsync())
            .Should().Be(1, "the competing raw delete uncounted nothing, so neither does the loser");
    }

    [Fact]
    public async Task DeleteLineage_ACompetingDeleteLandingBeforeTheDelete_IsANoOp_AndUncountsNothing()
    {
        (int sourceStoryId, int targetStoryId) = await RequestInspiredByAsync();
        SetActiveUser(_authorId);
        await ApproveAsync(sourceStoryId, targetStoryId);
        SetActiveUser(_readerId);
        await LoseRaceAsync<ServerStoryLineageWriteService>("DELETE FROM story_lineages",
            $"DELETE FROM story_lineages WHERE source_story_id = {sourceStoryId};",
            svc => svc.DeleteLineageAsync(sourceStoryId, targetStoryId, 1));

        using IServiceScope verify = Factory.Services.CreateScope();
        (await Db(verify).UserStats.Where(us => us.UserId == _authorId).Select(us => us.AcknowledgedAsInspirationCount).SingleAsync())
            .Should().Be(1, "the approve counted once, and the competing raw delete uncounted nothing, so neither does the loser");
    }

    [Fact]
    public async Task AddAlternateVersion_DuringAConcurrentAddOnTheChapter_WaitsForIt_AndTakesTheSortOrderAfterIt()
    {
        int chapterId = await SeedPublishedChapterAsync();
        await using NpgsqlConnection competing = new(ConnectionString);
        await competing.OpenAsync();
        await using NpgsqlTransaction tx = await competing.BeginTransactionAsync();
        await using (NpgsqlCommand open = new($"""
            SELECT 1 FROM chapters WHERE chapter_id = {chapterId} FOR NO KEY UPDATE;
            INSERT INTO chapter_contents (chapter_id, author_id, sort_order, chapter_text, word_count) VALUES ({chapterId}, {_authorId}, 1, '<p>Competing.</p>', 1);
            """, competing, tx))
            await open.ExecuteNonQueryAsync();

        SetActiveUser(_authorId);
        using IServiceScope scope = Factory.Services.CreateScope();
        Task<long> add = scope.ServiceProvider.GetRequiredService<IChapterWriteService>()
            .AddAlternateVersionAsync(chapterId, new CreateChapterDto { StoryId = _storyId, ChapterText = "<p>Mine.</p>" });
        (await WaitUntilAsync(AnyLockWaitAsync)).Should().BeTrue("the add reached the chapter row the other add holds");
        await tx.CommitAsync();
        long contentId = await add;

        using IServiceScope verify = Factory.Services.CreateScope();
        (await Db(verify).ChapterContents.SingleAsync(c => c.ChapterContentId == contentId)).SortOrder
            .Should().Be(2, "the add waited for the other, then read the sort order after it");
    }

    [Fact]
    public async Task CreateChapter_DuringAConcurrentCreateOnTheStory_WaitsForIt_AndTakesTheNumberAfterIt()
    {
        // A concurrent create holds the story's row lock, its chapter 1 not yet committed. Without the
        // lock this create also read MAX + 1 = 1, and the unique index refused it once the other committed.
        await using NpgsqlConnection competing = new(ConnectionString);
        await competing.OpenAsync();
        await using NpgsqlTransaction tx = await competing.BeginTransactionAsync();
        await using (NpgsqlCommand open = new($"""
            SELECT 1 FROM stories WHERE story_id = {_storyId} FOR NO KEY UPDATE;
            INSERT INTO chapters (story_id, chapter_number, title, is_published, version_count) VALUES ({_storyId}, 1, 'Competing', false, 1);
            """, competing, tx))
            await open.ExecuteNonQueryAsync();

        SetActiveUser(_authorId);
        using IServiceScope scope = Factory.Services.CreateScope();
        Task<int> create = scope.ServiceProvider.GetRequiredService<IChapterWriteService>()
            .CreateChapterAsync(new CreateChapterDto { StoryId = _storyId, ChapterText = "<p>Mine.</p>" });
        (await WaitUntilAsync(AnyLockWaitAsync)).Should().BeTrue("the create reached the story row the other create holds");
        await tx.CommitAsync();
        int chapterId = await create;

        using IServiceScope verify = Factory.Services.CreateScope();
        Chapter mine = await Db(verify).Chapters.SingleAsync(c => c.ChapterId == chapterId);
        mine.ChapterNumber.Should().Be(2, "the create waited for the other, then read the number after it");
        mine.Title.Should().Be("Chapter 2");
        mine.PrimaryContentId.Should().NotBeNull();
    }

    [Fact]
    public async Task MarkStarted_ACompetingAttributionLandingBeforeTheSave_IsAdopted_AndCountsOnce()
    {
        int recId = await SeedRecommendationAsync(recommenderId: await SeedUserAsync("Recommender"), storyId: _storyId);
        await SeedInteractionAsync(new UserStoryInteraction { UserId = _readerId, StoryId = _storyId });
        SetActiveUser(_readerId);
        await LoseRaceAsync<ServerUserStoryInteractionWriteService>("INSERT INTO user_story_recommendation_sources",
            $"INSERT INTO user_story_recommendation_sources (user_id, story_id, source_recommendation_id) VALUES ({_readerId}, {_storyId}, {recId});",
            svc => svc.MarkStartedAsync(_storyId, recId));

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(verify);
        (await db.UserStoryRecommendationSources.CountAsync(s => s.UserId == _readerId)).Should().Be(1);
        (await db.UserStoryInteractions.SingleAsync(i => i.UserId == _readerId && i.StoryId == _storyId)).HasStarted
            .Should().BeTrue("the retry lands the bit the lost attempt rolled back");
        (await db.UserStats.Where(us => us.UserId == _readerId).Select(us => us.StoriesInProgress).SingleAsync())
            .Should().Be(1, "one genuine start, counted once");
    }

    [Fact]
    public async Task SetState_AConcurrentClearDeletingTheRowFirst_LeavesItDeleted_NotA500()
    {
        await SeedInteractionAsync(new UserStoryInteraction { UserId = _readerId, StoryId = _storyId, IsFavorite = true });
        SetActiveUser(_readerId);
        await LoseRaceAsync<ServerUserStoryInteractionWriteService>("UPDATE user_story_interactions",
            $"DELETE FROM user_story_interactions WHERE user_id = {_readerId} AND story_id = {_storyId};",
            svc => svc.SetUserStoryInteractionStateAsync(_storyId, Unfavorite));

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(verify);
        (await db.UserStoryInteractions.AnyAsync(i => i.UserId == _readerId)).Should().BeFalse();
        (await db.UserStats.Where(us => us.UserId == _authorId).Select(us => us.FavoritesOnStories).SingleAsync())
            .Should().Be(0, "the retry finds no row and nothing to clear, so it uncounts nothing");
    }

    [Fact]
    public async Task SetState_AMarkMadeElsewhereBeforeTheEmptiedRowIsDeleted_KeepsTheRow()
    {
        await SeedInteractionAsync(new UserStoryInteraction { UserId = _readerId, StoryId = _storyId, IsFavorite = true });
        SetActiveUser(_readerId);
        await LoseRaceAsync<ServerUserStoryInteractionWriteService>("DELETE FROM user_story_interactions",
            $"UPDATE user_story_interactions SET is_read_it_later = true WHERE user_id = {_readerId} AND story_id = {_storyId};",
            svc => svc.SetUserStoryInteractionStateAsync(_storyId, Unfavorite));

        using IServiceScope verify = Factory.Services.CreateScope();
        UserStoryInteraction row = await Db(verify).UserStoryInteractions
            .SingleAsync(i => i.UserId == _readerId && i.StoryId == _storyId);
        row.IsReadItLater.Should().BeTrue("the clear of another mark must not take it along");
        row.IsFavorite.Should().BeFalse();
    }

    [Fact]
    public async Task SetState_AConcurrentClearDeletingTheRowBeforeTheSave_LandsOnARecreatedRow()
    {
        await SeedInteractionAsync(new UserStoryInteraction { UserId = _readerId, StoryId = _storyId, IsFollowed = true });
        SetActiveUser(_readerId);
        await LoseRaceAsync<ServerUserStoryInteractionWriteService>("UPDATE user_story_interactions",
            $"DELETE FROM user_story_interactions WHERE user_id = {_readerId} AND story_id = {_storyId};",
            svc => svc.SetUserStoryInteractionStateAsync(_storyId, Favorite));

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(verify);
        UserStoryInteraction row = await db.UserStoryInteractions
            .Include(i => i.InteractionDatePartition)
            .SingleAsync(i => i.UserId == _readerId && i.StoryId == _storyId);
        row.IsFavorite.Should().BeTrue("the write that finished last wins");
        row.IsFollowed.Should().BeFalse("the concurrent clear removed it, and the retry reads the row afresh");
        row.InteractionDatePartition!.FavoriteDate.Should().NotBeNull();
        (await db.UserStats.Where(us => us.UserId == _authorId).Select(us => us.FavoritesOnStories).SingleAsync())
            .Should().Be(1, "one false-to-true flip on the re-created row");
    }

    [Fact]
    public async Task SetState_AConcurrentClearDeletingTheRowBeforeItsPartitionInsert_LandsOnARecreatedRow()
    {
        // The all-false row has no partition, so the raise inserts one, and the parent's foreign key
        // refuses that insert once the clear has deleted the row.
        await SeedInteractionAsync(new UserStoryInteraction { UserId = _readerId, StoryId = _storyId });
        SetActiveUser(_readerId);
        await LoseRaceAsync<ServerUserStoryInteractionWriteService>("INSERT INTO user_story_interaction_dates",
            $"DELETE FROM user_story_interactions WHERE user_id = {_readerId} AND story_id = {_storyId};",
            svc => svc.SetUserStoryInteractionStateAsync(_storyId, Favorite));

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(verify);
        UserStoryInteraction row = await db.UserStoryInteractions
            .Include(i => i.InteractionDatePartition)
            .SingleAsync(i => i.UserId == _readerId && i.StoryId == _storyId);
        row.IsFavorite.Should().BeTrue("the write that finished last wins");
        row.InteractionDatePartition!.FavoriteDate.Should().NotBeNull();
        (await db.UserStats.Where(us => us.UserId == _authorId).Select(us => us.FavoritesOnStories).SingleAsync())
            .Should().Be(1, "one false-to-true flip on the re-created row");
    }

    [Fact]
    public async Task MarkStarted_AConcurrentClearDeletingTheRowBeforeTheAttributionInsert_LandsOnARecreatedRow()
    {
        int recId = await SeedRecommendationAsync(recommenderId: await SeedUserAsync("Recommender"), storyId: _storyId);
        await SeedInteractionAsync(new UserStoryInteraction { UserId = _readerId, StoryId = _storyId });
        SetActiveUser(_readerId);
        await LoseRaceAsync<ServerUserStoryInteractionWriteService>("INSERT INTO user_story_recommendation_sources",
            $"DELETE FROM user_story_interactions WHERE user_id = {_readerId} AND story_id = {_storyId};",
            svc => svc.MarkStartedAsync(_storyId, recId));

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(verify);
        (await db.UserStoryInteractions.SingleAsync(i => i.UserId == _readerId && i.StoryId == _storyId)).HasStarted
            .Should().BeTrue("the retry lands the start on a re-created row");
        (await db.UserStoryRecommendationSources.SingleAsync(s => s.UserId == _readerId)).SourceRecommendationId
            .Should().Be(recId);
        (await db.UserStats.Where(us => us.UserId == _readerId).Select(us => us.StoriesInProgress).SingleAsync())
            .Should().Be(1, "one genuine start, counted once");
    }

    // ── Lineage approve ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ApproveLineage_Twice_TheSecondIsRefused_AndCountsAndNotifiesOnce()
    {
        (int sourceStoryId, int targetStoryId) = await RequestInspiredByAsync();
        await SeedStoriesWrittenGroundTruthAsync();

        SetActiveUser(_authorId);
        await ApproveAsync(sourceStoryId, targetStoryId);
        await FluentActions.Awaiting(() => ApproveAsync(sourceStoryId, targetStoryId))
            .Should().ThrowAsync<StoryLineageValidationException>().WithMessage("*no longer pending*");

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(verify);
        (await db.UserStats.Where(us => us.UserId == _authorId).Select(us => us.AcknowledgedAsInspirationCount).SingleAsync())
            .Should().Be(1, "a double approve used to increment twice");
        (await db.Notifications.CountAsync(n => n.RecipientUserId == _readerId
                                               && n.NotificationTypeId == NotificationTypeEnum.StoryLineageApproved))
            .Should().Be(1);

        // testing.md "Counter convergence": the wired count equals the recompute.
        UserStatRecalcResult pass = await verify.ServiceProvider.GetRequiredService<UserStatRecalculator>().RecalculateAllAsync();
        pass.RowsInserted.Should().Be(0, "both users have seeded UserStat rows");
        pass.CountersCorrected.Should().Be(0, "the wired AcknowledgedAsInspirationCount must equal the recompute");
    }

    [Fact]
    public async Task ApproveLineage_AnApprovalLandingBetweenTheReadAndTheWrite_IsRefused_AndCountsNothing()
    {
        (int sourceStoryId, int targetStoryId) = await RequestInspiredByAsync();

        SetActiveUser(_authorId);
        InterleavingCommandInterceptor interceptor = new(ConnectionString, "UPDATE story_lineages",
            interleavedSql: $"""
                UPDATE story_lineages SET status_id = {(short)StoryLineageStatus.Approved}
                WHERE source_story_id = {sourceStoryId} AND target_story_id = {targetStoryId} AND relationship_type_id = 1;
                """,
            interceptReaders: true);
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerStoryLineageWriteService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerStoryLineageWriteService>(scope, ConnectionString, interceptor);
        await using (writeDb)
        {
            await FluentActions.Awaiting(() => svc.ApproveLineageAsync(sourceStoryId, targetStoryId, 1))
                .Should().ThrowAsync<StoryLineageValidationException>(
                    "the conditional WHERE status = Pending finds nothing once the competitor approved");
        }
        interceptor.Fired.Should().BeTrue();

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(verify);
        (await db.UserStats.Where(us => us.UserId == _authorId).Select(us => us.AcknowledgedAsInspirationCount).SingleAsync())
            .Should().Be(0, "the loser of the race neither counts nor notifies");
        (await db.Notifications.CountAsync(n => n.NotificationTypeId == NotificationTypeEnum.StoryLineageApproved))
            .Should().Be(0);
    }

    // ── helpers ──────────────────────────────────────────────────────────────────

    private static readonly UserStoryInteractionStateUpdate Favorite = new(IsFavorite: true);

    private static readonly UserStoryInteractionStateUpdate Unfavorite = new(IsFavorite: false);

    private static ApplicationDbContext Db(IServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

    /// <summary>Runs <paramref name="act"/> on a <typeparamref name="TService"/> whose write context runs
    /// <paramref name="competingSql"/> just before its first command containing <paramref name="marker"/>
    /// (readers included, so a pre-fix tracked save matches too), and asserts the competitor landed.
    /// Throws whatever <paramref name="act"/> throws, so a 500 fails the test.</summary>
    private async Task<TResult> LoseRaceAsync<TService, TResult>(string marker, string competingSql, Func<TService, Task<TResult>> act)
        where TService : notnull
    {
        InterleavingCommandInterceptor interceptor = new(ConnectionString, marker, interleavedSql: competingSql, interceptReaders: true);
        using IServiceScope scope = Factory.Services.CreateScope();
        (TService svc, ApplicationDbContext writeDb) = InterleavingCommandInterceptor.CreateService<TService>(scope, ConnectionString, interceptor);
        TResult result;
        await using (writeDb)
        {
            result = await act(svc);
        }
        interceptor.Fired.Should().BeTrue();
        return result;
    }

    private Task LoseRaceAsync<TService>(string marker, string competingSql, Func<TService, Task> act) where TService : notnull =>
        LoseRaceAsync<TService, bool>(marker, competingSql, async svc => { await act(svc); return true; });

    /// <summary>SeedStoryAsync bypasses CreateStoryAsync's +1. Before a convergence pass, each user's
    /// StoriesWritten gets the ground truth those direct inserts created (testing.md "Counter
    /// convergence"), so the pass compares only what the test's own wired ops moved.</summary>
    private async Task SeedStoriesWrittenGroundTruthAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(scope);
        foreach (int userId in new[] { _authorId, _readerId })
        {
            int stories = await db.Stories.CountAsync(s => s.AuthorId == userId);
            await db.UserStats.Where(us => us.UserId == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(us => us.StoriesWritten, stories));
        }
    }

    /// <summary>The prior reading-path state a test starts from (in production, MarkStartedAsync).</summary>
    private async Task SeedInteractionAsync(UserStoryInteraction row)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        Db(scope).UserStoryInteractions.Add(row);
        await Db(scope).SaveChangesAsync();
    }

    /// <summary>A comment by the author on a published chapter of <c>_storyId</c>, so the reader can
    /// see (and like) it.</summary>
    private async Task<long> SeedCommentOnAPublishedChapterAsync()
    {
        int chapterId = await SeedPublishedChapterAsync();
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(scope);
        ChapterComment comment = new()
        {
            ChapterId = chapterId, UserId = _authorId, CommentText = "<p>Hi.</p>", DatePosted = DateTime.UtcNow,
        };
        db.ChapterComments.Add(comment);
        await db.SaveChangesAsync();
        return comment.CommentId;
    }

    /// <summary>A published chapter 1 of <c>_storyId</c>, inline with the two-step <c>PrimaryContentId</c>.</summary>
    private async Task<int> SeedPublishedChapterAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(scope);
        Chapter chapter = new()
        {
            StoryId = _storyId, ChapterNumber = 1, Title = "Ch1", IsPublished = true,
            FirstPublishedDate = DateTime.UtcNow, VersionCount = 1,
        };
        db.Chapters.Add(chapter);
        await db.SaveChangesAsync();
        ChapterContent content = new()
        {
            ChapterId = chapter.ChapterId, AuthorId = _authorId, ChapterText = "<p>Text.</p>", WordCount = 1,
            PublishDate = DateTime.UtcNow,
        };
        db.ChapterContents.Add(content);
        await db.SaveChangesAsync();
        chapter.PrimaryContentId = content.ChapterContentId;
        await db.SaveChangesAsync();
        return chapter.ChapterId;
    }

    /// <summary>The reader's story cites the author's story as "Inspired By" (type 1) — Pending, since
    /// the two stories have different authors. The target author (<c>_authorId</c>) approves.</summary>
    private async Task<(int Source, int Target)> RequestInspiredByAsync()
    {
        int sourceStoryId = await SeedStoryAsync(_readerId);
        SetActiveUser(_readerId);
        using IServiceScope scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IStoryLineageWriteService>().RequestLineageAsync(
            new CreateStoryLineageDto { SourceStoryId = sourceStoryId, TargetStoryId = _storyId, TypeId = 1 });
        return (sourceStoryId, _storyId);
    }

    private async Task ApproveAsync(int sourceStoryId, int targetStoryId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IStoryLineageWriteService>()
            .ApproveLineageAsync(sourceStoryId, targetStoryId, 1);
    }
}
