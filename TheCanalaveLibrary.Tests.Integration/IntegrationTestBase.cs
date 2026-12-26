using System.Data.Common;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Base class for all integration test classes in the "Postgres" collection.
/// Owns the per-test reset/seeding infrastructure — see testing.md
/// "Integration tests reset between every test (Respawn)."
///
/// <b>Lifecycle per test:</b>
/// <list type="number">
///   <item><description><see cref="InitializeAsync"/> (this base): resets DB rows via Respawn, then
///   resets the shared host's in-memory state (<see cref="ResetSharedHostState"/>). The host itself
///   (<see cref="Factory"/>) is built once collection-wide by <see cref="PostgresFixture"/> — never
///   per test.</description></item>
///   <item><description><see cref="InitializeAsync"/> (override in child): seeds the rows this test
///   needs (users, stories) via the helper methods below.</description></item>
///   <item><description>Test body runs.</description></item>
///   <item><description><see cref="DisposeAsync"/>: nothing to tear down — the shared host outlives
///   the test, and Respawn wipes application rows before the next test.</description></item>
/// </list>
///
/// <b>Override contract:</b> if a child class overrides <see cref="InitializeAsync"/>, it MUST
/// call <c>await base.InitializeAsync()</c> first so the reset is done before any seeding helper
/// is used.
/// </summary>
public abstract class IntegrationTestBase(PostgresFixture postgres) : IAsyncLifetime
{
    /// <summary>
    /// The collection-wide host, shared across every test (built once by <see cref="PostgresFixture"/>).
    /// Its DB is reset per test by Respawn; its in-memory state by <see cref="ResetSharedHostState"/>.
    /// </summary>
    protected TestAppFactory Factory => postgres.Factory;

    /// <summary>
    /// The Testcontainers connection string — for tests that build a context of their own (e.g. over
    /// an <see cref="InterleavingCommandInterceptor"/>) or open a raw <c>NpgsqlConnection</c>.
    /// </summary>
    protected string ConnectionString => postgres.ConnectionString;

    public virtual async Task InitializeAsync()
    {
        await postgres.ResetAsync();
        ResetSharedHostState();
    }

    public virtual Task DisposeAsync() => Task.CompletedTask;

    /// <summary>
    /// Restores the shared host's in-memory singleton state to its clean baseline before each test.
    /// Respawn (above) resets DB <i>rows</i>; this resets the process-memory state that would
    /// otherwise leak across tests on the shared host. <b>This is the COMPLETE set of stateful
    /// singletons in the host</b> (the real rate-limiter is swapped for a stateless fake; the import
    /// service and sprite probe are stateless) — if a new stateful singleton is ever registered in
    /// <c>Program.cs</c>, it MUST be reset here. See testing.md "Integration test host is shared
    /// collection-wide."
    /// </summary>
    private void ResetSharedHostState()
    {
        // Anonymous() == new() == the default a freshly-built host's FakeActiveUserContext would have.
        SetActiveUser(FakeActiveUserContext.Anonymous());
        Factory.Services.GetRequiredService<ViewCountBuffer>().Clear();
        Factory.Services.GetRequiredService<ReadingProgressBuffer>().Clear();
        Factory.Services.GetRequiredService<UserActivityBuffer>().Clear();
        // Tag hierarchy map (WU-ApplyFiltersPurity): a process-lifetime cache on a collection-shared
        // host outlives Respawn's row wipe. Most tests seed Tag rows directly via ApplicationDbContext,
        // never through ServerTagWriteService, so write-invalidation does not fire for them — without
        // this line a warm snapshot from an earlier test silently disables roll-up for every later one.
        Factory.Services.GetRequiredService<ServerTagHierarchyCache>().Invalidate();
        // Outbound email pipeline (WU-NotifEmail; WU-PrivateMessageEmail): the buffer holds items and
        // the recording transport holds messages, both on the shared host. Every notification-creating
        // test and every message send enqueues, so without this an email assertion would see the
        // previous test's traffic.
        Factory.Services.GetRequiredService<OutboundEmailBuffer>().Clear();
        Factory.Services.GetRequiredService<RecordingMailTransport>().Clear();
        // The account forms CanalaveSignInManager.RefreshSignInAsync has answered.
        ((MemoryCache)Factory.Services.GetRequiredService<IMemoryCache>()).Clear();
        Factory.Services.GetRequiredService<SavedClaims>().Clear();
    }

    // ── Seeding helpers ───────────────────────────────────────────────────────────

    /// <summary>
    /// Creates a new user via <see cref="UserManager{TUser}"/> and returns the new <c>UserId</c>.
    /// Each call produces a unique GUID-suffixed username/email so tests are independent of each other,
    /// even when the same <paramref name="name"/> label is passed. The label is for human-readable
    /// failure messages only; always use the returned <c>UserId</c> int, never the username string.
    /// Never query by username ("TestUser") or hardcode an id.
    /// </summary>
    protected async Task<int> SeedUserAsync(string? name = null, bool showMature = false)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        UserManager<User> userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();

        string suffix = Guid.NewGuid().ToString("N")[..8];
        User user = new()
        {
            // Always append a GUID suffix — even when a label is supplied — so that tests using
            // the same label (e.g. "NS-B") in the same test run never collide. The label is for
            // human readability in failure messages only; tests must use the returned UserId.
            UserName      = name != null ? $"{name}-{suffix}" : $"TestUser-{suffix}",
            Email         = $"test-{suffix}@test.invalid",
            EmailConfirmed = true,
            ShowMatureContent = showMature,
            ThemeId       = 1   // "Pokémon" default — seeded by EF HasData, survives Respawn
        };

        IdentityResult result = await userManager.CreateAsync(user, "Password123!");
        result.Succeeded.Should().BeTrue(
            $"SeedUserAsync: {string.Join("; ", result.Errors.Select(e => e.Description))}");
        return user.Id;
    }

    /// <summary>
    /// Inserts the user's <c>UserStat</c> row, optionally pre-setting counters through
    /// <paramref name="configure"/>. <see cref="SeedUserAsync"/> creates none, and no production
    /// path creates one at registration (<c>UserStatRecalculator</c> is the real first populator),
    /// so every counter producer, an <c>ExecuteUpdateAsync</c>, is a <b>silent no-op</b> without it.
    /// Call it before exercising any counter-touching path. Hoisted from nine private copies by
    /// WU-TrackerFixes (2026-10-13).
    /// </summary>
    protected async Task SeedUserStatAsync(int userId, Action<UserStat>? configure = null)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        UserStat stat = new() { UserId = userId };
        configure?.Invoke(stat);
        db.UserStats.Add(stat);
        await db.SaveChangesAsync();
    }

    protected async Task SetProfileVisibilityAsync(int userId, ProfileVisibility visibility)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        User user = await db.Users.FirstAsync(u => u.Id == userId);
        user.PrivacySettings.ProfileVisibility = visibility;
        await db.SaveChangesAsync();
    }

    protected async Task SetAllowProfileCommentsAsync(int userId, SocialInteractionPermission permission)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        User user = await db.Users.FirstAsync(u => u.Id == userId);
        user.PrivacySettings.AllowProfileComments = permission;
        await db.SaveChangesAsync();
    }

    protected async Task SetAccountStatusAsync(int userId, AccountStatusEnum status, DateTime? suspendedUntilUtc = null)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Users.Where(u => u.Id == userId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.AccountStatus, status)
                .SetProperty(u => u.SuspendedUntilUtc, suspendedUntilUtc));
    }

    protected async Task SeedFollowAsync(int followerId, int followedId, bool receiveAlerts = true)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.FollowedUsers.Add(new FollowedUser
        {
            UserId = followerId, FollowedUserId = followedId,
            DateFollowed = DateTime.UtcNow, ReceiveAlerts = receiveAlerts
        });
        await db.SaveChangesAsync();
    }

    /// <summary>Inserts the <c>Vouch</c> row of one user vouching for another, with no vouch text.</summary>
    protected async Task SeedVouchAsync(int vouchingUserId, int vouchedUserId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Vouches.Add(new Vouch { VouchingUserId = vouchingUserId, VouchedUserId = vouchedUserId, DateVouched = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Inserts the user's <c>UserStoryInteraction</c> row favoriting the story: a public favorite, or
    /// a hidden one when <paramref name="hidden"/>.
    /// </summary>
    protected async Task FavoriteAsync(int userId, int storyId, bool hidden = false)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.UserStoryInteractions.Add(new UserStoryInteraction
        {
            UserId = userId, StoryId = storyId, IsFavorite = !hidden, IsHiddenFavorite = hidden,
        });
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Rebuilds every discovery mart from the rows seeded so far. The hosted worker is removed by
    /// <see cref="TestAppFactory"/>, and the mart tables sit outside Respawn's reset, so a test that
    /// reads a mart rebuilds after its own seeding.
    /// </summary>
    protected async Task RebuildMartsAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<DiscoveryMartRebuilder>().RebuildAllAsync();
    }

    /// <summary>
    /// Seeds a reader's attribution the way the real producers leave it (owner ruling): the reader
    /// saved the story to Read It Later from the recommendation's card, so their USI row (the FK
    /// parent) has <c>IsReadItLater = true</c>, and the sources row names the recommendation.
    /// </summary>
    protected async Task SeedAttributionAsync(int userId, int storyId, int recId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        UserStoryInteraction? usi = await db.UserStoryInteractions
            .FirstOrDefaultAsync(u => u.UserId == userId && u.StoryId == storyId);
        if (usi is null)
            db.UserStoryInteractions.Add(new UserStoryInteraction { UserId = userId, StoryId = storyId, IsReadItLater = true });
        else
            usi.IsReadItLater = true;
        db.UserStoryRecommendationSources.Add(new UserStoryRecommendationSource
        {
            UserId = userId, StoryId = storyId, SourceRecommendationId = recId,
        });
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Inserts an Approved recommendation of <paramref name="storyId"/>, with its required detail row,
    /// and returns the new <c>RecommendationId</c>. A null <paramref name="recommenderId"/> is an
    /// anonymized recommendation.
    /// </summary>
    protected async Task<int> SeedRecommendationAsync(
        int? recommenderId, int storyId, bool isHiddenGem = false, bool isHighlightedByAuthor = false)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Recommendation rec = new()
        {
            StoryId = storyId,
            RecommenderId = recommenderId,
            StatusId = (short)RecommendationStatusEnum.Approved,
            IsHiddenGem = isHiddenGem,
            IsHighlightedByAuthor = isHighlightedByAuthor,
            DatePosted = DateTime.UtcNow,
            RecommendationDetail = new RecommendationDetail { Text = "<p>test rec</p>" },
        };
        db.Recommendations.Add(rec);
        await db.SaveChangesAsync();
        return rec.RecommendationId;
    }

    /// <summary>
    /// Inserts an Open report on the target with the first reason by id and returns the new
    /// <c>ReportId</c>. A direct row insert: no target counter moves and no submission check runs.
    /// </summary>
    protected async Task<long> SeedReportAsync(
        ReportedEntityType type, long entityId, int? reporterId, int? reportedUserId = null)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Report report = new()
        {
            ReportedEntityType = type,
            ReportedEntityId = entityId,
            ReportReasonId = await db.ReportReasons.OrderBy(r => r.ReportReasonId).Select(r => r.ReportReasonId).FirstAsync(),
            ReporterUserId = reporterId,
            ReportedUserId = reportedUserId,
            ReportStatusId = ReportStatusEnum.Open,
            DateReported = DateTime.UtcNow,
        };
        db.Reports.Add(report);
        await db.SaveChangesAsync();
        return report.ReportId;
    }

    /// <summary>
    /// Inserts a minimal story row and returns the new <c>StoryId</c>.
    /// <paramref name="authorId"/> is optional; pass the seeded user's id when a test needs
    /// author-owned story semantics (e.g. Hidden-Gem notification, highlight-ownership guard).
    /// </summary>
    protected async Task<int> SeedStoryAsync(
        int? authorId = null, Rating rating = Rating.E,
        StoryStatusEnum status = StoryStatusEnum.InProgress)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        string suffix = Guid.NewGuid().ToString("N")[..8];
        Story story = new()
        {
            AuthorId        = authorId,
            Rating          = rating,
            StoryStatusId   = status,
            // Models the owner ruling's invariant (WU-StoryLifecycle): only a published status carries a
            // publish stamp; NULL = never published.
            PublishedDate   = StoryLifecycle.IsPublished(status) ? DateTime.UtcNow : null,
            SubmittedDate   = status == StoryStatusEnum.PendingApproval ? DateTime.UtcNow : null,
            LastUpdatedDate = DateTime.UtcNow,
            StoryListing    = new StoryListing  { StoryTitle = $"Test Story {suffix}", ShortDescription = "test" },
            StoryDetail     = new StoryDetail   { LongDescription = "test", PostApprovalStatus = StoryStatusEnum.InProgress }
        };
        db.Stories.Add(story);
        await db.SaveChangesAsync();
        return story.StoryId;
    }

    /// <summary>The ways a published story becomes one that others can no longer open.</summary>
    public enum Hiding { None, Draft, PendingApproval, Rejected, TakenDown }

    protected async Task HideAsync(int storyId, Hiding hiding)
    {
        if (hiding == Hiding.None) return;
        using IServiceScope scope = Factory.Services.CreateScope();
        IQueryable<Story> story = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Stories.Where(s => s.StoryId == storyId);
        if (hiding == Hiding.TakenDown)
        {
            await story.ExecuteUpdateAsync(u => u
                .SetProperty(s => s.IsTakenDown, true).SetProperty(s => s.TakedownDate, DateTime.UtcNow));
            return;
        }
        StoryStatusEnum status = Enum.Parse<StoryStatusEnum>(hiding.ToString());
        await story.ExecuteUpdateAsync(u => u.SetProperty(s => s.StoryStatusId, status));
    }

    /// <summary>
    /// Inserts a bare chapter row (no <see cref="ChapterContent"/>) into <paramref name="storyId"/>
    /// and returns the new <c>ChapterId</c>. <paramref name="title"/> defaults to
    /// <c>Chapter {chapterNumber}</c>.
    /// </summary>
    protected async Task<int> SeedChapterAsync(
        int storyId, int chapterNumber = 1, bool isPublished = true, string? title = null)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Chapter chapter = new()
        {
            StoryId       = storyId,
            ChapterNumber = chapterNumber,
            Title         = title ?? $"Chapter {chapterNumber}",
            IsPublished   = isPublished,
            // ck_chapters_first_published_date: a published chapter carries its first-publish anchor.
            FirstPublishedDate = isPublished ? DateTime.UtcNow : null
        };
        db.Chapters.Add(chapter);
        await db.SaveChangesAsync();
        return chapter.ChapterId;
    }

    /// <summary>Inserts a published, E-rated profile blog post and returns its <c>BlogPostId</c>.</summary>
    protected async Task<int> SeedProfileBlogPostAsync(int authorId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        ProfileBlogPost post = new()
        {
            AuthorId = authorId, Title = "Profile post", Content = "<p>body</p>", Rating = Rating.E,
            IsPublished = true, DateCreated = DateTime.UtcNow, LastUpdatedDate = DateTime.UtcNow
        };
        db.ProfileBlogPosts.Add(post);
        await db.SaveChangesAsync();
        return post.BlogPostId;
    }

    /// <summary>Inserts a published, E-rated site announcement and returns its <c>BlogPostId</c>.</summary>
    protected async Task<int> SeedSiteBlogPostAsync(int authorId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        SiteBlogPost post = new()
        {
            AuthorId = authorId, Title = "Site news", Content = "<p>news</p>", Rating = Rating.E,
            IsPublished = true, DateCreated = DateTime.UtcNow, LastUpdatedDate = DateTime.UtcNow
        };
        db.SiteBlogPosts.Add(post);
        await db.SaveChangesAsync();
        return post.BlogPostId;
    }

    // ── HTTP helpers ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Reads a JSON body that may be null: ASP.NET writes an EMPTY 200 body for a null
    /// <c>Results.Json(...)</c>, which <c>ReadFromJsonAsync</c> throws on, so an empty or <c>null</c>
    /// body is <c>default</c>. Mirrors the internal <c>ClientHttpHelpers.ReadNullableFromJsonAsync</c>.
    /// </summary>
    protected static async Task<T?> ReadNullableAsync<T>(HttpResponseMessage response)
    {
        string raw = await response.Content.ReadAsStringAsync();
        return string.IsNullOrWhiteSpace(raw) || raw == "null"
            ? default
            : JsonSerializer.Deserialize<T>(raw, JsonSerializerOptions.Web);
    }

    // ── Raw-SQL helpers ───────────────────────────────────────────────────────────

    /// <summary>Runs one raw statement on its own autocommit connection, as a writer that skips the services would.</summary>
    protected async Task ExecuteAsync(string sql)
    {
        await using NpgsqlConnection conn = new(ConnectionString);
        await conn.OpenAsync();
        await using NpgsqlCommand cmd = new(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Asserts that <see cref="ExecuteAsync"/> of the statement is refused with this SQLSTATE by this constraint.</summary>
    protected async Task ExpectViolationAsync(string sql, string sqlState, string constraintName)
    {
        Func<Task> act = () => ExecuteAsync(sql);

        PostgresException ex = (await act.Should().ThrowAsync<PostgresException>()).Which;
        ex.SqlState.Should().Be(sqlState, sql);
        ex.ConstraintName.Should().Be(constraintName, sql);
    }

    /// <summary>
    /// A comment by <paramref name="commenterId"/>, posted while a delete runs, as the interleaved SQL of
    /// a test proving the delete's parent lock makes it wait (testing.md: proving a row lock makes a
    /// concurrent write wait): the <c>base_comments</c> row as <c>b</c>, then <paramref name="childInsert"/>,
    /// the child row selected <c>FROM b</c>. It gives up after a short <c>lock_timeout</c>, so the
    /// interceptor's call returns and the delete goes on; without the lock it lands.
    /// </summary>
    protected static string CommentPostedMidDeleteSql(int commenterId, string childInsert) => $$"""
        DO $$
        BEGIN
            PERFORM set_config('lock_timeout', '1s', true);
            WITH b AS (
                INSERT INTO base_comments (active_report_count, comment_text, is_taken_down, like_count, user_id)
                VALUES (0, 'posted mid-delete', false, 0, {{commenterId}})
                RETURNING comment_id)
            INSERT INTO {{childInsert}};
        EXCEPTION WHEN lock_not_available THEN
            NULL; -- the delete holds the parent, so the post waited
        END $$;
        """;

    /// <summary>Runs a <c>SELECT COUNT(*)::int AS "Value"</c> query in a fresh scope and returns the count.</summary>
    protected async Task<int> CountAsync(FormattableString sql)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Database.SqlQuery<int>(sql).SingleAsync();
    }

    /// <summary>True while some backend waits on a lock (pg_locks is live, not MVCC).</summary>
    protected async Task<bool> AnyLockWaitAsync()
    {
        await using NpgsqlConnection probe = new(ConnectionString);
        await probe.OpenAsync();
        await using NpgsqlCommand command = new("SELECT EXISTS (SELECT 1 FROM pg_locks WHERE NOT granted)", probe);
        return (bool)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>
    /// Runs <paramref name="write"/> while the change <paramref name="sql"/> makes is still uncommitted on another
    /// connection, and commits it once the write waits on it: what the write read first is still the row as it was.
    /// <paramref name="then"/> runs on that connection between the two; a <c>NOWAIT</c> lock in it fails on a row the
    /// waiting write already holds, where the two would deadlock.
    /// </summary>
    protected async Task WhileUncommittedAsync(string sql, Func<Task> write, string then = "")
    {
        await using NpgsqlConnection other = new(ConnectionString);
        await other.OpenAsync();
        await using NpgsqlTransaction change = await other.BeginTransactionAsync();
        await using NpgsqlCommand command = new(sql, other, change);
        await command.ExecuteNonQueryAsync();

        Task writing = write();
        (await WaitUntilAsync(async () => writing.IsCompleted || await AnyLockWaitAsync())).Should().BeTrue();
        writing.IsCompleted.Should().BeFalse("the write waits for the change it met");
        if (then != "")
        {
            command.CommandText = then;
            await command.ExecuteNonQueryAsync();
        }
        await change.CommitAsync();
        await writing;
    }

    /// <summary>
    /// Runs <paramref name="meanwhile"/> while <paramref name="first"/>'s write is held just before its commit and
    /// <paramref name="second"/>, begun after it, has been stored or waits for it. Then both end.
    /// </summary>
    protected async Task WhileBeingStoredAsync<TService>(Func<TService, Task> first, Func<Task> second, Func<Task> meanwhile)
        where TService : notnull
    {
        Task next = null!;
        using IServiceScope scope = Factory.Services.CreateScope();
        (TService service, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<TService>(scope, ConnectionString, new BeforeTheCommit(async () =>
            {
                next = second();
                (await WaitUntilAsync(async () => next.IsCompleted || await AnyLockWaitAsync())).Should().BeTrue();
                await meanwhile();
            }));
        await using (writeDb)
            await first(service);
        await next;
    }

    private sealed class BeforeTheCommit(Func<Task> run) : DbTransactionInterceptor
    {
        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            await run();
            return result;
        }
    }

    /// <summary>Polls <paramref name="condition"/> every 50 ms for up to 10 s; false on timeout.</summary>
    protected static async Task<bool> WaitUntilAsync(Func<Task<bool>> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return true;
            await Task.Delay(50);
        }
        return false;
    }

    /// <summary>
    /// Swaps the <see cref="FakeActiveUserContext"/> singleton that the current factory's
    /// <see cref="IActiveUserContext"/> resolves to. Call before the service call under test.
    /// Use <see cref="FakeActiveUserContext.AuthenticatedUser"/> or <see cref="FakeActiveUserContext.Anonymous"/>
    /// to construct the value.
    /// </summary>
    protected void SetActiveUser(FakeActiveUserContext ctx)
    {
        FakeActiveUserContext fake = Factory.Services.GetRequiredService<FakeActiveUserContext>();
        fake.UserId                 = ctx.UserId;
        fake.IsAuthenticated        = ctx.IsAuthenticated;
        fake.ShowMatureContent      = ctx.ShowMatureContent;
        fake.Theme                  = ctx.Theme;
        fake.PrefersAnimatedSprites = ctx.PrefersAnimatedSprites;
        fake.IsModerator            = ctx.IsModerator;
        fake.IsAdmin                = ctx.IsAdmin;
        fake.IsVerifiedBot          = ctx.IsVerifiedBot;
        fake.AnonReveals.Clear();
        fake.AnonReveals.UnionWith(ctx.AnonReveals);
    }

    /// <summary>
    /// Convenience overload: sets the fake to authenticated as <paramref name="userId"/> with
    /// <c>ShowMatureContent = false</c>. Equivalent to
    /// <c>SetActiveUser(FakeActiveUserContext.AuthenticatedUser(userId, showMatureContent: false))</c>.
    /// </summary>
    protected void SetActiveUser(int userId)
    {
        FakeActiveUserContext fake = Factory.Services.GetRequiredService<FakeActiveUserContext>();
        fake.UserId            = userId;
        fake.IsAuthenticated   = true;
        fake.ShowMatureContent = false;
        fake.IsModerator       = false;
        fake.IsAdmin           = false;
    }
}
