using System.Security.Claims;
using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.ManualTreeTestSupport;
using static TheCanalaveLibrary.Tests.RazorComponents.StoryListingTestSupport;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="TreeSearchPage"/> (WU44, spec §5.26; retargeted from the former
/// TreeSearchDesktop composite 2026-07-18, WU-ResponsiveMerge — the page now owns its markup and
/// resolves root + traversal itself). Covers: root-entity header (story vs. user), tab strip
/// (Explore / Deep Dive composites swap in, Automatic controls + deck swap out), Automatic tab
/// composes <see cref="TreeSearchControls"/> + <see cref="ResultsFilterPanel"/> +
/// <see cref="StoryDeck"/> with a degree badge per card, the flooding indicator, the
/// controls-Apply re-search path, the controls' values an address carries, and the viewer's marks on
/// the root's card and on the cards of the three tabs.
///
/// Not tested: Tailwind layout, live traversal (Integration tier — <c>TreeSearchComposeTests</c>),
/// L4 visual sign-off (human, Stage 6). Tier: RazorComponents (bUnit, no host or DB).
/// </summary>
public class TreeSearchPageTests : BunitContext
{
    private readonly FakeUserStoryInteractionWriteService _fakeUsiService = new();
    private readonly FakeRelatedStoriesStoryReadService _storyReadService = new();
    private readonly FakeTreeSearchReadService _treeSearchService = new();
    private readonly FakeManualTreeSearchReadService _manualTree = new();
    private readonly FakeUserProfileReadService _profileReadService = new(MakeHeader());
    private readonly BunitAuthorizationContext _auth;

    public TreeSearchPageTests()
    {
        // Page injections: root story listing (IStoryReadService), root user header
        // (IUserProfileReadService), §8.7 defaults, per-viewer states, and the traversal service.
        Services.AddScoped<IStoryReadService>(_ => _storyReadService);
        Services.AddScoped<IUserProfileReadService>(_ => _profileReadService);
        Services.AddScoped<IUserStoryInteractionReadService>(_ => _fakeUsiService);
        Services.AddScoped<IDiscoveryDefaultsReadService>(_ => new FakeDiscoveryDefaultsReadService());
        Services.AddScoped<ITreeSearchReadService>(_ => _treeSearchService);
        Services.AddScoped<IUserStoryInteractionWriteService>(_ => _fakeUsiService);
        Services.AddScoped<ITagReadService>(_ => new FakeTagReadService());
        Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService("/sprites/themes"));
        // WU40 tabs (Explore/DeepDive) are self-contained composites that own their reads.
        Services.AddScoped<IManualTreeSearchReadService>(_ => _manualTree);
        Services.AddScoped<ManualTreeStore>();
        Services.AddScoped<DeviceStore>();
        // The page hosts one ReportDialog (which injects this service) for the tabs' UserCard
        // report carets — WU-UserModeration.
        Services.AddScoped<IReportSubmissionService>(_ => new FakeReportSubmissionService());
        // TagFilter's saved-selection flyouts render for a signed-in viewer, as the owner tests sign in.
        Services.AddScoped<IUserSettingsService>(_ => new FakeUserSettingsService());
        Services.AddScoped<ISavedTagSelectionReadService>(_ => new FakeSavedTagSelectionReadService());
        Services.AddScoped<ISavedTagSelectionWriteService>(_ => new FakeSavedTagSelectionWriteService());
        JSInterop.Mode = JSRuntimeMode.Loose;

        // Supplies the Task<AuthenticationState> cascade the page awaits: anonymous unless a test signs in.
        _auth = this.AddAuthorization();
    }

    private static ProfileHeaderDto MakeHeader(int userId = 1) => new(
        UserId: userId,
        Username: $"User{userId}",
        AvatarUrl: null,
        Tagline: null,
        Badges: [],
        OutgoingVouches: [],
        Stats: null,
        ProfileVisibility: ProfileVisibility.Public,
        AllowProfileComments: SocialInteractionPermission.Nobody,
        ShowUserStats: false,
        LastSeenUtc: null,
        VerificationCode: null);

    private static TreeSearchListingResultDto MakeResult(
        params (int StoryId, int Degree, string? Path)[] hits) => new()
    {
        Items = [.. hits.Select(h => new TreeSearchListingItemDto
        {
            Story = MakeStory(h.StoryId), Degree = h.Degree, Path = h.Path,
        })],
        DegreesReached = hits.Length > 0 ? hits.Max(h => h.Degree) : 0,
        ResultCapTruncated = false,
    };

    /// <summary>Renders the page with a story root (the page resolves it via the fake reads).</summary>
    private IRenderedComponent<TreeSearchPage> RenderStoryRootPage(
        TreeSearchListingResultDto? result = null)
    {
        _storyReadService.StoriesById[1] = MakeStory(1);
        _treeSearchService.Result = result ?? MakeResult();
        return Render<TreeSearchPage>(p => p.Add(c => c.StoryId, (int?)1));
    }

    // ── Root-entity header ────────────────────────────────────────────────────────

    [Fact]
    public void StoryRoot_RendersStoryCardHeader()
    {
        IRenderedComponent<TreeSearchPage> cut = RenderStoryRootPage();

        cut.FindComponents<StoryCard>().Should().ContainSingle();
        cut.FindComponents<UserCard>().Should().BeEmpty();
    }

    [Fact]
    public void UserRoot_RendersUserCardHeader()
    {
        _treeSearchService.Result = MakeResult();
        IRenderedComponent<TreeSearchPage> cut = Render<TreeSearchPage>(p => p
            .Add(c => c.UserId, (int?)1));

        cut.FindComponents<UserCard>().Should().ContainSingle();
        cut.FindComponents<StoryCard>().Should().BeEmpty();
    }

    // The owner's own Private profile still resolves as the root; another viewer's read stays public-only.
    [Theory]
    [InlineData(null, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void UserRoot_ReadsPrivateHeaderOnlyForTheOwner(int? routeUserId, bool expectedIncludePrivate)
    {
        _auth.SetAuthorized("User1").SetClaims(new Claim(ClaimTypes.NameIdentifier, "1"));
        _treeSearchService.Result = MakeResult();

        Render<TreeSearchPage>(p => p.Add(c => c.UserId, routeUserId));

        _profileReadService.LastIncludePrivate.Should().Be(expectedIncludePrivate);
    }

    // ── Tab behavior ───────────────────────────────────────────────────────────────

    [Fact]
    public void ExploreTab_RendersExploreComposite_HidesAutomaticControlsAndDeck()
    {
        IRenderedComponent<TreeSearchPage> cut = RenderStoryRootPage();

        cut.FindAll("button[role=tab]")[1].Click(); // Automatic → Explore

        cut.FindComponents<ExploreTab>().Should().ContainSingle();
        cut.FindComponents<DeepDiveTab>().Should().BeEmpty();
        cut.FindComponents<TreeSearchControls>().Should().BeEmpty();
        cut.FindComponents<StoryDeck>().Should().BeEmpty();
    }

    [Fact]
    public void DeepDiveTab_RendersDeepDiveComposite_HidesAutomaticControlsAndDeck()
    {
        IRenderedComponent<TreeSearchPage> cut = RenderStoryRootPage();

        cut.FindAll("button[role=tab]")[2].Click(); // Automatic → Deep Dive

        cut.FindComponents<DeepDiveTab>().Should().ContainSingle();
        cut.FindComponents<ExploreTab>().Should().BeEmpty();
        cut.FindComponents<TreeSearchControls>().Should().BeEmpty();
        cut.FindComponents<StoryDeck>().Should().ContainSingle("the panel's one card has a deck of its own")
            .Which.Instance.Stories.Should().ContainSingle(s => s.StoryId == 1);
    }

    [Fact]
    public void AutomaticTab_RendersControlsFilterPanelAndDeck()
    {
        IRenderedComponent<TreeSearchPage> cut = RenderStoryRootPage(MakeResult((2, 2, null)));

        cut.FindComponents<TreeSearchControls>().Should().ContainSingle();
        cut.FindComponents<ResultsFilterPanel>().Should().ContainSingle();
        cut.FindComponents<StoryDeck>().Should().ContainSingle();
    }

    // ── Results + degree badge ──────────────────────────────────────────────────────

    [Fact]
    public void Deck_RendersOneCardPerResultItem_WithDegreeBadge()
    {
        IRenderedComponent<TreeSearchPage> cut = RenderStoryRootPage(
            MakeResult((10, 2, null), (11, 4, null)));

        // Root header (StoryId 1) + two result cards = 3 StoryCards total.
        cut.FindComponents<StoryCard>().Should().HaveCount(3);
        cut.FindComponents<TreeSearchResultBadge>().Should().HaveCount(2,
            "one degree badge per result item, none for the root header");
        cut.Markup.Should().Contain("2nd-degree connection").And.Contain("4th-degree connection");
    }

    [Fact]
    public void ResultCapTruncated_ShowsFloodingIndicator()
    {
        TreeSearchListingResultDto result = MakeResult((10, 2, null)) with { ResultCapTruncated = true };
        IRenderedComponent<TreeSearchPage> cut = RenderStoryRootPage(result);

        cut.Markup.Should().Contain("Showing a sample of many connections");
    }

    // ── Controls Apply re-search ─────────────────────────────────────────────────────

    [Fact]
    public void ControlsApply_RunsAnotherSearch()
    {
        IRenderedComponent<TreeSearchPage> cut = RenderStoryRootPage();
        _treeSearchService.SearchCalls.Should().Be(1, "the page runs the initial traversal on load");

        cut.FindComponent<TreeSearchControls>().Find("button").Click();

        _treeSearchService.SearchCalls.Should().Be(2, "Apply re-runs the traversal with new controls");
    }

    // ── Controls from the address ────────────────────────────────────────────────────

    [Theory]
    [InlineData("degrees=8&edges=vouch,junk&sort=bydegree", 8, TreeSearchEdgeType.Vouch, TreeSearchSortOrder.ByDegree)]
    [InlineData("degrees=abc")]
    [InlineData("degrees=2.5")]
    [InlineData("degrees=99999999999")]
    [InlineData("degrees=0")]
    [InlineData("degrees=9")] // past what the search accepts
    [InlineData("edges=junk&sort=junk")]
    [InlineData("edges=99&sort=7")]
    public void AnAddress_SetsTheControls_AndAValueNoControlHas_CountsAsNone(
        string query, int degrees = 2, TreeSearchEdgeType? edge = null, TreeSearchSortOrder sort = TreeSearchSortOrder.Random)
    {
        Services.GetRequiredService<BunitNavigationManager>().NavigateTo($"/discover/story/1?{query}");

        TreeSearchControls controls = RenderStoryRootPage().FindComponent<TreeSearchControls>().Instance;

        controls.InitialMaxDegrees.Should().Be(degrees);
        controls.InitialEdgeTypes.Should().Equal(edge is { } only ? [only] : TreeSearchControls.DefaultEdgeTypes);
        controls.InitialSort.Should().Be(sort);
    }

    // ── The viewer's marks ───────────────────────────────────────────────────────────

    private static readonly UserStoryInteractionStateDto SavedForLater =
        UserStoryInteractionStateDto.AllFalse(1) with { IsReadItLater = true };

    private IRenderedComponent<TreeSearchPage> RenderStoryRootPageSignedIn(TreeSearchListingResultDto? result = null)
    {
        _auth.SetAuthorized("User9").SetClaims(new Claim(ClaimTypes.NameIdentifier, "9"));
        return RenderStoryRootPage(result);
    }

    private static List<bool> SavedForLaterOn(IRenderedComponent<TreeSearchPage> cut, int storyId) =>
        [.. cut.FindComponents<StoryCard>().Where(c => c.Instance.Story.StoryId == storyId)
            .Select(c => c.Find("button[aria-label='Read It Later']").HasAttribute("aria-pressed"))];

    [Fact]
    public async Task ADeepDivesCardOfTheRoot_AndTheRootsOwn_ShowTheSameMarks()
    {
        _fakeUsiService.States[1] = SavedForLater;
        IRenderedComponent<TreeSearchPage> cut = RenderStoryRootPageSignedIn();
        SavedForLaterOn(cut, 1).Should().Equal([true], "the root's card stands alone over the Automatic tab");

        cut.FindAll("button[role=tab]")[2].Click();
        SavedForLaterOn(cut, 1).Should().Equal(true, true);

        await cut.FindComponents<StoryCard>()[0].Find("button[aria-label='Read It Later']").ClickAsync(new());
        SavedForLaterOn(cut, 1).Should().Equal([false, false], "saved from the root's card");

        await cut.FindComponents<StoryCard>()[1].Find("button[aria-label='Read It Later']").ClickAsync(new());
        SavedForLaterOn(cut, 1).Should().Equal([true, true], "saved from the tab's");
    }

    [Theory]
    [InlineData("older")] // than the save
    [InlineData("failed")]
    [InlineData("failed before the press")]
    public async Task AMarkMadeOnTheRootsCardBeforeItsMarksWereRead_ShowsWithTheOthers(string firstRead)
    {
        UserStoryInteractionStateDto before = UserStoryInteractionStateDto.AllFalse(1) with { IsFavorite = true };
        TaskCompletionSource answer = new();
        _fakeUsiService.StateReads.Enqueue(answer.Task);
        IRenderedComponent<TreeSearchPage> cut = RenderStoryRootPageSignedIn();
        IRenderedComponent<StoryCard> card = cut.FindComponent<StoryCard>();
        if (firstRead == "failed before the press")
        {
            await cut.InvokeAsync(() => answer.SetException(new TimeoutException()));
            cut.Markup.Should().Contain(ExceptionPresenter.GenericMessage);
        }

        _fakeUsiService.States[1] = before with { IsReadItLater = true }; // as the server has them once the press is saved
        await card.Find("button[aria-label='Read It Later']").ClickAsync(new());
        _fakeUsiService.States[1] = before;
        if (firstRead == "failed") await cut.InvokeAsync(() => answer.SetException(new TimeoutException()));
        else await cut.InvokeAsync(() => answer.TrySetResult());

        card.Instance.UserStoryInteractionState.Should().Be(before with { IsReadItLater = true });
        card.Find("button[aria-label='Read It Later']").HasAttribute("aria-pressed").Should().BeTrue();
        cut.Markup.Should().NotContain(ExceptionPresenter.GenericMessage);
    }

    [Fact]
    public async Task AReadItLaterFromExploresRecommendation_ShowsOnTheRootsCard()
    {
        _manualTree.StoryResult = new ManualTreeNeighborsDto
        {
            RecommendationFamily = new ManualTreeSectionDto<ManualTreeRecItemDto>(
                [new ManualTreeRecItemDto(MakeRec(4, 1, MakeUser(20)), MakeStory(1))], 1),
        };
        IRenderedComponent<TreeSearchPage> cut = RenderStoryRootPageSignedIn();
        SavedForLaterOn(cut, 1).Should().Equal(false);
        cut.FindAll("button[role=tab]")[1].Click();

        await cut.Find("[aria-label='Save this story to Read It Later']").ClickAsync(new());

        SavedForLaterOn(cut, 1).Should().Equal(true);
    }

    [Fact]
    public void AMarkMadeJustBeforeAnotherTabIsOpened_StillShowsOnTheResultsAfterwards()
    {
        IRenderedComponent<TreeSearchPage> cut = RenderStoryRootPageSignedIn(MakeResult((10, 2, null)));
        _ = cut.FindComponents<StoryCard>()[1].Find("button[aria-label='Read It Later']").ClickAsync(new());

        cut.FindAll("button[role=tab]")[2].Click(); // the card goes before its press was sent, and sends it then
        cut.FindAll("button[role=tab]")[0].Click();

        _fakeUsiService.SetStateCalls.Should().ContainSingle().Which.StoryId.Should().Be(10);
        SavedForLaterOn(cut, 10).Should().Equal(true);
    }

    // Mutation sanity: switching tabs changes which components render.
    [Fact]
    public void MutationSanity_SwitchingToExplore_RemovesDeck()
    {
        IRenderedComponent<TreeSearchPage> cut = RenderStoryRootPage(MakeResult((10, 2, null)));

        cut.FindComponents<StoryDeck>().Should().ContainSingle();

        cut.FindAll("button[role=tab]")[1].Click();

        cut.FindComponents<StoryDeck>().Should().BeEmpty();
    }
}

/// <summary>
/// Configurable <see cref="ITreeSearchReadService"/> fake: <see cref="SearchAsync"/> returns the
/// settable <see cref="Result"/> and counts calls; <see cref="TraverseAsync"/> is not exercised
/// by the page and returns an empty result.
/// </summary>
internal sealed class FakeTreeSearchReadService : ITreeSearchReadService
{
    public TreeSearchListingResultDto Result { get; set; } = new()
    {
        Items = [],
        DegreesReached = 0,
        ResultCapTruncated = false,
    };

    public int SearchCalls { get; private set; }

    public Task<TreeSearchResultDto> TraverseAsync(TreeSearchRequest request, CancellationToken ct = default) =>
        Task.FromResult(new TreeSearchResultDto { Hits = [], DegreesReached = 0, ResultCapTruncated = false });

    public Task<TreeSearchListingResultDto> SearchAsync(
        TreeSearchRequest request, StoryFilterDto filter, CancellationToken ct = default)
    {
        SearchCalls++;
        return Task.FromResult(Result);
    }
}
