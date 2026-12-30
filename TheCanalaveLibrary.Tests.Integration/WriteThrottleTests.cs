using System.Threading.RateLimiting;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// The service-layer write throttle exercised through the REAL production wiring — every other
/// integration test runs against the pass-through <see cref="FakeWriteRateLimitService"/>
/// (TestAppFactory default); this class re-registers the real
/// <see cref="ServerWriteRateLimitService"/> with a tightened, non-replenishing limits table and
/// proves the L2 write services actually consult it. See security.md §"Write Throttling".
/// </summary>
[Collection("Postgres")]
public sealed class WriteThrottleTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private const int TightLimit = 3;

    private WebApplicationFactory<Program> _throttledFactory = null!;
    private int _posterId;
    private int _wallOwnerId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _posterId = await SeedUserAsync("ThrottlePoster");
        _wallOwnerId = await SeedUserAsync("ThrottleWallOwner");

        _throttledFactory = Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IWriteRateLimitService>();
            services.AddSingleton<IWriteRateLimitService>(new ServerWriteRateLimitService(
                Enum.GetValues<WriteActionKind>().ToDictionary(
                    kind => kind,
                    _ => new TokenBucketRateLimiterOptions
                    {
                        TokenLimit = TightLimit,
                        TokensPerPeriod = 1,
                        ReplenishmentPeriod = TimeSpan.FromMinutes(10),
                        AutoReplenishment = false, // nothing refills mid-test — deterministic counts
                        QueueLimit = 0,
                    })));
        }));
    }

    public override Task DisposeAsync()
    {
        _throttledFactory.Dispose();
        return base.DisposeAsync();
    }

    /// <summary>The derived factory has its own DI container — set ITS fake, not the base one.</summary>
    private void SetThrottledActiveUser(int userId)
    {
        FakeActiveUserContext fake = _throttledFactory.Services.GetRequiredService<FakeActiveUserContext>();
        fake.UserId = userId;
        fake.IsAuthenticated = true;
    }

    [Fact]
    public async Task CommentPosts_ThrottleAtTheBucketLimit_ThroughTheRealServiceWiring()
    {
        SetThrottledActiveUser(_posterId);
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        ICommentWriteService comments = scope.ServiceProvider.GetRequiredService<ICommentWriteService>();

        for (int i = 0; i < TightLimit; i++)
        {
            await comments.PostUserProfileCommentAsync(
                new PostUserProfileCommentDto(_wallOwnerId, null, $"throttle test comment {i}"));
        }

        Func<Task> overLimit = () => comments.PostUserProfileCommentAsync(
            new PostUserProfileCommentDto(_wallOwnerId, null, "one past the bucket"));

        (await overLimit.Should().ThrowAsync<WriteRateLimitExceededException>())
            .Which.Kind.Should().Be(WriteActionKind.Comment);
    }

    [Fact]
    public async Task ImageUploads_ThrottleAtTheBucketLimit_ThroughTheStorageService()
    {
        SetThrottledActiveUser(_posterId);
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        IImageStorageService imageStorage = scope.ServiceProvider.GetRequiredService<IImageStorageService>();
        byte[] png = TestImages.Png(4, 4);

        for (int i = 0; i < TightLimit; i++)
        {
            using MemoryStream content = new(png);
            await imageStorage.SaveAsync(content, "image/png", ImageKind.ProfilePicture, _posterId);
        }

        using MemoryStream overLimitContent = new(png);
        Func<Task> overLimit = () =>
            imageStorage.SaveAsync(overLimitContent, "image/png", ImageKind.ProfilePicture, _posterId);

        (await overLimit.Should().ThrowAsync<WriteRateLimitExceededException>())
            .Which.Kind.Should().Be(WriteActionKind.ImageUpload);
    }

    [Fact]
    public async Task AnExhaustedBucket_NeverAffectsADifferentUser()
    {
        SetThrottledActiveUser(_posterId);
        using (IServiceScope scope = _throttledFactory.Services.CreateScope())
        {
            ICommentWriteService comments = scope.ServiceProvider.GetRequiredService<ICommentWriteService>();
            for (int i = 0; i < TightLimit; i++)
            {
                await comments.PostUserProfileCommentAsync(
                    new PostUserProfileCommentDto(_wallOwnerId, null, $"exhaust {i}"));
            }
        }

        // The wall owner comments back — a different user's bucket, untouched.
        SetThrottledActiveUser(_wallOwnerId);
        using IServiceScope replyScope = _throttledFactory.Services.CreateScope();
        ICommentWriteService replyService = replyScope.ServiceProvider.GetRequiredService<ICommentWriteService>();

        Func<Task> reply = () => replyService.PostUserProfileCommentAsync(
            new PostUserProfileCommentDto(_posterId, null, "different user, fresh bucket"));

        await reply.Should().NotThrowAsync();
    }

    [Fact]
    public async Task AnImport_SpendsOneCharge_HoweverManyChaptersItHolds()
    {
        int storyId = await SeedStoryAsync(_posterId);
        SetThrottledActiveUser(_posterId);
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        IChapterWriteService chapters = scope.ServiceProvider.GetRequiredService<IChapterWriteService>();
        ImportedChapterDraft[] drafts = [.. Enumerable.Repeat(new ImportedChapterDraft(null, "<p>Words.</p>", 1, []), TightLimit * 2)];
        Task<int> import() => chapters.CreateImportedChaptersAsync(new ImportChaptersDto(storyId, drafts));

        for (int i = 0; i < TightLimit; i++)
            (await import()).Should().Be(drafts.Length);

        (await FluentActions.Awaiting(import).Should().ThrowAsync<WriteRateLimitExceededException>())
            .Which.Kind.Should().Be(WriteActionKind.ContentCreate);
        (await chapters.GetChapterListAsync(storyId)).Should().HaveCount(TightLimit * drafts.Length, "the refused import stored nothing");
    }

    [Fact]
    public async Task ARefusedRequest_SpendsNothing_HoweverOftenItIsSent()
    {
        const string blank = "<p><br></p>";
        int storyId = await SeedStoryAsync(_posterId);
        int chapterId = await SeedChapterAsync(storyId);
        int postId = await SeedProfileBlogPostAsync(_posterId);
        StoryExternalLink link;
        using (IServiceScope seed = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Series.Add(new Series { AuthorId = _posterId, Name = "Taken", DateCreated = DateTime.UtcNow });
            db.CustomLists.Add(new CustomList { UserId = _posterId, ListName = "Taken", DateCreated = DateTime.UtcNow });
            db.Groups.Add(new Group { CreatorId = _wallOwnerId, GroupName = "Taken", DateCreated = DateTime.UtcNow });
            db.StoryArcs.Add(new StoryArc { StoryId = storyId, Title = "Taken", StartChapterNumber = 1, EndChapterNumber = 1 });
            db.UserExternalIdentities.AddRange(
                new UserExternalIdentity
                {
                    UserId = _posterId, ExternalPlatformId = 1, ProfileUrl = "https://archiveofourown.org/users/me", Handle = "me",
                    VerificationStatus = VerificationStatusEnum.Rejected, RejectionReason = "No code.",
                },
                new UserExternalIdentity
                {
                    UserId = _posterId, ExternalPlatformId = 2, ProfileUrl = "https://www.fanfiction.net/u/1", Handle = "me",
                    VerificationStatus = VerificationStatusEnum.Verified,
                });
            db.StoryExternalLinks.Add(link = new StoryExternalLink
            {
                StoryId = storyId, ExternalPlatformId = 2, Url = "https://www.fanfiction.net/s/1", DateAdded = DateTime.UtcNow,
                VerificationStatus = VerificationStatusEnum.Rejected, RejectionReason = "Another author.",
            });
            await db.SaveChangesAsync();
        }
        await SeedReportAsync(ReportedEntityType.User, _wallOwnerId, _posterId);
        int othersStoryId = await SeedStoryAsync(_wallOwnerId);
        await SeedRecommendationAsync(_posterId, othersStoryId);

        SetThrottledActiveUser(_posterId);
        _throttledFactory.Services.GetRequiredService<FakeActiveUserContext>().IsModerator = true; // the site's own post and poll
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        T get<T>() where T : notnull => scope.ServiceProvider.GetRequiredService<T>();
        IBlogPostWriteService posts = get<IBlogPostWriteService>();
        IPollWriteService polls = get<IPollWriteService>();
        IChapterWriteService chapters = get<IChapterWriteService>();
        ICustomListWriteService lists = get<ICustomListWriteService>();
        ICommentWriteService comments = get<ICommentWriteService>();
        IMessagingWriteService messages = get<IMessagingWriteService>();
        IReportSubmissionService reports = get<IReportSubmissionService>();
        IExternalVerificationWriteService verification = get<IExternalVerificationWriteService>();

        Dictionary<string, Func<Task>> refused = new()
        {
            ["a story without a title"] = () => get<IStoryWriteService>().CreateStoryAsync(new CreateStoryDTO()),
            ["a story with a tag that is gone"] = () => get<IStoryWriteService>().CreateStoryAsync(NewStory(int.MaxValue, int.MaxValue - 1)),
            ["a chapter without words"] = () => chapters.CreateChapterAsync(new CreateChapterDto { StoryId = storyId, ChapterText = blank }),
            ["a chapter rated above its story"] = () => chapters.CreateChapterAsync(
                new CreateChapterDto { StoryId = storyId, ChapterText = "<p>Words.</p>", Rating = Rating.M }),
            ["an import with a title too long"] = () => chapters.CreateImportedChaptersAsync(
                new ImportChaptersDto(storyId, [new ImportedChapterDraft(new string('x', 256), "<p>Words.</p>", 1, [])])),
            ["a version without words"] = () => chapters.AddAlternateVersionAsync(chapterId, new CreateChapterDto { ChapterText = blank }),
            ["an arc over another's chapters"] = () => get<IStoryArcWriteService>().CreateArcAsync(new CreateStoryArcDto(storyId, "New", 1, 1, [chapterId])),
            ["a series without a name"] = () => get<ISeriesWriteService>().CreateSeriesAsync(new CreateSeriesDto { Name = "" }),
            ["a series with a taken name"] = () => get<ISeriesWriteService>().CreateSeriesAsync(new CreateSeriesDto { Name = "Taken" }),
            ["a list without a name"] = () => lists.CreateListAsync("", isPublic: false),
            ["a list with a taken name"] = () => lists.CreateListAsync("taken", isPublic: false),
            ["a copy of a list that is gone"] = () => lists.CloneListAsync(int.MaxValue),
            ["a post without a title"] = () => posts.CreateProfileBlogPostAsync(new CreateProfileBlogPostDto { Content = "<p>Words.</p>" }),
            ["a post on another's story"] = () => posts.CreateProfileBlogPostAsync(
                new CreateProfileBlogPostDto { Title = "Post", Content = "<p>Words.</p>", StoryId = int.MaxValue }),
            ["a group's post without words"] = () => posts.CreateGroupBlogPostAsync(new CreateGroupBlogPostDto { Title = "Post", Content = blank }),
            ["an announcement without a title"] = () => posts.CreateSiteBlogPostAsync(new CreateSiteBlogPostDto { Content = "<p>Words.</p>" }),
            ["a blank poll of the site"] = () => polls.CreateSitePollAsync(new PollEditDto()),
            ["a blank poll"] = () => polls.CreateBlogPostPollAsync(postId, new PollEditDto()),
            ["a poll that closed before it opened"] = () => polls.CreateBlogPostPollAsync(postId, new PollEditDto
            {
                PollName = "Poll", DateClosed = DateTime.UtcNow.AddDays(-1), Options = [new(null, "Turtwig"), new(null, "Piplup")],
            }),
            ["a group without a name"] = () => get<IGroupWriteService>().CreateGroupAsync(new CreateGroupDto { GroupName = "" }),
            ["a group with a taken name"] = () => get<IGroupWriteService>().CreateGroupAsync(new CreateGroupDto { GroupName = "Taken" }),
            ["a recommendation of one's own story"] = () => get<IRecommendationWriteService>().SubmitAsync(new RecommendationSubmitDto(storyId, "<p>Read it.</p>")),
            ["a second recommendation of one story"] = () => get<IRecommendationWriteService>().SubmitAsync(
                new RecommendationSubmitDto(othersStoryId, $"<p>{new string('x', RecommendationConstants.MinLength)}</p>")),

            ["a blank comment on a chapter"] = () => comments.PostChapterCommentAsync(new PostChapterCommentDto { ChapterId = chapterId, CommentText = blank }),
            ["a blank comment on a post"] = () => comments.PostBlogPostCommentAsync(new PostBlogPostCommentDto { BlogPostId = postId, CommentText = blank }),
            ["a blank comment in a group"] = () => comments.PostGroupCommentAsync(new PostGroupCommentDto { GroupId = 1, CommentText = blank }),
            ["a blank comment on a profile"] = () => comments.PostUserProfileCommentAsync(new PostUserProfileCommentDto(_wallOwnerId, null, blank)),

            ["a message without a subject"] = () => messages.StartConversationAsync(new StartConversationDto(_wallOwnerId, "", "<p>Hello.</p>")),
            ["a blank reply"] = () => messages.SendMessageAsync(1, blank),
            ["a reply to a conversation that is gone"] = () => messages.SendMessageAsync(int.MaxValue, "<p>Hello.</p>"),

            ["a report without a reason"] = () => reports.SubmitReportAsync(new SubmitReportRequest(ReportedEntityType.Story, storyId, 0, null)),
            ["a second report of one member"] = () => reports.SubmitReportAsync(new SubmitReportRequest(ReportedEntityType.User, _wallOwnerId, 1, null)),

            ["an account without an address"] = () => verification.SubmitAccountForVerificationAsync(new AddExternalAccountRequest(1, "me", "me", null)),
            ["an account on another site"] = () => verification.SubmitAccountForVerificationAsync(
                new AddExternalAccountRequest(1, "https://example.com/me", "me", null)),
            ["an account without a handle"] = () => verification.SubmitAccountForVerificationAsync(
                new AddExternalAccountRequest(1, "https://archiveofourown.org/users/me", " ", null)),
            ["an account rejected since the page showed it"] = () => verification.SubmitAccountForVerificationAsync(
                new AddExternalAccountRequest(1, "https://archiveofourown.org/users/me", "me", null)),
            ["a link rejected since the page showed it"] = () => verification.RequestLinkVerificationAsync(link.StoryExternalLinkId, null),
        };

        foreach ((string what, Func<Task> send) in refused)
            for (int i = 0; i <= TightLimit; i++)
                (await send.Should().ThrowAsync<Exception>()).Where(
                    ex => ex is CanalaveValidationException || ex is KeyNotFoundException, $"{what} is refused each time for what it asks");
    }

    [Fact]
    public async Task AWriteThatStartsOver_IsChargedOnce()
    {
        int otherId = await SeedStoryAsync(_posterId);
        int settingId, genreId;
        using (IServiceScope seed = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Tag setting = new() { TagName = "Sinnoh", TagTypeId = TagTypeEnum.Setting };
            Tag genre = new() { TagName = "Adventure", TagTypeId = TagTypeEnum.Genre };
            db.Tags.AddRange(setting, genre);
            await db.SaveChangesAsync();
            (settingId, genreId) = (setting.TagId, genre.TagId);
        }
        SetThrottledActiveUser(_posterId);
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        ICustomListWriteService lists = scope.ServiceProvider.GetRequiredService<ICustomListWriteService>();

        // Another story takes the slug between this one's look for a free slug and its save.
        await WhileUncommittedAsync($"UPDATE story_details SET slug = 'made' WHERE story_id = {otherId}",
            () => scope.ServiceProvider.GetRequiredService<IStoryWriteService>().CreateStoryAsync(NewStory(settingId, genreId)));
        (await CountAsync<StoryDetail>(d => d.Slug == "made-2")).Should().Be(1, "the create started over");

        for (int i = 1; i < TightLimit; i++)
            await lists.CreateListAsync($"List {i}", isPublic: false);
        await lists.Awaiting(l => l.CreateListAsync("One past the bucket", isPublic: false))
            .Should().ThrowAsync<WriteRateLimitExceededException>();
    }

    private static CreateStoryDTO NewStory(int settingId, int genreId) => new()
    {
        Title = "Made", ShortDescription = "test", LongDescription = "test", Rating = Rating.E, PostApprovalStatus = StoryStatusEnum.InProgress,
        StoryTags =
        [
            new StoryTagDTO { TagId = settingId, TagTypeEnum = TagTypeEnum.Setting, Priority = TagPriority.Primary },
            new StoryTagDTO { TagId = genreId, TagTypeEnum = TagTypeEnum.Genre, Priority = TagPriority.Primary },
        ],
    };

    // ── An owner ruling's throttle half (WU-ThrottleCoverage, 2026-10-13) ────────────────────────
    // ContentCreate now reaches custom lists (create + clone), series and arcs; the three new kinds
    // (Vote, RepeatRequest, Reveal) each have a real call site. Each test gets a fresh limiter
    // (InitializeAsync builds a new factory), so the counts are natural.

    [Fact]
    public async Task CustomListCreates_ThrottleUnderContentCreate()
    {
        SetThrottledActiveUser(_posterId);
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        ICustomListWriteService lists = scope.ServiceProvider.GetRequiredService<ICustomListWriteService>();

        for (int i = 0; i < TightLimit; i++)
            await lists.CreateListAsync($"Throttle list {i}", isPublic: false);

        Func<Task> overLimit = () => lists.CreateListAsync("One past the bucket", isPublic: false);

        (await overLimit.Should().ThrowAsync<WriteRateLimitExceededException>())
            .Which.Kind.Should().Be(WriteActionKind.ContentCreate);
        (await CountAsync<CustomList>(l => l.UserId == _posterId)).Should().Be(TightLimit);
    }

    [Fact]
    public async Task CustomListClones_SpendTheSameContentCreateBucket()
    {
        SetThrottledActiveUser(_posterId);
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        ICustomListWriteService lists = scope.ServiceProvider.GetRequiredService<ICustomListWriteService>();

        int sourceId = await lists.CreateListAsync("Clone source", isPublic: false);
        await lists.CreateListAsync("Second list", isPublic: false);
        await lists.CloneListAsync(sourceId); // a clone is a list create (owner ruling)

        Func<Task> overLimit = () => lists.CreateListAsync("One past the bucket", isPublic: false);

        (await overLimit.Should().ThrowAsync<WriteRateLimitExceededException>())
            .Which.Kind.Should().Be(WriteActionKind.ContentCreate);
        (await lists.Awaiting(l => l.CloneListAsync(sourceId)).Should().ThrowAsync<WriteRateLimitExceededException>())
            .Which.Kind.Should().Be(WriteActionKind.ContentCreate);
    }

    [Fact]
    public async Task SeriesCreates_ThrottleUnderContentCreate()
    {
        SetThrottledActiveUser(_posterId);
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        ISeriesWriteService series = scope.ServiceProvider.GetRequiredService<ISeriesWriteService>();

        for (int i = 0; i < TightLimit; i++)
            await series.CreateSeriesAsync(new CreateSeriesDto { Name = $"Throttle series {i}" });

        Func<Task> overLimit = () => series.CreateSeriesAsync(new CreateSeriesDto { Name = "One past the bucket" });

        (await overLimit.Should().ThrowAsync<WriteRateLimitExceededException>())
            .Which.Kind.Should().Be(WriteActionKind.ContentCreate);
        (await CountAsync<Series>(s => s.AuthorId == _posterId)).Should().Be(TightLimit);
    }

    [Fact]
    public async Task StoryArcCreates_ThrottleUnderContentCreate()
    {
        int storyId = await SeedStoryAsync(authorId: _posterId);
        SetThrottledActiveUser(_posterId);
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        IStoryArcWriteService arcs = scope.ServiceProvider.GetRequiredService<IStoryArcWriteService>();

        // Arcs may run past the story's last chapter, so none are seeded.
        for (int n = 1; n <= TightLimit; n++)
            await arcs.CreateArcAsync(new CreateStoryArcDto(storyId, $"Arc {n}", n, n, []));

        Func<Task> overLimit = () => arcs.CreateArcAsync(
            new CreateStoryArcDto(storyId, "One past the bucket", TightLimit + 1, TightLimit + 1, []));

        (await overLimit.Should().ThrowAsync<WriteRateLimitExceededException>())
            .Which.Kind.Should().Be(WriteActionKind.ContentCreate);
        (await CountAsync<StoryArc>(a => a.StoryId == storyId)).Should().Be(TightLimit);
    }

    [Fact]
    public async Task AcknowledgmentRevokeRerequestCycle_ThrottlesUnderRepeatRequest()
    {
        // The vector a state guard ("one re-request per decline") would miss: revoke deletes the row, so
        // the next request is a fresh insert that notifies again with no trace of the repeat.
        int storyId = await SeedStoryAsync(authorId: _posterId);
        SetThrottledActiveUser(_posterId);
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        IStoryAcknowledgmentWriteService credits =
            scope.ServiceProvider.GetRequiredService<IStoryAcknowledgmentWriteService>();
        CreateStoryAcknowledgmentDto credit = new()
            { StoryId = storyId, AcknowledgedUserId = _wallOwnerId, AcknowledgmentRoleId = BetaReaderRoleId };

        for (int i = 0; i < TightLimit; i++)
        {
            await credits.RequestAcknowledgmentAsync(credit);
            await credits.RevokeAsync(storyId, _wallOwnerId, BetaReaderRoleId); // never throttled
        }

        Func<Task> overLimit = () => credits.RequestAcknowledgmentAsync(credit);

        (await overLimit.Should().ThrowAsync<WriteRateLimitExceededException>())
            .Which.Kind.Should().Be(WriteActionKind.RepeatRequest);
        (await CountAsync<StoryAcknowledgment>(a => a.StoryId == storyId)).Should().Be(0);
    }

    [Fact]
    public async Task AcknowledgmentRequests_ThatFailValidation_SpendNoToken()
    {
        int storyId = await SeedStoryAsync(authorId: _posterId);
        SetThrottledActiveUser(_posterId);
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        IStoryAcknowledgmentWriteService credits =
            scope.ServiceProvider.GetRequiredService<IStoryAcknowledgmentWriteService>();

        for (int i = 0; i < TightLimit + 2; i++)
        {
            Func<Task> selfCredit = () => credits.RequestAcknowledgmentAsync(new CreateStoryAcknowledgmentDto
                { StoryId = storyId, AcknowledgedUserId = _posterId, AcknowledgmentRoleId = BetaReaderRoleId });
            await selfCredit.Should().ThrowAsync<StoryAcknowledgmentValidationException>();
        }

        Func<Task> real = () => credits.RequestAcknowledgmentAsync(new CreateStoryAcknowledgmentDto
            { StoryId = storyId, AcknowledgedUserId = _wallOwnerId, AcknowledgmentRoleId = BetaReaderRoleId });

        await real.Should().NotThrowAsync("refused requests notified nobody, so they spent nothing");
    }

    [Fact]
    public async Task AThrottledReRequest_LeavesNoDirtyRowForTheScopesNextSave()
    {
        // A circuit keeps one write context for many calls. The throttle sits before the Declined row is
        // flipped back to Pending, and the WriteGate clears the context when the refused call ends; the next
        // successful save on the same scope must not write the flip, a re-request the bucket had refused.
        int storyId = await SeedStoryAsync(authorId: _posterId);
        int declinedRecipientId = await SeedUserAsync("ThrottleDecliner");
        int[] otherRecipients =
            [await SeedUserAsync("ThrottleR1"), await SeedUserAsync("ThrottleR2"), await SeedUserAsync("ThrottleR3")];
        using (IServiceScope seed = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.StoryAcknowledgments.Add(new StoryAcknowledgment
            {
                StoryId = storyId, AcknowledgedUserId = declinedRecipientId, AcknowledgmentRoleId = BetaReaderRoleId,
                StatusId = StoryAcknowledgmentStatus.Declined, DateAcknowledged = DateTime.UnixEpoch,
                DateResponded = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        SetThrottledActiveUser(_posterId);
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        IStoryAcknowledgmentWriteService credits =
            scope.ServiceProvider.GetRequiredService<IStoryAcknowledgmentWriteService>();
        foreach (int recipientId in otherRecipients)
        {
            await credits.RequestAcknowledgmentAsync(new CreateStoryAcknowledgmentDto
                { StoryId = storyId, AcknowledgedUserId = recipientId, AcknowledgmentRoleId = BetaReaderRoleId });
        }

        Func<Task> refused = () => credits.RequestAcknowledgmentAsync(new CreateStoryAcknowledgmentDto
        {
            StoryId = storyId, AcknowledgedUserId = declinedRecipientId, AcknowledgmentRoleId = BetaReaderRoleId,
            RefusedRequestDate = DateTime.UnixEpoch,
        });
        await refused.Should().ThrowAsync<WriteRateLimitExceededException>();

        // The scope's next save: an unthrottled revoke of one of the other credits.
        await credits.RevokeAsync(storyId, otherRecipients[0], BetaReaderRoleId);

        using IServiceScope check = Factory.Services.CreateScope();
        ApplicationDbContext fresh = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        StoryAcknowledgment declined = await fresh.StoryAcknowledgments.AsNoTracking().SingleAsync(a =>
            a.StoryId == storyId && a.AcknowledgedUserId == declinedRecipientId);
        declined.StatusId.Should().Be(StoryAcknowledgmentStatus.Declined);
    }

    [Fact]
    public async Task LineageRequests_ThrottleOnlyWhenNotifying()
    {
        int[] ownStories = new int[TightLimit + 2];
        for (int i = 0; i < ownStories.Length; i++)
            ownStories[i] = await SeedStoryAsync(authorId: _posterId);
        int othersStory = await SeedStoryAsync(authorId: _wallOwnerId); // InProgress, E — visible to the requester

        SetThrottledActiveUser(_posterId);
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        IStoryLineageWriteService lineage = scope.ServiceProvider.GetRequiredService<IStoryLineageWriteService>();

        // Self-owned links auto-approve and notify nobody: more of them than the bucket holds, all free.
        for (int i = 1; i < ownStories.Length; i++)
        {
            await lineage.RequestLineageAsync(new CreateStoryLineageDto
                { SourceStoryId = ownStories[0], TargetStoryId = ownStories[i], TypeId = InspiredByTypeId });
        }

        // Requests that notify the other author spend the bucket.
        for (int i = 0; i < TightLimit; i++)
        {
            await lineage.RequestLineageAsync(new CreateStoryLineageDto
                { SourceStoryId = ownStories[i], TargetStoryId = othersStory, TypeId = InspiredByTypeId });
        }

        Func<Task> overLimit = () => lineage.RequestLineageAsync(new CreateStoryLineageDto
            { SourceStoryId = ownStories[TightLimit], TargetStoryId = othersStory, TypeId = InspiredByTypeId });

        (await overLimit.Should().ThrowAsync<WriteRateLimitExceededException>())
            .Which.Kind.Should().Be(WriteActionKind.RepeatRequest);
        (await CountAsync<StoryLineage>(l => l.TargetStoryId == othersStory)).Should().Be(TightLimit);
    }

    [Fact]
    public async Task LineageRequests_ThatFailValidation_SpendNoToken()
    {
        // A refused request: a duplicate of a Pending link, the double-click case, or an unknown type.
        int[] ownStories = new int[TightLimit];
        for (int i = 0; i < ownStories.Length; i++)
            ownStories[i] = await SeedStoryAsync(authorId: _posterId);
        int othersStory = await SeedStoryAsync(authorId: _wallOwnerId);

        SetThrottledActiveUser(_posterId);
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        IStoryLineageWriteService lineage = scope.ServiceProvider.GetRequiredService<IStoryLineageWriteService>();
        CreateStoryLineageDto first = new()
            { SourceStoryId = ownStories[0], TargetStoryId = othersStory, TypeId = InspiredByTypeId };

        await lineage.RequestLineageAsync(first); // the one token spent before the loop

        for (int i = 0; i < TightLimit + 2; i++)
        {
            await lineage.Awaiting(l => l.RequestLineageAsync(first))
                .Should().ThrowAsync<StoryLineageValidationException>("a Pending link of this type already exists");
            await lineage.Awaiting(l => l.RequestLineageAsync(new CreateStoryLineageDto
                    { SourceStoryId = ownStories[1], TargetStoryId = othersStory, TypeId = 999 }))
                .Should().ThrowAsync<StoryLineageValidationException>("no such lineage type");
        }

        // The rest of the bucket is intact: every remaining notifying request lands.
        for (int i = 1; i < TightLimit; i++)
        {
            await lineage.RequestLineageAsync(new CreateStoryLineageDto
                { SourceStoryId = ownStories[i], TargetStoryId = othersStory, TypeId = InspiredByTypeId });
        }

        (await CountAsync<StoryLineage>(l => l.TargetStoryId == othersStory)).Should().Be(TightLimit);
    }

    [Fact]
    public async Task AThrottledLineageReRequest_LeavesNoDirtyRowForTheScopesNextSave()
    {
        // The acknowledgment test's lineage twin. The throttle sits before the Rejected row is flipped
        // back to Pending, and the WriteGate clears the context when the refused call ends; the scope's
        // next successful save must not write the flip, a re-request the bucket refused.
        int[] ownStories = new int[TightLimit + 2];
        for (int i = 0; i < ownStories.Length; i++)
            ownStories[i] = await SeedStoryAsync(authorId: _posterId);
        int othersStory = await SeedStoryAsync(authorId: _wallOwnerId);
        using (IServiceScope seed = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.StoryLineages.Add(new StoryLineage
            {
                SourceStoryId = ownStories[0], TargetStoryId = othersStory, RelationshipTypeId = InspiredByTypeId,
                StatusId = StoryLineageStatus.Rejected, DateCreated = DateTime.UnixEpoch,
            });
            await db.SaveChangesAsync();
        }

        SetThrottledActiveUser(_posterId);
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        IStoryLineageWriteService lineage = scope.ServiceProvider.GetRequiredService<IStoryLineageWriteService>();
        for (int i = 1; i <= TightLimit; i++)
        {
            await lineage.RequestLineageAsync(new CreateStoryLineageDto
                { SourceStoryId = ownStories[i], TargetStoryId = othersStory, TypeId = InspiredByTypeId });
        }

        Func<Task> refused = () => lineage.RequestLineageAsync(new CreateStoryLineageDto
        {
            SourceStoryId = ownStories[0], TargetStoryId = othersStory, TypeId = InspiredByTypeId,
            RefusedRequestDate = DateTime.UnixEpoch,
        });
        await refused.Should().ThrowAsync<WriteRateLimitExceededException>();

        // The scope's next save: a self-owned link, which auto-approves and is never charged.
        await lineage.RequestLineageAsync(new CreateStoryLineageDto
            { SourceStoryId = ownStories[0], TargetStoryId = ownStories[TightLimit + 1], TypeId = InspiredByTypeId });

        using IServiceScope check = Factory.Services.CreateScope();
        ApplicationDbContext fresh = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        StoryLineage rejected = await fresh.StoryLineages.AsNoTracking().SingleAsync(l =>
            l.SourceStoryId == ownStories[0] && l.TargetStoryId == othersStory && l.RelationshipTypeId == InspiredByTypeId);
        rejected.StatusId.Should().Be(StoryLineageStatus.Rejected);
    }

    [Fact]
    public async Task LineageRequests_ToAnAuthorlessTarget_SpendNothing()
    {
        // RepeatRequest guards a notification; a target story with no author (its account deleted)
        // has nobody to tell, so the request is free, like a self-owned one.
        int[] ownStories = new int[TightLimit + 2];
        for (int i = 0; i < ownStories.Length; i++)
            ownStories[i] = await SeedStoryAsync(authorId: _posterId);
        int authorlessStory = await SeedStoryAsync(); // InProgress, E, AuthorId null
        int othersStory = await SeedStoryAsync(authorId: _wallOwnerId);

        SetThrottledActiveUser(_posterId);
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        IStoryLineageWriteService lineage = scope.ServiceProvider.GetRequiredService<IStoryLineageWriteService>();

        foreach (int source in ownStories)
        {
            await lineage.RequestLineageAsync(new CreateStoryLineageDto
                { SourceStoryId = source, TargetStoryId = authorlessStory, TypeId = InspiredByTypeId });
        }

        // The whole bucket is still there for requests that do notify.
        for (int i = 0; i < TightLimit; i++)
        {
            await lineage.RequestLineageAsync(new CreateStoryLineageDto
                { SourceStoryId = ownStories[i], TargetStoryId = othersStory, TypeId = InspiredByTypeId });
        }

        Func<Task> overLimit = () => lineage.RequestLineageAsync(new CreateStoryLineageDto
            { SourceStoryId = ownStories[TightLimit], TargetStoryId = othersStory, TypeId = InspiredByTypeId });

        (await overLimit.Should().ThrowAsync<WriteRateLimitExceededException>())
            .Which.Kind.Should().Be(WriteActionKind.RepeatRequest);
        (await CountAsync<StoryLineage>(l => l.TargetStoryId == authorlessStory)).Should().Be(ownStories.Length);
    }

    [Fact]
    public async Task PollVotes_ThrottleUnderVote_RetractionsIncluded()
    {
        int moderatorId = await SeedUserAsync("ThrottleModerator");
        FakeActiveUserContext fake = _throttledFactory.Services.GetRequiredService<FakeActiveUserContext>();
        fake.UserId = moderatorId;
        fake.IsAuthenticated = true;
        fake.IsModerator = true;
        int pollId;
        int[] optionIds;
        using (IServiceScope modScope = _throttledFactory.Services.CreateScope())
        {
            IPollWriteService polls = modScope.ServiceProvider.GetRequiredService<IPollWriteService>();
            pollId = await polls.CreateSitePollAsync(new PollEditDto
            {
                PollName = "Throttle poll",
                AllowMultiple = false,
                ResultsVisibility = PollResultsVisibility.Always,
                AnonymityMode = PollAnonymityMode.Anonymous,
                DateOpened = DateTime.UtcNow.AddMinutes(-5),
                Options = [new PollOptionEditDto(null, "Turtwig"), new PollOptionEditDto(null, "Piplup")],
            });
            ApplicationDbContext db = modScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            optionIds = await db.PollOptions.Where(o => o.PollId == pollId)
                .OrderBy(o => o.PollOptionId).Select(o => o.PollOptionId).ToArrayAsync();
        }

        fake.IsModerator = false;
        SetThrottledActiveUser(_posterId);
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        IPollWriteService voter = scope.ServiceProvider.GetRequiredService<IPollWriteService>();

        await voter.VoteAsync(pollId, [optionIds[0]], voteAnonymously: false, PollAnonymityMode.Anonymous); // vote
        await voter.VoteAsync(pollId, [optionIds[1]], voteAnonymously: false, PollAnonymityMode.Anonymous); // change
        await voter.VoteAsync(pollId, [], voteAnonymously: false, PollAnonymityMode.Anonymous);             // retraction — one method, one token

        Func<Task> overLimit = () => voter.VoteAsync(pollId, [optionIds[0]], voteAnonymously: false, PollAnonymityMode.Anonymous);

        (await overLimit.Should().ThrowAsync<WriteRateLimitExceededException>())
            .Which.Kind.Should().Be(WriteActionKind.Vote);
        (await CountAsync<PollVote>(v => v.PollId == pollId)).Should().Be(0);
    }

    [Fact]
    public async Task Reveals_ThrottleUnderReveal_AndSkipUndefinedOrMissingTargets()
    {
        int[] stories = [await SeedStoryAsync(rating: Rating.M), await SeedStoryAsync(rating: Rating.M),
                         await SeedStoryAsync(rating: Rating.M)];
        SetThrottledActiveUser(_posterId); // mature off: the reveal is what admits these
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        ContentRevealRecorder recorder = scope.ServiceProvider.GetRequiredService<ContentRevealRecorder>();

        // An undefined type is dropped before the bucket: more of them than it holds, all free.
        for (int i = 0; i < TightLimit + 2; i++)
            await recorder.RecordAsync((RevealedEntityType)99, stories[0]);

        await recorder.RecordAsync(RevealedEntityType.Story, int.MaxValue); // missing: a token, no row
        await recorder.RecordAsync(RevealedEntityType.Story, stories[0]);
        await recorder.RecordAsync(RevealedEntityType.Story, stories[1]);

        Func<Task> overLimit = () => recorder.RecordAsync(RevealedEntityType.Story, stories[2]);

        (await overLimit.Should().ThrowAsync<WriteRateLimitExceededException>())
            .Which.Kind.Should().Be(WriteActionKind.Reveal);

        using IServiceScope check = Factory.Services.CreateScope();
        ApplicationDbContext db = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        List<(RevealedEntityType, int)> rows = (await db.UserContentReveals.AsNoTracking()
                .Where(r => r.UserId == _posterId).ToListAsync())
            .Select(r => (r.EntityType, r.EntityId)).ToList();
        rows.Should().BeEquivalentTo(new[] { (RevealedEntityType.Story, stories[0]), (RevealedEntityType.Story, stories[1]) });
    }

    [Fact]
    public async Task Reveals_MapEachTypeToItsOwnTable_AGroupPostIsNoProfilePost()
    {
        // The recorder mirrors GetMyRevealsAsync's type → set mapping: a BlogPost reveal names a PROFILE
        // post (a group post reveals its group), so a BlogPost reveal of a group post's id records nothing.
        int groupId, groupPostId, profilePostId;
        using (IServiceScope seed = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Group group = new()
            {
                CreatorId = _wallOwnerId, GroupName = $"Throttle group {Guid.NewGuid():N}", AudienceRating = Rating.M,
                MaxContentRating = Rating.M, DateCreated = DateTime.UtcNow,
            };
            db.Groups.Add(group);
            await db.SaveChangesAsync();
            GroupBlogPost groupPost = new()
            {
                GroupId = group.GroupId, AuthorId = _wallOwnerId, Title = "Group post", Content = "<p>x</p>",
                Rating = Rating.M, IsPublished = true, DateCreated = DateTime.UtcNow, LastUpdatedDate = DateTime.UtcNow,
            };
            ProfileBlogPost profilePost = new()
            {
                AuthorId = _wallOwnerId, Title = "Profile post", Content = "<p>x</p>",
                Rating = Rating.M, IsPublished = true, DateCreated = DateTime.UtcNow, LastUpdatedDate = DateTime.UtcNow,
            };
            db.Set<GroupBlogPost>().Add(groupPost);
            db.ProfileBlogPosts.Add(profilePost);
            await db.SaveChangesAsync();
            (groupId, groupPostId, profilePostId) = (group.GroupId, groupPost.BlogPostId, profilePost.BlogPostId);
        }

        SetThrottledActiveUser(_posterId);
        using IServiceScope scope = _throttledFactory.Services.CreateScope();
        ContentRevealRecorder recorder = scope.ServiceProvider.GetRequiredService<ContentRevealRecorder>();
        await recorder.RecordAsync(RevealedEntityType.BlogPost, groupPostId);
        await recorder.RecordAsync(RevealedEntityType.BlogPost, profilePostId);
        await recorder.RecordAsync(RevealedEntityType.Group, groupId);

        using IServiceScope check = Factory.Services.CreateScope();
        ApplicationDbContext fresh = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        List<(RevealedEntityType, int)> rows = (await fresh.UserContentReveals.AsNoTracking()
                .Where(r => r.UserId == _posterId).ToListAsync())
            .Select(r => (r.EntityType, r.EntityId)).ToList();
        rows.Should().BeEquivalentTo(new[] { (RevealedEntityType.BlogPost, profilePostId), (RevealedEntityType.Group, groupId) });
    }

    private const short BetaReaderRoleId = 1;  // HasData-seeded acknowledgment role; survives Respawn
    private const short InspiredByTypeId = 1;  // HasData-seeded lineage type; survives Respawn

    private async Task<int> CountAsync<T>(System.Linq.Expressions.Expression<Func<T, bool>> predicate) where T : class
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Set<T>().CountAsync(predicate);
    }
}
