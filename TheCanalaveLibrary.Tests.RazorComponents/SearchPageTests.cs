using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.StoryListingTestSupport;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="SearchPage"/> (WU28, spec §5.28; retargeted from the former
/// SearchDesktop composite 2026-07-18, WU-ResponsiveMerge — the page now owns its markup and
/// loads batches/listings via <see cref="IStoryReadService"/>). Covers:
/// - Random mode (the page default): "Give me more" button is rendered; pagination self-hides.
/// - Sorted mode (via the filter panel's OnSearch): pagination controls are shown.
/// - StoryDeck receives supplied items.
/// - "Give me more" appends another random batch (accumulation path).
///
/// Not tested: Tailwind layout, live §8.7 defaults pre-applied (host/DB; Integration tier),
/// L4 visual sign-off (human).
/// Tier: RazorComponents (bUnit, no host or DB).
/// </summary>
public class SearchPageTests : BunitContext
{
    private readonly FakeUserStoryInteractionWriteService _fakeUsiService = new();
    private readonly FakeStoryReadService _storyReadService = new();
    private readonly FakeSavedTagSelectionReadService _selectionReadService = new();
    private readonly FakeUserSettingsService _settingsService = new();
    private readonly FakeInteractionReadService _interactionReadService = new();
    private readonly BunitAuthorizationContext _auth;

    public SearchPageTests()
    {
        // Page injections: random batches + sorted listings (IStoryReadService), per-viewer
        // states (IUserStoryInteractionReadService), §8.7 defaults (IDiscoveryDefaultsReadService),
        // tag chip resolution (ITagReadService), reader-setting defaults (IUserSettingsService,
        // WU-DiscoveryOverrideUI — registered unconditionally since the page now always injects
        // it, even though it's only called on the authenticated path).
        Services.AddScoped<IStoryReadService>(_ => _storyReadService);
        Services.AddScoped<IUserSettingsService>(_ => _settingsService);
        Services.AddScoped<IUserStoryInteractionReadService>(_ => _interactionReadService);
        // A signed-in viewer's caret menu renders AddToCustomListMenu's inner half (Report tests).
        Services.AddScoped<ICustomListWriteService>(_ => new FakeCustomListWriteService());
        Services.AddScoped<IDiscoveryDefaultsReadService>(_ => new FakeDiscoveryDefaultsReadService());
        Services.AddScoped<IUserStoryInteractionWriteService>(_ => _fakeUsiService);
        // TagSelector inside ResultsFilterPanel injects ITagReadService.
        Services.AddScoped<ITagReadService>(_ => new FakeTagReadService());
        // TagChip and TagSelector inject ISpriteReadService for sprite URL resolution.
        Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService("/sprites/themes"));
        // ReportDialog (inside the page) injects IReportSubmissionService (owner ruling's split).
        Services.AddScoped<IReportSubmissionService>(_ => new FakeReportSubmissionService());
        // Permalink route resolution (owner ruling). Empty by default: the bare /discover route
        // never calls it.
        Services.AddScoped<ISavedTagSelectionReadService>(_ => _selectionReadService);
        // TagFilter's save/load flyouts render only for an authenticated viewer (WU43) — the
        // write side wasn't needed until this WU's Authenticated_* tests started authenticating.
        Services.AddScoped<ISavedTagSelectionWriteService>(_ => new FakeSavedTagSelectionWriteService());
        // Device-local filter restore. Under Loose JSInterop the load returns null, so the restore
        // is a no-op unless a test primes it — which is the correct default for a fresh browser.
        Services.AddScoped<DeviceStore>();
        JSInterop.Mode = JSRuntimeMode.Loose;

        // Supplies the Task<AuthenticationState> cascade the page awaits (anonymous is fine —
        // discovery is public). TagFilter's WU43 flyouts stay off the DOM the same way.
        _auth = this.AddAuthorization();
    }

    // ── Factory helpers ──────────────────────────────────────────────────────────

    private IRenderedComponent<SearchPage> RenderPage(StoryListingDto[]? items = null)
    {
        // The page boots in random mode and preloads a batch (spec §5.28: never blank).
        _storyReadService.RandomBatch = items ?? [MakeStory(1), MakeStory(2)];
        return Render<SearchPage>();
    }

    // ── Random mode (page default) ───────────────────────────────────────────────

    [Fact]
    public void RandomMode_RendersGiveMeMoreButton()
    {
        IRenderedComponent<SearchPage> cut = RenderPage();

        cut.FindAll("button")
            .Select(b => b.TextContent.Trim())
            .Should().Contain("Give me more", "random mode exposes the give-me-more control");
    }

    [Fact]
    public void RandomMode_PaginationControlsSelfHide()
    {
        // In random mode TotalCount = Items.Length and PageSize = Items.Length, so TotalPages=1.
        // PaginationControls renders nothing when TotalPages == 1.
        IRenderedComponent<SearchPage> cut = RenderPage(
            items: [MakeStory(1), MakeStory(2)]);

        cut.FindComponents<PaginationControls>().Should().HaveCount(1,
            "PaginationControls component is present (but empty) in random mode");
        // PaginationControls uses an @if (TotalPages > 1) guard that hides the Prev/Next buttons.
        cut.FindAll("button[aria-label='Previous page']").Should().BeEmpty(
            "PaginationControls renders nothing when TotalPages == 1; Prev button is absent");
    }

    // ── Sorted mode ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task SortedMode_RendersPaginationControls_WhenMultiplePages()
    {
        IRenderedComponent<SearchPage> cut = RenderPage(items: [MakeStory(1)]);
        _storyReadService.ListingsResult = ([MakeStory(1)], 50);

        // Switch to sorted mode the way the user does — the filter panel's Apply (OnSearch).
        IRenderedComponent<ResultsFilterPanel> panel = cut.FindComponent<ResultsFilterPanel>();
        await cut.InvokeAsync(() => panel.Instance.OnSearch.InvokeAsync(
            new StoryFilterDto { Sort = DefaultSortOrder.DatePublished, Page = 1, PageSize = 20 }));

        cut.FindComponents<PaginationControls>().Should().HaveCount(1);
        // With 50 total and 20 per page, TotalPages = 3 → the Previous/Next buttons render.
        // PaginationControls does not use a <nav> element; check for its "Previous page" button.
        cut.FindAll("button[aria-label='Previous page']").Should().HaveCount(1,
            "PaginationControls renders a Prev button when there are multiple pages in sorted mode");
    }

    // ── StoryDeck ────────────────────────────────────────────────────────────────

    [Fact]
    public void StoryDeck_RendersSuppliedItems()
    {
        IRenderedComponent<SearchPage> cut = RenderPage(
            items: [MakeStory(10), MakeStory(11)]);

        cut.FindComponents<StoryDeck>().Should().HaveCount(1);
        cut.FindComponents<StoryCard>().Should().HaveCount(2, "two stories → two cards");
    }

    [Fact]
    public void WhileTheFirstStoriesAreBeingRead_ThePageDoesNotSayThatThereAreNone()
    {
        _auth.SignInAs(7);
        TaskCompletionSource settingsRead = new();
        _settingsService.SettingsRead = settingsRead.Task;

        IRenderedComponent<SearchPage> cut = RenderPage();

        cut.FindComponent<StoryDeck>().Markup.Should().Contain("Loading…").And.NotContain("No stories found");
    }

    // ── Give me more (accumulation path) ─────────────────────────────────────────

    [Fact]
    public void GiveMeMore_Click_AppendsAnotherBatch()
    {
        IRenderedComponent<SearchPage> cut = RenderPage(items: [MakeStory(1)]);
        cut.FindComponents<StoryCard>().Should().HaveCount(1, "initial batch has one story");

        _storyReadService.RandomBatch = [MakeStory(2)];

        cut.FindButton("Give me more").Click();

        cut.FindComponents<StoryCard>().Should().HaveCount(2,
            "clicking 'Give me more' appends the next batch to the accumulated deck");
    }

    [Fact]
    public void GiveMeMore_DrawRepeatingShownStories_AddsOnlyTheNewOnes()
    {
        IRenderedComponent<SearchPage> cut = RenderPage(items: [MakeStory(1), MakeStory(2)]);

        _storyReadService.RandomBatch = [MakeStory(2), MakeStory(3), MakeStory(1)];

        cut.FindButton("Give me more").Click();

        cut.FindComponents<StoryCard>().Select(c => c.Instance.Story.StoryId).Should().Equal([1, 2, 3],
            "a story the deck already shows is not added again, so its card key stays unique");
    }

    [Fact]
    public void GiveMeMore_SaysThatThereAreNoMore_OnlyOnceEveryStoryIsShown()
    {
        StoryListingDto[] shown = [.. Enumerable.Range(1, 120).Select(id => MakeStory(id))];
        IRenderedComponent<SearchPage> cut = RenderPage(shown);
        _storyReadService.RandomBatch = shown[..20]; // each draw misses the last ones
        string said() => cut.Find("[role='status']").TextContent.Trim();
        said().Should().BeEmpty();

        _storyReadService.Library = [.. shown, MakeStory(121)];
        cut.FindButton("Give me more").Click();
        cut.FindComponents<StoryCard>().Should().HaveCount(121).And.Contain(c => c.Instance.Story.StoryId == 121);
        said().Should().BeEmpty("one was left, though the draw missed it");

        cut.FindButton("Give me more").Click();
        cut.FindComponents<StoryCard>().Should().HaveCount(121);
        said().Should().Be("There are no more stories for these filters.");

        _storyReadService.RandomBatch = [MakeStory(122)]; // published since
        cut.FindButton("Give me more").Click();
        cut.FindComponents<StoryCard>().Should().HaveCount(122);
        said().Should().BeEmpty();
    }

    [Fact]
    public async Task ASecondPressOfGiveMeMore_BeforeTheFirstIsAnswered_DrawsNoOther()
    {
        // The later of two answers would show the list as it was before the other one's stories were added.
        await using AnswerDesk desk = new();
        const string draw = nameof(IStoryReadService.GetRandomBatchAsync);
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SearchPage), new Dictionary<string, object?>());
        await desk.SettleAsync();
        desk.Answers[draw] = new[] { MakeStory(901) };
        desk.HoldNext(draw);
        Func<Task> press = cut.FindButton("Give me more").AsDrawn(); // on a circuit, until the disabled one has reached the browser

        Task presses = Task.WhenAll(press(), press());
        await desk.SettleAsync();
        await desk.ReleaseAsync();
        await presses;

        desk.Calls.Count(c => c.StartsWith(draw)).Should().Be(2, "the page's first and the press's");
        cut.FindComponents<StoryCard>().Should().Contain(c => c.Instance.Story.StoryId == 901);
    }

    [Fact]
    public async Task GiveMeMore_IsBusyWithItsOwnListAlone_ThoughAPressForTheOneBeforeIsStillUnanswered()
    {
        IRenderedComponent<SearchPage> cut = RenderPage([MakeStory(1)]);
        TaskCompletionSource<StoryListingDto[]> overtaken = new(), later = new();
        bool offered() => cut.FindAll("button").Any(b => b.TextContent.Trim() == "Give me more" && !b.HasAttribute("disabled"));
        void press(TaskCompletionSource<StoryListingDto[]> answer)
        {
            _storyReadService.Draws.Enqueue(answer.Task);
            cut.FindButton("Give me more").Click();
            offered().Should().BeFalse();
        }

        press(overtaken);
        _storyReadService.RandomBatch = [MakeStory(2)];
        await cut.InvokeAsync(() => cut.FindComponent<ResultsFilterPanel>().Instance.OnSearch.InvokeAsync(
            new StoryFilterDto { Sort = DefaultSortOrder.Random, TextQuery = "Torterra" }));
        offered().Should().BeTrue("nothing is being read for the new filter's list");

        press(later);
        await cut.InvokeAsync(() => overtaken.SetResult([MakeStory(3)]));
        offered().Should().BeFalse("the later press is unanswered still");

        await cut.InvokeAsync(() => later.SetResult([MakeStory(4)]));
        offered().Should().BeTrue();
        cut.FindComponents<StoryCard>().Select(c => c.Instance.Story.StoryId).Should().Equal(2, 4);
    }

    [Fact]
    public void AnEmptyResult_OffersNoGiveMeMore()
    {
        IRenderedComponent<SearchPage> cut = RenderPage([]);

        cut.Markup.Should().Contain("No stories found for these filters.");
        cut.FindAll("button").Select(b => b.TextContent.Trim()).Should().NotContain("Give me more");
    }

    // ── Saved-selection permalink (owner ruling) ──────────────────────────────

    private static TagChipDto MakeChip(int id, string name) =>
        new() { TagId = id, TagName = name, TagTypeId = TagTypeEnum.Genre };

    private static SavedTagSelectionDetailDto MakeSelection() =>
        new(42, "Starlight Fluff", "soft ship fic, no angst", IsPublic: true, OwnerUserId: 7,
            IncludedTags: [MakeChip(1, "Fluff"), MakeChip(2, "Romance")],
            ExcludedTags: [MakeChip(3, "Angst")]);

    private IRenderedComponent<SearchPage> RenderPermalink(int selectionId = 42, string? slug = "starlight-fluff")
    {
        _storyReadService.RandomBatch = [MakeStory(1)];
        return Render<SearchPage>(p => p
            .Add(c => c.SelectionId, selectionId)
            .Add(c => c.Slug, slug));
    }

    [Fact]
    public void Permalink_RendersTheSelectionBanner_AndSeedsTheTagAxis()
    {
        _selectionReadService.PermalinkById[42] = MakeSelection();

        IRenderedComponent<SearchPage> cut = RenderPermalink();

        cut.FindComponents<SelectionPermalinkBanner>().Should().ContainSingle(
            "a permalink names the artifact its results are filtered by");
        cut.Markup.Should().Contain("Starlight Fluff").And.Contain("soft ship fic, no angst");
        // Chips ride on the detail DTO, so seeding the panel needs no second read.
        cut.Markup.Should().Contain("Fluff").And.Contain("Angst");
    }

    [Fact]
    public void Permalink_LeavesTheFilterPanelEditable()
    {
        // The point of landing in SearchPage rather than a read-only view: the recipient is
        // searching, not just looking.
        _selectionReadService.PermalinkById[42] = MakeSelection();

        IRenderedComponent<SearchPage> cut = RenderPermalink();

        cut.FindComponents<ResultsFilterPanel>().Should().ContainSingle();
        cut.FindAll("#rfp-apply").Should().ContainSingle();
    }

    [Fact]
    public void Permalink_ToAnUnavailableSelection_ShowsOneNeutralNotice()
    {
        // Missing, unpublished and gated-by-ProfileVisibility all return the same null from the
        // service; the page must not distinguish them, or the permalink becomes an existence
        // oracle for private profiles.
        IRenderedComponent<SearchPage> cut = RenderPermalink(selectionId: 999);

        cut.FindComponents<SelectionPermalinkBanner>().Should().BeEmpty();
        cut.Markup.Should().Contain("isn't available");
    }

    [Fact]
    public void Permalink_IgnoresTheSlugTail()
    {
        // The id is the source of truth; the slug is decorative, so a stale one still resolves.
        _selectionReadService.PermalinkById[42] = MakeSelection();

        IRenderedComponent<SearchPage> cut = RenderPermalink(slug: "an-old-nickname-from-before-a-rename");

        cut.Markup.Should().Contain("Starlight Fluff");
    }

    [Fact]
    public void BareDiscoverRoute_RendersNoPermalinkChrome()
    {
        _selectionReadService.PermalinkById[42] = MakeSelection();

        IRenderedComponent<SearchPage> cut = RenderPage();

        cut.FindComponents<SelectionPermalinkBanner>().Should().BeEmpty();
        cut.Markup.Should().NotContain("isn't available");
    }

    // ── In-place moves between its routes: the router reuses the instance ─────────

    [Theory]
    [InlineData(null, "/discover")]
    [InlineData(43, "/discover/selection/43/another")]
    public void AMoveToAnotherSelectionOrToBareDiscover_ReloadsTheDocument_AndShowsNothingOfTheRouteBefore(
        int? newSelectionId, string newRoute)
    {
        _selectionReadService.PermalinkById[42] = MakeSelection();
        IRenderedComponent<SearchPage> cut = RenderPermalink();
        BunitNavigationManager nav = Services.GetRequiredService<BunitNavigationManager>();
        cut.Render(p => p.Add(c => c.SelectionId, 42).Add(c => c.Slug, "a-renamed-slug"));
        nav.History.Should().BeEmpty("neither the first load nor a move that changes only the decorative slug reloads");

        nav.NavigateTo(newRoute);
        cut.Render(p => p.Add(c => c.SelectionId, newSelectionId).Add(c => c.Slug, null));

        nav.History.First().Options.ForceLoad.Should().BeTrue("the move reloads the document");
        nav.Uri.Should().EndWith(newRoute);
        cut.Markup.Should().Contain("Loading…").And.NotContain("Starlight Fluff");
        cut.FindComponents<ResultsFilterPanel>().Should().BeEmpty();
        cut.FindComponents<StoryCard>().Should().BeEmpty();
    }

    // ── Reader-setting defaults (WU-DiscoveryOverrideUI) ─────

    [Fact]
    public void Anonymous_RandomBatch_UsesHardcodedBatchSizeOfTwenty()
    {
        RenderPage();

        _storyReadService.LastRequestedBatchSize.Should().Be(20,
            "anonymous viewers have no account to read a setting from, so the hardcoded fallback applies");
    }

    [Fact]
    public void Authenticated_RandomBatch_UsesReaderSettingDefaultPaginationSize()
    {
        _auth.SignInAs(7);
        _settingsService.DefaultPaginationSize = 35;
        _settingsService.DefaultSearchSort = DefaultSortOrder.Random; // isolate the batch-size assertion
        _storyReadService.RandomBatch = [MakeStory(1)];

        Render<SearchPage>();

        _storyReadService.LastRequestedBatchSize.Should().Be(35,
            "an authenticated viewer's DefaultPaginationSize replaces the hardcoded constant");
    }

    [Fact]
    public void Authenticated_DefaultSearchSortDatePublished_LoadsSortedModeOnInitialRender()
    {
        _auth.SignInAs(7);
        _settingsService.DefaultSearchSort = DefaultSortOrder.DatePublished;
        _storyReadService.ListingsResult = ([MakeStory(1), MakeStory(2)], 2);

        IRenderedComponent<SearchPage> cut = Render<SearchPage>();

        cut.FindAll("button")
            .Select(b => b.TextContent.Trim())
            .Should().NotContain("Give me more",
                "a DatePublished default sort means the initial load dispatches to the sorted page path, not random");
    }

    [Fact]
    public void Authenticated_DefaultSearchSortScore_FallsBackToRandom_NotMisapplied()
    {
        // Score isn't in SearchPage's AvailableSorts at all (ReaderSettingsForm's dropdown offers
        // every DefaultSortOrder value with no per-surface restriction) — a default set to it must
        // not be applied verbatim; the page falls back to Random rather than passing an
        // inapplicable sort straight through to the query.
        _auth.SignInAs(7);
        _settingsService.DefaultSearchSort = DefaultSortOrder.Score;
        _storyReadService.RandomBatch = [MakeStory(1)];

        IRenderedComponent<SearchPage> cut = Render<SearchPage>();

        cut.FindAll("button")
            .Select(b => b.TextContent.Trim())
            .Should().Contain("Give me more", "an inapplicable default sort falls back to random mode");
    }

    // ── Sorted page size ───────────────────────────────────────────

    [Fact]
    public async Task Authenticated_SortedPages_UseTheReaderSettingsPageSize_OnLoadAndOnApply()
    {
        _auth.SignInAs(7);
        _settingsService.DefaultSearchSort = DefaultSortOrder.DatePublished;
        _settingsService.DefaultPaginationSize = 35;
        _storyReadService.ListingsResult = ([MakeStory(1)], 1);

        IRenderedComponent<SearchPage> cut = Render<SearchPage>();

        _storyReadService.LastListingsFilter!.PageSize.Should().Be(35,
            "the first sorted load is sized by the viewer's DefaultPaginationSize, not a constant 20");

        // The panel echoes the seeded size on Apply, so a later page stays the same size.
        await cut.Find("#rfp-apply").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        _storyReadService.LastListingsFilter!.PageSize.Should().Be(35);
    }

    [Theory]
    [InlineData(DefaultSortOrder.DatePublished)]
    [InlineData(DefaultSortOrder.Random)]
    [InlineData(null)] // Give me more
    public void Authenticated_PressedBeforeTheSettingsAreRead_StillGetsTheReaderSettingsPageSize(DefaultSortOrder? applied)
    {
        _auth.SignInAs(7);
        _settingsService.DefaultSearchSort = DefaultSortOrder.Random;
        _settingsService.DefaultPaginationSize = 35;
        TaskCompletionSource settingsRead = new();
        _settingsService.SettingsRead = settingsRead.Task;
        _storyReadService.ListingsResult = ([MakeStory(1)], 1);
        IRenderedComponent<SearchPage> cut = RenderPage();

        if (applied is { } sort)
        {
            cut.Find("#rfp-sort").Change(((short)sort).ToString());
            cut.Find("#rfp-apply").Click();
        }
        else
        {
            cut.FindAll("button").Single(b => b.TextContent.Trim() == "Give me more").Click();
        }
        settingsRead.SetResult();

        cut.WaitForAssertion(() =>
        {
            cut.FindComponents<StoryCard>().Should().NotBeEmpty();
            if (applied == DefaultSortOrder.DatePublished)
                _storyReadService.LastListingsFilter!.PageSize.Should().Be(35);
            else
                _storyReadService.LastRequestedBatchSize.Should().Be(35);
        });
    }

    [Fact]
    public void Authenticated_DeviceLocalRestore_KeepsTheReaderSettingsPageSize()
    {
        // The snapshot stores ids only, so its ToFilter carries the DTO's 20; the restore must keep the
        // viewer's size (WU-TrackerFixes review fixes: this path had no test).
        _auth.SignInAs(7);
        _settingsService.DefaultSearchSort = DefaultSortOrder.Random; // first load is a random batch
        _settingsService.DefaultPaginationSize = 35;
        _storyReadService.ListingsResult = ([MakeStory(1)], 1);
        var saved = new DiscoveryFilterSnapshot(null, [], [], TagIncludeMode.And, [], [], [],
            DefaultSortOrder.DatePublished); // narrows differently: a sorted page instead of random
        JSInterop.Setup<string?>("canalaveDeviceStore.load", SearchPage.FilterKey(7))
            .SetResult(System.Text.Json.JsonSerializer.Serialize(saved, System.Text.Json.JsonSerializerOptions.Web));

        IRenderedComponent<SearchPage> cut = RenderPage();

        cut.WaitForAssertion(() =>
        {
            _storyReadService.LastListingsFilter.Should().NotBeNull("the restore loads a sorted page");
            _storyReadService.LastListingsFilter!.Sort.Should().Be(DefaultSortOrder.DatePublished);
            _storyReadService.LastListingsFilter!.PageSize.Should().Be(35);
        });
    }

    [Fact]
    public void Authenticated_SettingsReadFails_KeepsTheAnonymousDefaults()
    {
        // Best-effort (WU-TrackerFixes review fixes): the page renders its random batch.
        _auth.SignInAs(7);
        _settingsService.GetMySettingsException = new SessionExpiredException();

        IRenderedComponent<SearchPage> cut = RenderPage();

        cut.FindAll("button").Select(b => b.TextContent.Trim())
            .Should().Contain("Give me more", "the page falls back to random mode and renders");
    }
    // ── WU-TrackerFixes browser pass (2026-10-13) ────────────────────────────────

    [Fact]
    public async Task RestoredSortedFirstPage_KeepsItsPager()
    {
        // The pager's total travels with the restored page. It was recomputed from Items on restore, so a
        // sorted first load showed three cards and no pager after the prerender handoff.
        _auth.SignInAs(7);
        _settingsService.DefaultSearchSort = DefaultSortOrder.DatePublished;
        _settingsService.DefaultPaginationSize = 3;
        await this.RestoreDeclarativeStateAsync<SearchPage>(
            ("Items", new[] { MakeStory(1), MakeStory(2), MakeStory(3) }),
            ("TotalCount", 10));

        IRenderedComponent<SearchPage> cut = Render<SearchPage>();

        _storyReadService.LastListingsFilter.Should().BeNull("a restored page is not fetched again");
        cut.Find("button[aria-label='Next page']").Should().NotBeNull("ten stories at three a page is four pages");
        cut.FindAll("span").Select(e => e.TextContent.Trim()).Should().Contain("Showing 1–3 of 10");
    }

    [Theory]
    [InlineData(false, 0)] // anonymous: the report endpoint requires auth (layer2-services.md "Report entry points")
    [InlineData(true, 1)]
    public void CardReport_IsOfferedToSignedInViewersOnly(bool signedIn, int expected)
    {
        // Wired for everyone, an anonymous Report crashed the page on WASM (the reasons read 401'd) and
        // filed an anonymous report on the circuit.
        if (signedIn)
        {
            _auth.SignInAs(7);
            _settingsService.DefaultSearchSort = DefaultSortOrder.Random;
        }
        IRenderedComponent<SearchPage> cut = RenderPage(items: [MakeStory(1)]);

        cut.Find("button[aria-label='Story options']").Click();

        cut.FindAll("button").Count(b => b.TextContent.Trim() == "Report").Should().Be(expected);
    }

    [Fact]
    public void InteractionMarksReadFails_TheCardsStillRender()
    {
        // A WASM tab whose cookie expired after prerender: the marks read answers 401. It took the page
        // down; the cards now render unmarked.
        _auth.SignInAs(7);
        _settingsService.DefaultSearchSort = DefaultSortOrder.Random;
        _interactionReadService.StatesException = new SessionExpiredException();

        IRenderedComponent<SearchPage> cut = RenderPage(items: [MakeStory(1)]);

        cut.Markup.Should().Contain("Story 1");
    }
}
