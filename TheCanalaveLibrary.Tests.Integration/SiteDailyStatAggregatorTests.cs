using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Integration tests for <see cref="SiteDailyStatAggregator"/> (WU-SiteDailyStat) —
/// one dated event of every counted kind is seeded on a target UTC day (plus one deliberately
/// outside the day's range, to prove boundary filtering), the aggregator upserts, and every column
/// on the resulting <c>site_daily_stats</c> row is asserted. A second pass proves the upsert
/// <b>recomputes</b> rather than accumulates (unlike the view-count flusher's <c>+=</c>).
///
/// <c>site_daily_stats</c> is the one Layer-8 table with an EF model (layer8-data-marts.md), so
/// this test reads it via <c>ApplicationDbContext.SiteDailyStats</c> like any other entity — no
/// raw-SQL row hand-mapping needed on the assertion side.
/// </summary>
[Collection("Postgres")]
public class SiteDailyStatAggregatorTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    // One clock reading for the whole test, passed to the aggregator too: the day is chosen from it
    // and its active_users measurability is decided against it, so a run that crosses UTC midnight
    // cannot make the day unmeasurable between the two (WU-SchemaHardening review fixes, 2026-10-13).
    private readonly DateTime _now = DateTime.UtcNow;

    // The previous completed UTC day — the worker's daily target, and the only completed day whose
    // active_users is still measurable (WU-SchemaHardening; an older day is written NULL).
    private DateOnly Day => SiteDailyStatWorker.PreviousCompletedUtcDay(_now);
    private DateTime InDay => Day.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
    private DateTime BeforeDay => Day.AddDays(-1).ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);

    private int _userAId;
    private int _storyS1Id;
    private int _chapterId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        _userAId = await SeedUserAsync("StatsUserA");
        int userBId = await SeedUserAsync("StatsUserB");

        // --- new_users / total_users: A is "new" today, B predates the window (total only) ---
        await db.Database.ExecuteSqlAsync($"UPDATE \"AspNetUsers\" SET created_utc = {InDay} WHERE id = {_userAId}");
        await db.Database.ExecuteSqlAsync($"UPDATE \"AspNetUsers\" SET created_utc = {Day.AddDays(-30).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)} WHERE id = {userBId}");
        // --- active_users: A pinged today; B never did ---
        await db.Database.ExecuteSqlAsync($"UPDATE \"AspNetUsers\" SET last_active_utc = {InDay} WHERE id = {_userAId}");

        // --- new_stories / total_stories / total_words: S1 published today (word_count 500),
        // S2 published earlier (word_count 300) — both visible/InProgress, both count toward totals.
        _storyS1Id = await SeedStoryAsync(_userAId);
        int storyS2Id = await SeedStoryAsync(_userAId);
        await db.Database.ExecuteSqlAsync($"UPDATE stories SET published_date = {InDay}, word_count = 500 WHERE story_id = {_storyS1Id}");
        await db.Database.ExecuteSqlAsync($"UPDATE stories SET published_date = {Day.AddDays(-10).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)}, word_count = 300 WHERE story_id = {storyS2Id}");

        // --- total_stories / total_words exclusions (WU-CounterSymmetry):
        // total_words uses total_stories' own predicate, so none of these three may count. A Draft
        // (never published), a taken-down story (published before the window, so it never touches
        // new_stories either), and a story first published AFTER the day.
        int draftId = await SeedStoryAsync(_userAId, status: StoryStatusEnum.Draft);
        int takenDownId = await SeedStoryAsync(_userAId);
        int laterId = await SeedStoryAsync(_userAId);
        await db.Database.ExecuteSqlAsync($"UPDATE stories SET word_count = 1000 WHERE story_id = {draftId}");
        await db.Database.ExecuteSqlAsync($"UPDATE stories SET published_date = {Day.AddDays(-5).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)}, is_taken_down = true, word_count = 2000 WHERE story_id = {takenDownId}");
        await db.Database.ExecuteSqlAsync($"UPDATE stories SET published_date = {Day.AddDays(1).ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc)}, word_count = 4000 WHERE story_id = {laterId}");

        // --- new_chapters / new_words: one published chapter on S1 today, 500 words. Counted on the
        // chapter-level anchor Chapter.FirstPublishedDate (owner ruling, WU-StoryLifecycle), not the version's
        // PublishDate ---
        Chapter chapter = new()
        {
            StoryId = _storyS1Id, ChapterNumber = 1, Title = "Ch1", IsPublished = true, FirstPublishedDate = InDay,
        };
        db.Chapters.Add(chapter);
        await db.SaveChangesAsync();
        ChapterContent content = new()
        {
            ChapterId = chapter.ChapterId, AuthorId = _userAId, ChapterText = "text",
            WordCount = 500, PublishDate = InDay,
        };
        db.ChapterContents.Add(content);
        await db.SaveChangesAsync();
        chapter.PrimaryContentId = content.ChapterContentId;
        await db.SaveChangesAsync();
        _chapterId = chapter.ChapterId;

        // --- new_comments: one in-window ChapterComment, one deliberately BEFORE the window
        // (proves day-boundary filtering excludes it) ---
        db.ChapterComments.Add(new ChapterComment
        {
            ChapterId = _chapterId, UserId = _userAId, CommentText = "in window", DatePosted = InDay,
        });
        db.ChapterComments.Add(new ChapterComment
        {
            ChapterId = _chapterId, UserId = _userAId, CommentText = "before window", DatePosted = BeforeDay,
        });
        await db.SaveChangesAsync();

        // --- new_blog_posts ---
        db.ProfileBlogPosts.Add(new ProfileBlogPost
        {
            AuthorId = _userAId, Title = "post", Content = "content", IsPublished = true,
            DateCreated = InDay, LastUpdatedDate = InDay, Rating = Rating.E,
        });

        // --- new_groups ---
        db.Groups.Add(new Group
        {
            CreatorId = _userAId, GroupName = "Test Group", AudienceRating = Rating.E,
            MaxContentRating = Rating.E, DateCreated = InDay,
        });

        // --- new_follows ---
        db.FollowedUsers.Add(new FollowedUser { UserId = _userAId, FollowedUserId = userBId, DateFollowed = InDay });

        // --- new_recommendations_written ---
        Recommendation rec = new()
        {
            StoryId = _storyS1Id, RecommenderId = _userAId, StatusId = 2, DatePosted = InDay,
            RecommendationDetail = new RecommendationDetail { Text = "great story" },
        };
        db.Recommendations.Add(rec);
        await db.SaveChangesAsync();

        // --- new_recommendation_successes ---
        db.RecommendationSuccesses.Add(new RecommendationSuccess
        {
            UserId = userBId, RecommendationId = rec.RecommendationId, DateRecorded = InDay,
        });

        // --- reports_filed (filed today, still open) and reports_resolved (filed earlier,
        // resolved today) — kept as two separate rows so the two counters can't be conflated ---
        db.Reports.Add(new Report
        {
            ReporterUserId = _userAId, ReportedEntityType = ReportedEntityType.Story,
            ReportedEntityId = _storyS1Id, ReportReasonId = 1,
            ReportStatusId = ReportStatusEnum.Open, DateReported = InDay,
        });
        db.Reports.Add(new Report
        {
            ReporterUserId = _userAId, ReportedEntityType = ReportedEntityType.Story,
            ReportedEntityId = storyS2Id, ReportReasonId = 1,
            ReportStatusId = ReportStatusEnum.ResolvedNoAction,
            DateReported = BeforeDay, DateResolved = InDay,
        });

        // --- favorites_added ---
        db.UserStoryInteractions.Add(new UserStoryInteraction
        {
            UserId = _userAId, StoryId = _storyS1Id, IsFavorite = true,
            InteractionDatePartition = new UserStoryInteractionDate { FavoriteDate = InDay },
        });

        // --- chapters_read (approximate proxy) ---
        db.UserChapterInteractions.Add(new UserChapterInteraction
        {
            UserId = _userAId, ChapterId = _chapterId, ReadProgress = 1.0f, IsRead = true,
            LastInteractionDate = InDay,
        });

        await db.SaveChangesAsync();

        // --- story_views: daily_story_stats has no EF model — raw SQL, matching the R2 pattern ---
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO daily_story_stats (story_id, stat_date, view_count) VALUES ({_storyS1Id}, {Day}, 42)");
    }

    [Fact]
    public async Task UpsertDayAsync_ComputesEveryCounter()
    {
        await UpsertAsync();

        SiteDailyStat? row = await LoadRowAsync();
        row.Should().NotBeNull();

        row!.TotalUsers.Should().BeGreaterThanOrEqualTo(2, "at least the two seeded users exist by this day");
        row.TotalStories.Should().Be(2, "only S1 and S2 are published, visible and live by the day's end");
        row.TotalWords.Should().Be(800,
            "S1 (500) + S2 (300) — the Draft (1000), taken-down (2000) and published-later (4000) stories are excluded");

        row.NewUsers.Should().Be(1, "only user A was created inside the window");
        row.NewStories.Should().Be(1, "only S1 was published inside the window");
        row.NewChapters.Should().Be(1);
        row.NewWords.Should().Be(500);
        row.NewComments.Should().Be(1, "the before-window comment must be excluded by the day boundary");
        row.NewBlogPosts.Should().Be(1);
        row.NewGroups.Should().Be(1);
        row.NewFollows.Should().Be(1);
        row.NewRecommendationsWritten.Should().Be(1);
        row.NewRecommendationSuccesses.Should().Be(1);
        row.ReportsFiled.Should().Be(1, "only the today-filed report counts, not the today-resolved one");
        row.ReportsResolved.Should().Be(1, "only the today-resolved report counts, not the today-filed one");
        row.FavoritesAdded.Should().Be(1);
        row.ChaptersRead.Should().Be(1);
        row.StoryViews.Should().Be(42);
        row.ActiveUsers.Should().Be(1, "only user A pinged last_active_utc inside the window");
    }

    [Fact]
    public async Task UpsertDayAsync_Recomputes_RatherThanAccumulates()
    {
        await UpsertAsync();
        (await LoadRowAsync())!.NewComments.Should().Be(1);

        // A second in-window comment lands after the first upsert...
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.ChapterComments.Add(new ChapterComment
            {
                ChapterId = _chapterId, UserId = _userAId, CommentText = "second", DatePosted = InDay,
            });
            await db.SaveChangesAsync();
        }

        await UpsertAsync();

        SiteDailyStat? row = await LoadRowAsync();
        row!.NewComments.Should().Be(2, "the upsert recomputes the true count — it does not add onto the old value");

        int rowCount = await CountRowsForDayAsync();
        rowCount.Should().Be(1, "ON CONFLICT (stat_date) DO UPDATE — same day never produces a second row");
    }

    // ── Publish-date sourcing (owner ruling, WU-StoryLifecycle) ────────────────────

    [Fact]
    public async Task UpsertDayAsync_PromotingANewerVersion_DoesNotReCountTheChapter()
    {
        // An OLD chapter (first published 10 days before the window) gets a new version written
        // today and promoted to primary. Before the owner ruling the aggregator keyed on the primary version's
        // publish_date, so this counted as a "new chapter" today with the new version's words.
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            DateTime longAgo = Day.AddDays(-10).ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
            Chapter old = new()
            {
                StoryId = _storyS1Id, ChapterNumber = 2, Title = "Ch2", IsPublished = true,
                FirstPublishedDate = longAgo,
            };
            db.Chapters.Add(old);
            await db.SaveChangesAsync();
            ChapterContent promoted = new()
            {
                ChapterId = old.ChapterId, AuthorId = _userAId, ChapterText = "rewrite", SortOrder = 1,
                WordCount = 900, PublishDate = InDay,
            };
            db.ChapterContents.Add(promoted);
            await db.SaveChangesAsync();
            old.PrimaryContentId = promoted.ChapterContentId;
            await db.SaveChangesAsync();
        }

        await UpsertAsync();

        SiteDailyStat row = (await LoadRowAsync())!;
        row.NewChapters.Should().Be(1, "only Ch1 first went live inside the window");
        row.NewWords.Should().Be(500, "Ch2's promoted version is an update, never a publish event");
    }

    // ── active_users is written only for a measurable day (WU-SchemaHardening) ──────────

    [Fact]
    public async Task UpsertDayAsync_OlderDay_WritesNullActiveUsers_AndStillCountsTheRest()
    {
        // A gap-filled day three days back: last_active_utc only holds each user's latest ping, so the
        // day's activity cannot be reconstructed. Before the WU this stored a silent undercount (0 here,
        // although user A may well have been active that day) into an append-only table.
        DateOnly older = Day.AddDays(-2);

        await UpsertAsync(older);

        SiteDailyStat row = (await LoadRowAsync(older))!;
        row.ActiveUsers.Should().BeNull("an unmeasurable day is honest NULL (layer8-data-marts.md §site_daily_stats)");
        row.NewUsers.Should().Be(0, "new_users is NOT NULL and countable for any day");
    }

    [Fact]
    public async Task UpsertDayAsync_ReUpsertOfAnOlderDay_KeepsItsMeasuredActiveUsers()
    {
        // The day was measured while it was recent (7); a later gap-fill or dev-probe re-upsert of the
        // same, now-old day must not erase it with NULL.
        DateOnly older = Day.AddDays(-2);
        await UpsertAsync(older);
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.ExecuteSqlAsync($"UPDATE site_daily_stats SET active_users = 7 WHERE stat_date = {older}");
        }

        await UpsertAsync(older);

        (await LoadRowAsync(older))!.ActiveUsers.Should().Be(7);
    }

    // ── The backfill's days: one that fails, or whose reply is lost, stops no day after it ─────

    [Fact]
    public async Task UpsertDaysAsync_ADayWhoseReplyIsLost_CountsAsDone()
    {
        StoryDeletionTests.LostCommitAcknowledgement lostAck = new();
        await UpsertTwoDaysAsync(lostAck);

        lostAck.Commits.Should().Be(2, "one commit for each day, the first one's acknowledgement lost");
        (await LoadRowAsync(Day.AddDays(-1))).Should().NotBeNull();
        (await LoadRowAsync()).Should().NotBeNull();
    }

    [Fact]
    public async Task UpsertDaysAsync_ADayThatFails_IsReported_AndTheDayAfterItIsWritten()
    {
        InterleavingCommandInterceptor firstDayFails = new(ConnectionString, "INSERT INTO site_daily_stats",
            failWith: new InvalidOperationException("injected: the day fails"));
        await FluentActions.Awaiting(() => UpsertTwoDaysAsync(firstDayFails))
            .Should().ThrowAsync<AggregateException>().WithMessage("*the day fails*", "the worker still logs the failure");

        (await LoadRowAsync(Day.AddDays(-1))).Should().BeNull();
        (await LoadRowAsync())!.ActiveUsers.Should().Be(1, "yesterday's active users can be counted only that day");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────

    private async Task UpsertTwoDaysAsync(IInterceptor interceptor)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        (SiteDailyStatAggregator aggregator, ApplicationDbContext db) =
            InterleavingCommandInterceptor.CreateService<SiteDailyStatAggregator>(scope, ConnectionString, interceptor);
        await using (db) await aggregator.UpsertDaysAsync([Day.AddDays(-1), Day], _now);
    }

    private async Task UpsertAsync(DateOnly? day = null)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        SiteDailyStatAggregator aggregator = scope.ServiceProvider.GetRequiredService<SiteDailyStatAggregator>();
        await aggregator.UpsertDayAsync(day ?? Day, _now);
    }

    private async Task<SiteDailyStat?> LoadRowAsync(DateOnly? day = null)
    {
        DateOnly target = day ?? Day;
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.SiteDailyStats.SingleOrDefaultAsync(s => s.StatDate == target);
    }

    private async Task<int> CountRowsForDayAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.SiteDailyStats.CountAsync(s => s.StatDate == Day);
    }
}
