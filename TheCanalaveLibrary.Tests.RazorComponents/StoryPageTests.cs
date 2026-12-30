using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="StoryPage"/> (WU25; retargeted from the former StoryDesktop
/// composite 2026-07-18, WU-ResponsiveMerge — the page now owns its markup and loads story +
/// supplementary data itself). Covers the §5.28 layout: title, metadata row (author link vs.
/// plain text, status/rating badges via StoryDisplayFormat, word count, tags), cover art,
/// long description via RichTextView, chapter list via ChapterList, author-only Edit Story
/// link (auth-claim driven), and RecommendationSection composition.
///
/// <b>Not tested here:</b> visual/Tailwind layout (human sign-off); the cover art @onerror path
/// (bUnit does not fire browser img events); the view-ping JS registration (loose JSInterop).
/// Tier: RazorComponents (bUnit, no host or DB).
/// </summary>
public class StoryPageTests : BunitContext
{
    private readonly FakeRecommendationWriteService _fakeRecommendations = new();
    private readonly FakeUserStoryInteractionWriteService _fakeInteractions = new();
    private readonly FakeRelatedStoriesStoryReadService _storyReadService = new();
    private readonly FakeChapterReadService _chapterReadService = new();
    private readonly BunitAuthorizationContext _auth;

    public StoryPageTests()
    {
        // Page injections: story details (IStoryReadService), chapter list + watermark
        // (IChapterReadService), per-viewer USI state (IUserStoryInteractionReadService),
        // series/lineage/arcs supplementary reads, view-ping write.
        Services.AddScoped<IStoryReadService>(_ => _storyReadService);
        Services.AddScoped<IChapterReadService>(_ => _chapterReadService);
        Services.AddScoped<IUserStoryInteractionReadService>(_ => new FakeRelatedStoriesInteractionReadService());
        Services.AddScoped<ISeriesReadService>(_ => new FakeSeriesReadService());
        Services.AddScoped<IStoryLineageReadService>(_ => new FakeStoryLineageReadService());
        Services.AddScoped<IStoryAcknowledgmentReadService>(_ => new FakeStoryAcknowledgmentReadService());
        Services.AddScoped<IStoryArcReadService>(_ => new FakeStoryArcReadService());
        Services.AddScoped<IViewCountWriteService>(_ => new FakeViewCountWriteService());
        // SocialMetaTags (inside the page) injects IPublicUrlProvider (pure Core class).
        Services.AddScoped<IPublicUrlProvider>(_ => new PublicUrlProvider("https://test.local"));
        // RecommendationSection injects IRecommendationWriteService.
        Services.AddScoped<IRecommendationWriteService>(_ => _fakeRecommendations);
        // UserStoryInteractionPanel (authenticated renders) injects the USI write service.
        Services.AddScoped<IUserStoryInteractionWriteService>(_ => _fakeInteractions);
        // TagChip injects ISpriteReadService.
        Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService("/sprites/themes"));
        // ChapterList (WU45) injects the manual read-mark write service.
        Services.AddSingleton<IChapterReadMarkWriteService>(new FakeChapterReadMarkWriteService());
        // RelatedStoriesSection injects these; left at empty defaults so the section
        // renders nothing (BothEmpty) — see RelatedStoriesSectionTests for its own coverage.
        Services.AddScoped<ICoOccurrenceReadService>(_ => new FakeCoOccurrenceReadService());
        Services.AddScoped<IDiscoveryDefaultsReadService>(_ => new FakeDiscoveryDefaultsReadService());
        // The page and its RecommendationSection each host a ReportDialog.
        Services.AddScoped<IReportSubmissionService>(_ => new FakeReportSubmissionService());
        // RichTextView and the view-ping registration use JS interop.
        JSInterop.Mode = JSRuntimeMode.Loose;
        // Supplies the Task<AuthenticationState> cascade the page awaits (anonymous by default;
        // author tests add a NameIdentifier claim matching the story's AuthorId).
        _auth = this.AddAuthorization();
        // Start with an empty recommendation list unless a test overrides this.
        _fakeRecommendations.SetGetForStoryResult([]);
    }

    // ── Factory helpers ───────────────────────────────────────────────────────────

    private static StoryDetailsDTO MakeStory(
        int storyId = 1,
        string title = "A Great Fanfic",
        int? authorId = 42,
        string? authorName = "Famous Author",
        string? coverArtRelativeUrl = null,
        string? longDescription = null,
        int wordCount = 12_000,
        StoryStatusEnum status = StoryStatusEnum.InProgress,
        Rating rating = Rating.T,
        IReadOnlyList<TagChipDto>? tags = null) =>
        new()
        {
            StoryId = storyId,
            StoryTitle = title,
            AuthorId = authorId,
            AuthorName = authorName,
            CoverArtRelativeUrl = coverArtRelativeUrl,
            LongDescription = longDescription,
            WordCount = wordCount,
            PublishDate = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc),
            LastUpdatedDate = new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc),
            Status = status,
            Rating = rating,
            Tags = tags ?? []
        };

    private static TagChipDto MakeTag(int id = 10, string name = "Adventure", TagTypeEnum type = TagTypeEnum.Genre) =>
        new() { TagId = id, TagName = name, TagTypeId = type };

    private static ChapterListEntryDto MakeChapter(int num = 1, string title = "Chapter One") =>
        new(ChapterId: 100 + num, num, title, 3_000, IsPublished: true, PublishDate: null,
            IsRead: false, ReadProgress: 0f, AlternateVersions: []);

    /// <summary>Renders the page for the given story (the page loads it via the fake reads).</summary>
    private IRenderedComponent<StoryPage> RenderPage(
        StoryDetailsDTO story,
        IReadOnlyList<ChapterListEntryDto>? chapters = null)
    {
        _storyReadService.StoryDetails = story;
        _chapterReadService.ChapterList = chapters ?? [];
        return Render<StoryPage>(p => p.Add(c => c.StoryId, story.StoryId));
    }

    // ── What the author wrote of a character or a tag ─────────────────────────────

    [Fact]
    public void ANoteOnACharacterOrATag_OpensFromItsName_AndANameWithoutOneOpensNothing()
    {
        TagChipDto cynthia = MakeTag(1, "Cynthia", TagTypeEnum.Character), bulbasaur = MakeTag(2, "Bulbasaur", TagTypeEnum.Character),
            lucas = MakeTag(3, "Lucas", TagTypeEnum.Character), warning = MakeTag(4, "Violence", TagTypeEnum.ContentWarning),
            region = MakeTag(5, "Original Setting", TagTypeEnum.Setting);
        cynthia.Nuance = "Quieter than usual."; // a character's note rides its chip too, and is told once
        warning.Nuance = "Chapter 3 only.";
        region.CustomName = "Aethon";
        StoryDetailsDTO story = MakeStory(tags: [MakeTag(), warning, region, cynthia, bulbasaur, lucas]);
        story.Characters =
        [
            new(cynthia, TagPriority.Primary, IsOc: false, CustomName: null, cynthia.Nuance),
            new(bulbasaur, TagPriority.Primary, IsOc: true, CustomName: "Saura", Nuance: null),
            new(lucas, TagPriority.Primary, IsOc: false, CustomName: null, Nuance: null),
        ];

        IRenderedComponent<StoryPage> cut = RenderPage(story);

        cut.FindAll("details:has(> summary[title])").Select(d => (
                d.QuerySelector("summary span span")!.TextContent, d.QuerySelector("p")!.TextContent))
            .Should().Equal(("Cynthia", "Quieter than usual."), ("Violence", "Chapter 3 only."));
        foreach (string named in new[] { "(Bulbasaur OC)", "(Original Setting)" })
            cut.FindAll("span").Should().Contain(s => s.TextContent.Trim() == named && s.Closest("details") == null);
    }

    // ── Publish date (owner ruling: NULL = never published on this site) ─────────────────────

    [Fact]
    public void StoryPage_PublishedStory_RendersItsPublishDate()
    {
        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory());

        cut.Markup.Should().Contain("Published Jan 15, 2025");
    }

    [Fact]
    public void StoryPage_NeverPublishedStory_RendersNotYetPublished()
    {
        // Only the author can load a never-published story; the page must not invent a date for it.
        StoryDetailsDTO draft = MakeStory(status: StoryStatusEnum.Draft);
        draft.PublishDate = null;

        IRenderedComponent<StoryPage> cut = RenderPage(draft);

        cut.Markup.Should().Contain("Not yet published");
        cut.Markup.Should().NotContain("Published Jan");
    }

    // ── Title ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void StoryPage_Title_RendersInH1()
    {
        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(title: "The Dragon's Oath"));

        cut.Find("h1").TextContent.Trim().Should().Be("The Dragon's Oath");
    }

    // ── Author byline ────────────────────────────────────────────────────────────

    [Fact]
    public void StoryPage_AuthorWithId_RendersAuthorLink()
    {
        IRenderedComponent<StoryPage> cut = RenderPage(
            MakeStory(authorId: 99, authorName: "PokéWriter"));

        cut.Find("a[href='/user/99']").TextContent.Should().Contain("PokéWriter");
    }

    [Fact]
    public void StoryPage_AuthorWithNullId_RendersPlainTextNoLink()
    {
        IRenderedComponent<StoryPage> cut = RenderPage(
            MakeStory(authorId: null, authorName: "Anonymous"));

        cut.FindAll("a[href^='/user/']").Should().BeEmpty(
            "deleted/anonymous author has no profile link");
        cut.Markup.Should().Contain("Anonymous",
            "author name still appears as plain text");
    }

    // ── Author-only Edit Story link ───────────────────────────────────────────────

    [Fact]
    public void StoryPage_ViewerIsAuthor_RendersEditStoryLink()
    {
        _auth.SignInAs(42); // matches MakeStory's default AuthorId

        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(storyId: 5, authorId: 42));

        cut.Find("a[href='/story/5/edit']").TextContent.Should().Contain("Edit",
            "author must see the Edit Story link");
    }

    // ── Report story (what the report names is in GoneSubjectTests) ───────────────

    [Theory]
    [InlineData(7, true)]
    [InlineData(42, false)] // the author
    [InlineData(null, false)] // the report endpoint requires auth
    public void StoryPage_ReportStory_IsOfferedToASignedInReader_ButNotToTheAuthor(int? viewer, bool offered)
    {
        if (viewer is int id) _auth.SignInAs(id);

        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(authorId: 42));

        cut.FindAll("button").Any(b => b.TextContent.Trim() == "Report story").Should().Be(offered);
    }

    // ── Status + rating badges ────────────────────────────────────────────────────

    [Theory]
    [InlineData(StoryStatusEnum.InProgress, "In Progress")]
    [InlineData(StoryStatusEnum.Completed, "Complete")]
    [InlineData(StoryStatusEnum.OnHiatus, "On Hiatus")]
    [InlineData(StoryStatusEnum.Cancelled, "Cancelled")]
    public void StoryPage_StatusBadge_ShowsExpectedLabel(StoryStatusEnum status, string expected)
    {
        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(status: status));

        cut.Markup.Should().Contain(expected, $"status {status} should display as '{expected}'");
    }

    [Theory]
    [InlineData(Rating.E, "Everyone")]
    [InlineData(Rating.T, "Teen")]
    [InlineData(Rating.M, "Mature")]
    public void StoryPage_RatingBadge_ShowsExpectedLabel(Rating rating, string expected)
    {
        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(rating: rating));

        cut.Markup.Should().Contain(expected, $"rating {rating} should display as '{expected}'");
    }

    // ── Word count display ────────────────────────────────────────────────────────

    [Theory]
    [InlineData(750, "750 words")]
    [InlineData(5_000, "5K words")]
    [InlineData(2_000_000, "2.0M words")]
    public void StoryPage_WordCountDisplay_FormatsCorrectly(int wordCount, string expected)
    {
        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(wordCount: wordCount));

        cut.Markup.Should().Contain(expected);
    }

    // ── Tags ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void StoryPage_WithTags_RendersTagChips()
    {
        IReadOnlyList<TagChipDto> tags =
        [
            MakeTag(1, "Adventure"),
            MakeTag(2, "Mystery"),
        ];

        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(tags: tags));

        cut.Markup.Should().Contain("Adventure").And.Contain("Mystery");
        cut.FindAll("button[aria-label='Remove tag']").Should().BeEmpty(
            "read-only tag chips have no remove button");
    }

    // ── Cover art ────────────────────────────────────────────────────────────────

    [Fact]
    public void StoryPage_CoverUrlPresent_RendersImg()
    {
        IRenderedComponent<StoryPage> cut = RenderPage(
            MakeStory(coverArtRelativeUrl: "/images/covers/great-fanfic.webp"));

        cut.Find("img[src='/images/covers/great-fanfic.webp']").Should().NotBeNull();
    }

    // ── Long description via RichTextView ────────────────────────────────────────

    [Fact]
    public void StoryPage_LongDescriptionPresent_RendersContent()
    {
        IRenderedComponent<StoryPage> cut = RenderPage(
            MakeStory(longDescription: "<p>A gripping adventure across Sinnoh.</p>"));

        cut.Markup.Should().Contain("A gripping adventure across Sinnoh.",
            "long description HTML must be rendered inside RichTextView");
    }

    // ── Chapter list ──────────────────────────────────────────────────────────────

    [Fact]
    public void StoryPage_WithChapters_RendersChapterListSection()
    {
        IReadOnlyList<ChapterListEntryDto> chapters =
        [
            MakeChapter(1, "Introduction"),
            MakeChapter(2, "Rising Action"),
        ];

        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(storyId: 7), chapters);

        // ChapterList renders each chapter as a link.
        cut.Find("a[href='/story/7/1']").TextContent.Should().Contain("Introduction");
        cut.Find("a[href='/story/7/2']").TextContent.Should().Contain("Rising Action");
    }

    [Fact]
    public void StoryPage_NoChaptersAndNotAuthor_ChapterSectionAbsent()
    {
        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(storyId: 3));

        // The Chapters @if renders only when Chapters.Length > 0 || _isAuthor.
        cut.Markup.Should().NotContain("No chapters yet",
            "the chapter section (and its empty-state message) is absent when there are no chapters and viewer is not the author");
    }

    [Fact]
    public void StoryPage_NoChaptersButIsAuthor_ChapterSectionPresent()
    {
        // The author identity forces the section to render even with 0 published chapters,
        // so the author can see the empty state and know to add chapters.
        _auth.SignInAs(42);

        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(storyId: 3, authorId: 42));

        cut.Markup.Should().Contain("Chapters",
            "the chapter section heading must appear for the author even with no published chapters");
        cut.Markup.Should().Contain("No chapters yet",
            "ChapterList shows its empty-state message when the author's list is empty");
    }

    // ── RecommendationSection composition ────────────────────────────────────────

    [Fact]
    public void StoryPage_RendersRecommendationSection()
    {
        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(storyId: 10));

        // RecommendationSection calls GetForStoryAsync on render — verify service was called.
        _fakeRecommendations.GetForStoryCalls.Should().ContainSingle()
            .Which.Should().Be(10,
                "RecommendationSection must call GetForStoryAsync with the story's StoryId");
    }

    [Fact]
    public void StoryPage_RecommendationSection_CurrentUserIdPassedThrough()
    {
        // Anonymous (no auth claims) → no "Recommend this story" CTA.
        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory());

        cut.Markup.Should().NotContain("Recommend this story",
            "anonymous user must not see the Recommend CTA");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StoryPage_RecommendationCardReadItLater_TheInteractionPanelAdoptsTheSave(bool sessionExpired)
    {
        // Owner ruling: the card writes the same IsReadItLater bit the page's panel owns, so the page
        // re-reads the state and hands it down. A re-read an expired session refuses still leaves the save known.
        Services.AddScoped<IUserStoryInteractionReadService>(_ => _fakeInteractions);
        _auth.SignInAs(7);
        _fakeRecommendations.SetGetForStoryResult(
        [
            new RecommendationDto(5, 1, new UserCardDto(43, "Recommender", null, null, []), "<p>read it</p>",
                0, false, false, 0, DateTime.UtcNow, false, false),
        ]);
        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(storyId: 1, authorId: 42));
        cut.WaitForAssertion(() => cut.Find("[aria-label='Save this story to Read It Later']"));
        cut.Find("button[aria-label='Read It Later']").HasAttribute("aria-pressed").Should().BeFalse();

        if (sessionExpired) _fakeInteractions.ReadThrows = new SessionExpiredException();
        else _fakeInteractions.States[1] = UserStoryInteractionStateDto.AllFalse(1) with { IsReadItLater = true }; // the server after the write
        await cut.Find("[aria-label='Save this story to Read It Later']").ClickAsync(new());

        _fakeInteractions.ReadItLaterFromRecommendationCalls.Should().Equal([5]);
        cut.WaitForAssertion(() =>
            cut.Find("button[aria-label='Read It Later']").HasAttribute("aria-pressed").Should().BeTrue(
                "the panel adopts the save"));
        cut.Find("[aria-label='Saved to Read It Later']"); // the section's cards follow the page's state
    }

    [Fact]
    public async Task StoryPage_ReadItLaterClearedInThePanel_ReEnablesTheRecommendationCards()
    {
        // The other direction (WU-InertFeatures review fixes): the panel reports its accepted flush, the
        // page keeps its copy current, and the section's cards — which latch nothing — come back.
        Services.AddScoped<IUserStoryInteractionReadService>(_ => _fakeInteractions);
        _auth.SignInAs(7);
        _fakeInteractions.States[1] = UserStoryInteractionStateDto.AllFalse(1) with { IsReadItLater = true };
        _fakeRecommendations.SetGetForStoryResult(
        [
            new RecommendationDto(5, 1, new UserCardDto(43, "Recommender", null, null, []), "<p>read it</p>",
                0, false, false, 0, DateTime.UtcNow, false, false),
        ]);
        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(storyId: 1, authorId: 42));
        cut.WaitForAssertion(() => cut.Find("[aria-label='Saved to Read It Later']"));

        await cut.Find("button[aria-label='Read It Later']").ClickAsync(new()); // runs through its debounce

        _fakeInteractions.SetStateCalls.Should().ContainSingle().Which.Update.IsReadItLater.Should().BeFalse();
        cut.WaitForAssertion(() =>
            cut.Find("[aria-label='Save this story to Read It Later']").HasAttribute("disabled").Should().BeFalse());
    }

    [Theory]
    [InlineData("Mark all read")]
    [InlineData("")] // the chapter's own button
    public async Task StoryPage_AChapterMarkedRead_WhichCompletedTheStory_ShowsItInThePanel(string button)
    {
        Services.AddScoped<IUserStoryInteractionReadService>(_ => _fakeInteractions);
        _auth.SignInAs(7);
        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(status: StoryStatusEnum.Completed), [MakeChapter()]);
        CompletedIsLit(cut).Should().BeFalse();

        _fakeInteractions.States[1] = UserStoryInteractionStateDto.AllFalse(1) with { HasStarted = true, IsCompleted = true }; // the server after the mark
        await cut.FindComponent<ChapterList>().FindButton(button).ClickAsync(new());
        if (button != "") await cut.FindButton("Mark read").ClickAsync(new());

        CompletedIsLit(cut).Should().BeTrue();
    }

    private static bool CompletedIsLit(IRenderedComponent<StoryPage> cut) =>
        cut.Find("button[aria-label='Completed']").HasAttribute("aria-pressed");

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task StoryPage_AStateReadBeforeALaterSave_NeverHidesThatSave_NorSpeaksOfItsFailure(bool savedByThePanel, bool fails)
    {
        Services.AddScoped<IUserStoryInteractionReadService>(_ => _fakeInteractions);
        _auth.SignInAs(7);
        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(status: StoryStatusEnum.Completed), [MakeChapter(1), MakeChapter(2)]);
        UserStoryInteractionStateDto old = UserStoryInteractionStateDto.AllFalse(1), completed = old with { IsCompleted = true };
        TaskCompletionSource first = new(), again = new();
        _fakeInteractions.StateReads.Enqueue(first.Task);
        Task mark = cut.FindAll("[aria-label='Mark read or unread']")[0].ClickAsync(new());

        _fakeInteractions.States[1] = completed;
        if (savedByThePanel)
            await cut.InvokeAsync(() => cut.FindComponent<UserStoryInteractionPanel>().Instance.OnStateSaved.InvokeAsync(completed));
        else
            await cut.FindAll("[aria-label='Mark read or unread']")[1].ClickAsync(new());
        CompletedIsLit(cut).Should().BeTrue();
        _fakeInteractions.States[1] = old; // what the first read saw
        _fakeInteractions.StateReads.Enqueue(again.Task);
        await cut.InvokeAsync(() => { if (fails) first.SetException(new TimeoutException()); else first.SetResult(); });

        CompletedIsLit(cut).Should().BeTrue();
        _fakeInteractions.States[1] = completed;
        await cut.InvokeAsync(again.SetResult);
        await mark;
        CompletedIsLit(cut).Should().BeTrue();
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    [Fact]
    public async Task StoryPage_AFlushAnsweredAfterMovingToAnotherStory_MarksNothingThere()
    {
        TaskCompletionSource write = new();
        _fakeInteractions.SetStateWrites.Enqueue(write.Task);
        _auth.SignInAs(7);
        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(storyId: 1));
        Task click = cut.Find("button[aria-label='Favorite']").ClickAsync(new());
        SpinWait.SpinUntil(() => _fakeInteractions.SetStateCalls.Count == 1, BunitContext.DefaultWaitTimeout).Should().BeTrue();

        MoveToAnotherStory(cut);
        write.SetResult();
        await click;

        cut.Find("button[aria-label='Favorite']").HasAttribute("aria-pressed").Should().BeFalse();
    }

    [Fact]
    public async Task StoryPage_ACardsReReadAnsweredAfterMovingToAnotherStory_MarksNothingThere()
    {
        Services.AddScoped<IUserStoryInteractionReadService>(_ => _fakeInteractions);
        _auth.SignInAs(7);
        _fakeRecommendations.SetGetForStoryResult(
        [
            new RecommendationDto(5, 1, new UserCardDto(43, "Recommender", null, null, []), "<p>read it</p>",
                0, false, false, 0, DateTime.UtcNow, false, false),
        ]);
        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(storyId: 1, authorId: 42));
        cut.WaitForAssertion(() => cut.Find("[aria-label='Save this story to Read It Later']"));
        TaskCompletionSource reread = new();
        _fakeInteractions.StateReads.Enqueue(reread.Task);
        _fakeInteractions.States[1] = UserStoryInteractionStateDto.AllFalse(1) with { IsReadItLater = true };
        Task click = cut.Find("[aria-label='Save this story to Read It Later']").ClickAsync(new());
        _fakeInteractions.StateReads.Should().BeEmpty("the re-read is on its way");

        MoveToAnotherStory(cut);
        reread.SetResult();
        await click;

        cut.Find("button[aria-label='Read It Later']").HasAttribute("aria-pressed").Should().BeFalse();
    }

    /// <summary>Moves the page to story 2 in place. The load is held a moment, so the page shows Loading… and
    /// the left story's panel goes, as over a real read.</summary>
    private void MoveToAnotherStory(IRenderedComponent<StoryPage> cut)
    {
        TaskCompletionSource load = new();
        _storyReadService.StoryLoad = load.Task;
        _storyReadService.StoryDetails = MakeStory(storyId: 2, title: "Next Story");
        cut.Render(p => p.Add(c => c.StoryId, 2));
        load.SetResult();
        cut.WaitForAssertion(() => cut.Find("h1").TextContent.Should().Contain("Next Story"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StoryPage_AMarkOnAChapterSinceGone_ShowsTheRefusal_AndDropsItsRow(bool anotherIsLeft)
    {
        Services.AddSingleton<IChapterReadMarkWriteService>(
            new FakeChapterReadMarkWriteService { ChapterRefusal = new KeyNotFoundException() });
        _auth.SignInAs(7);
        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(), [MakeChapter(1, "Gone"), MakeChapter(2, "Left")]);
        _chapterReadService.ChapterList = anotherIsLeft ? [MakeChapter(1, "Left")] : [];

        await cut.FindAll("[aria-label='Mark read or unread']")[0].ClickAsync(new());

        IRenderedComponent<ChapterList> list = cut.FindComponent<ChapterList>();
        list.Markup.Should().Contain(ExceptionPresenter.NotFoundMessage).And.NotContain("Gone");
        list.FindAll("[aria-label='Mark read or unread']").Should().HaveCount(anotherIsLeft ? 1 : 0);
        if (anotherIsLeft) list.Find("a[href='/story/1/1']").TextContent.Should().Contain("Left", "the rest are renumbered");
    }

    [Fact]
    public void StoryPage_InteractionMarkReadsRefused_ThePageRendersUnmarked()
    {
        // A WASM tab whose session expired after the page loaded still reads as signed in, and both
        // the panel's and the related-stories section's mark reads are refused: the page stays whole.
        Services.AddScoped<IUserStoryInteractionReadService>(_ => _fakeInteractions);
        _fakeInteractions.ReadThrows = new SessionExpiredException();
        _auth.SignInAs(7);

        IRenderedComponent<StoryPage> cut = RenderPage(MakeStory(title: "The Dragon's Oath"));

        cut.Find("h1").TextContent.Trim().Should().Be("The Dragon's Oath");
        cut.Find("button[aria-label='Favorite']").HasAttribute("aria-pressed").Should().BeFalse();
    }

    [Fact]
    public void StoryPage_InteractionMarkReadFailsOtherwise_TheFaultIsNotRenderedUnmarked()
    {
        // Any failure but an expired session's refusal reaches the boundary: an unmarked panel the
        // viewer can still write to would clear every mark they hold on the story.
        Services.AddScoped<IUserStoryInteractionReadService>(_ => _fakeInteractions);
        _fakeInteractions.ReadThrows = new InvalidOperationException("database down");
        _auth.SignInAs(7);

        Action act = () => RenderPage(MakeStory());

        act.Should().Throw<InvalidOperationException>().WithMessage("database down");
    }
}
