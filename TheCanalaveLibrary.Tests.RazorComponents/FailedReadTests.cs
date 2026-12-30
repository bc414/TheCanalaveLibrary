using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.LateAnswerTests;
using static TheCanalaveLibrary.Tests.RazorComponents.SecondPressTests;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// A page turn, a filter, a search or another press that reads something, and whose read fails, says so at the control
/// that was pressed, and leaves the page as it was: what it showed, the page and the filter that came in, and what was
/// typed. Caught nowhere, the failure put the error boundary's message in place of all of it. Each case fails the read
/// once at the <see cref="AnswerDesk"/>, which throws what no handler caught, and presses again, whose answer takes the
/// message away. <c>UncaughtRefusalTests</c> finds the handler that forgets; here is what the page then shows, and what
/// a page turn shows while its read is on its way.
/// Tier: RazorComponents (bUnit).
/// </summary>
public class FailedReadTests
{
    /// <param name="Read">The read that fails.</param>
    /// <param name="At">The component that has to say so.</param>
    public sealed record Case(Type Component, Route Parameters, string Read, Type At, Action<IRenderedComponent<DynamicComponent>> Act,
        params Action<IRenderedComponent<DynamicComponent>>[] Before)
    {
        /// <summary>The press changes the control itself, as a tick does, and that stays.</summary>
        public bool ChangesTheControl { get; init; }

        /// <summary>The same press cannot be made twice: the message offers to.</summary>
        public bool OffersRetry { get; init; }

        public override string ToString() => $"{Component.Name} {Read} at {At.Name}";
    }

    private static readonly Route TreeTab = new() { ["RootUser"] = new UserCardDto(7, "Root", null, null, []), ["CurrentUserId"] = AnswerDesk.Viewer };

    private static readonly Action<IRenderedComponent<DynamicComponent>> TurnThePage = cut =>
        cut.FindComponent<PaginationControls>().FindButton("2").Click();

    // Typed and applied, as the reader's own words have to stay.
    private static readonly Action<IRenderedComponent<DynamicComponent>> ApplyAFilter = cut =>
    {
        cut.Find("#rfp-text-query").Input("typed");
        cut.Find("#rfp-apply").Click();
    };

    private static readonly Action<IRenderedComponent<DynamicComponent>> SearchNames = cut => cut.Find("input[type=search]").Change("typed");

    private static readonly Action<IRenderedComponent<DynamicComponent>> SortByDate = cut =>
    {
        cut.Find("#rfp-sort").Change(((short)DefaultSortOrder.DatePublished).ToString());
        cut.Find("#rfp-apply").Click();
    };

    private static Action<IRenderedComponent<DynamicComponent>> ReplyToTheFirst => Raise<CommentItem>(c => c.OnReply.InvokeAsync(c.Comment.CommentId));

    public static TheoryData<Case> Cases()
    {
        Type pager = typeof(PaginationControls), panel = typeof(ResultsFilterPanel);
        Route profile(string tab) => new() { ["UserId"] = 7, ["Tab"] = tab };
        Route axis = new() { ["AxisSlug"] = "characters" };
        Route shelf = new() { ["Tab"] = "favorites" };
        Route root = new() { ["UserId"] = 7 };
        return
        [
            new(typeof(NewsPage), [], nameof(IBlogPostReadService.GetSiteAnnouncementsAsync), pager, TurnThePage),
            new(typeof(GroupsPage), [], nameof(IGroupReadService.GetListingsAsync), pager, TurnThePage),
            new(typeof(BookshelvesPage), shelf, nameof(IStoryReadService.GetListingsAsync), pager, TurnThePage),
            new(typeof(BookshelvesPage), shelf, nameof(IStoryReadService.GetListingsAsync), panel, ApplyAFilter),
            new(typeof(ProfilePage), profile("favorites"), nameof(IStoryReadService.GetListingsAsync), pager, TurnThePage),
            new(typeof(ProfilePage), profile("favorites"), nameof(IStoryReadService.GetGatedCardsAsync), panel, ApplyAFilter),
            new(typeof(ProfilePage), profile("blog"), nameof(IBlogPostReadService.GetByAuthorAsync), pager, TurnThePage),
            new(typeof(CommentSection), new() { ["GroupId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer },
                nameof(ICommentReadService.GetGroupCommentsAsync), pager, TurnThePage, ReplyToTheFirst),
            new(typeof(SearchPage), [], nameof(IStoryReadService.GetRandomBatchAsync), panel, ApplyAFilter),
            new(typeof(SearchPage), [], nameof(IStoryReadService.GetListingsAsync), panel, SortByDate),
            new(typeof(SearchPage), [], nameof(IStoryReadService.GetListingsAsync), pager, TurnThePage, SortByDate),
            new(typeof(SearchPage), [], nameof(IStoryReadService.GetRandomBatchAsync), typeof(SearchPage), Press("Give me more")),
            new(typeof(RelatedStoriesSection), new() { ["StoryId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer },
                nameof(ICoOccurrenceReadService.GetAlsoRecommendedAsync), typeof(RelatedStoriesSection), cut => cut.Find("input").Change(true))
                { ChangesTheControl = true, OffersRetry = true },
            new(typeof(TreeSearchPage), root, nameof(ITreeSearchReadService.SearchAsync), panel, ApplyAFilter),
            new(typeof(TreeSearchPage), root, nameof(ITreeSearchReadService.SearchAsync), typeof(TreeSearchControls), Press("Apply")),
            new(typeof(ExploreTab), TreeTab, nameof(IManualTreeSearchReadService.GetUserNeighborsAsync), typeof(ExploreTab),
                cut => cut.FindComponent<ManualTreeEdgeToggles>().Find("input").Change(false)) { ChangesTheControl = true, OffersRetry = true },
            new(typeof(ExploreTab), TreeTab, nameof(IManualTreeSearchReadService.GetUserNeighborsAsync), typeof(ExploreTab), Click("#explore-apply-filters")),
            new(typeof(ExploreTab), new()
                {
                    ["RootStory"] = new StoryListingDto(7, "Root", null, null, 1, "Author", 100, StoryStatusEnum.InProgress, Rating.T, new(2026, 1, 1), []),
                    ["CurrentUserId"] = AnswerDesk.Viewer,
                },
                nameof(IManualTreeSearchReadService.GetStoryNeighborsAsync), typeof(ExploreTab),
                cut => cut.FindAll("section").Single(s => s.TextContent.Contains("Favorited by")).QuerySelectorAll("button").Last().Click()), // its Show more
            new(typeof(FanonAxisPage), axis, nameof(IFanonReadService.GetGroupsAsync), pager, TurnThePage),
            new(typeof(FanonAxisPage), axis, nameof(IFanonReadService.GetGroupsAsync), typeof(FanonAxisPage), SearchNames)
                { ChangesTheControl = true, OffersRetry = true }, // the browser raises no second change for the same text
            new(typeof(FanonAxisPage), axis, nameof(IFanonReadService.GetGroupStoriesAsync), typeof(FanonAxisPage), cut => cut.Find("button.text-left").Click()),
            new(typeof(StoryViewStats), new() { ["StoryId"] = 7 }, nameof(IStoryReadService.GetStoryTotalViewsAsync), typeof(StoryViewStats), Press("View stats")),
        ];
    }

    [Theory]
    [MemberData(nameof(Cases), DisableDiscoveryEnumeration = true)]
    public async Task AReadThatFails_SaysSoAtTheControlPressed_AndLeavesThePage(Case @case)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(@case.Component, @case.Parameters);
        await desk.SettleAsync();
        foreach (Action<IRenderedComponent<DynamicComponent>> step in @case.Before)
        {
            step(cut);
            await desk.SettleAsync();
        }
        string before = ShownBut(cut, @case.ChangesTheControl);
        string lastRead() => Regex.Replace(desk.Calls.Last(c => c.StartsWith($"{@case.Read}(")), @"RandomSeed = \d+", "");
        TimeoutException fault = new();
        desk.RefuseNext(@case.Read, fault);

        @case.Act(cut);
        await desk.SettleAsync(); // throws what no handler caught

        IElement alert = cut.FindAll("[role='alert']").Should().ContainSingle().Which;
        alert.TextContent.Should().Contain(ExceptionPresenter.GenericMessage);
        cut.FindComponents<IComponent>().Single(c => c.Instance.GetType() == @case.At).Markup.Should().Contain("role=\"alert\"");
        desk.Log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && ReferenceEquals(e.Exception, fault));
        ShownBut(cut, @case.ChangesTheControl).Should().Be(before);
        string failed = lastRead();

        (@case.OffersRetry ? Press("Try again") : @case.Act)(cut);
        await desk.SettleAsync();

        cut.FindAll("[role='alert']").Should().BeEmpty();
        lastRead().Should().Be(failed, "it asks for the same again");
    }

    public static IEnumerable<object[]> PageTurns() =>
        Cases().Cast<object[]>().Where(row => ((Case)row[0]).At == typeof(PaginationControls));

    [Theory]
    [MemberData(nameof(PageTurns), DisableDiscoveryEnumeration = true)]
    public async Task APageTurn_ShowsOnThePagerFromThePressOn_AndLeavesTheRowsUntilTheNextAreThere(Case @case)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(@case.Component, @case.Parameters);
        await desk.SettleAsync();
        foreach (Action<IRenderedComponent<DynamicComponent>> step in @case.Before)
        {
            step(cut);
            await desk.SettleAsync();
        }
        string rows()
        {
            IDocument page = new HtmlParser().ParseDocument(AnswerDesk.Shows(cut));
            page.QuerySelector("[aria-label='Next page']")!.ParentElement!.ParentElement!.Remove();
            return page.Body!.InnerHtml;
        }
        string before = rows();
        desk.HoldNext(@case.Read);

        @case.Act(cut);
        await desk.SettleAsync();

        cut.FindComponent<PaginationControls>().Find("[aria-current='page']").TextContent.Trim().Should().Be("2");
        rows().Should().Be(before);
        await desk.ReleaseAsync();
        cut.FindComponent<PaginationControls>().Find("[aria-current='page']").TextContent.Trim().Should().Be("2");
    }

    /// <summary>The page without what the press itself changes, nor what a message adds.</summary>
    private static string ShownBut(IRenderedComponent<DynamicComponent> cut, bool changesTheControl)
    {
        IDocument page = new HtmlParser().ParseDocument(AnswerDesk.Shows(cut));
        foreach (IElement alert in page.QuerySelectorAll("[role='alert']").ToArray()) alert.ParentElement!.Remove();
        if (changesTheControl)
            foreach (IElement control in page.QuerySelectorAll("label, input").ToArray()) control.Remove();
        foreach (IElement picked in page.QuerySelectorAll("#rfp-text-query, #rfp-sort").ToArray()) picked.Remove();
        return Regex.Replace(page.Body!.InnerHtml, @"\s+", " ");
    }

    [Fact]
    public async Task APageTurn_AfterAFilterThatFailed_IsOfTheStoriesShown()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(BookshelvesPage), new Route { ["Tab"] = "favorites" });
        await desk.SettleAsync();
        desk.RefuseNext(nameof(IStoryReadService.GetListingsAsync), new TimeoutException());
        ApplyAFilter(cut);
        await desk.SettleAsync();

        TurnThePage(cut);
        await desk.SettleAsync();

        StoryFilterDto read = desk.Arguments.OfType<StoryFilterDto>().Last();
        (read.TextQuery, read.Page).Should().Be((null, 2), "the stories shown did not come in the filter that failed");
        cut.Find("#rfp-text-query").GetAttribute("value").Should().Be("typed");
    }

    [Theory]
    [InlineData(typeof(BookshelvesPage), nameof(IStoryReadService.GetListingsAsync))]
    [InlineData(typeof(ProfilePage), nameof(IStoryReadService.GetListingsAsync))]
    [InlineData(typeof(FanonAxisPage), nameof(IFanonReadService.GetGroupsAsync))]
    public async Task APageTurnedWhileAFilterIsOnItsWay_LeavesTheFilterToBeShown(Type page, string read)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, page == typeof(FanonAxisPage) ? new Route { ["AxisSlug"] = "characters" }
            : page == typeof(ProfilePage) ? new Route { ["UserId"] = 7, ["Tab"] = "favorites" } : new Route { ["Tab"] = "favorites" });
        await desk.SettleAsync();
        string before = ShownBut(cut, changesTheControl: true);
        desk.HoldNext(read);
        (page == typeof(FanonAxisPage) ? SearchNames : ApplyAFilter)(cut);
        await desk.SettleAsync();

        TurnThePage(cut);
        await desk.SettleAsync();
        await desk.ReleaseAsync();

        desk.Calls.Count(c => c.StartsWith($"{read}(")).Should().Be(2, "the first and the filter's");
        cut.FindComponent<PaginationControls>().Instance.CurrentPage.Should().Be(1);
        TurnThePage(cut);
        await desk.SettleAsync();
        ShownBut(cut, changesTheControl: true).Should().NotBe(before, "the filtered list's pages can be turned");
    }

    // On a circuit a press can reach the page before its browser has the tab opened since.
    [Theory]
    [InlineData(typeof(BookshelvesPage), "following")]
    [InlineData(typeof(ProfilePage), "authored")]
    [InlineData(typeof(ProfilePage), "blog")]
    public async Task APressOnTheTabJustLeft_LeavesTheNextOneToBeShown(Type page, string next)
    {
        await using AnswerDesk desk = new();
        Route at(string tab) => page == typeof(ProfilePage) ? new() { ["UserId"] = 7, ["Tab"] = tab } : new() { ["Tab"] = tab };
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, at("favorites"));
        await desk.SettleAsync();
        EventCallback<int> turn = cut.FindComponent<PaginationControls>().Instance.OnPageChanged;
        EventCallback<StoryFilterDto> apply = cut.FindComponent<ResultsFilterPanel>().Instance.OnSearch;
        AnswerDesk.Move(cut, at(next));

        _ = cut.InvokeAsync(() => turn.InvokeAsync(2));
        _ = cut.InvokeAsync(() => apply.InvokeAsync(new StoryFilterDto { TextQuery = "left" }));
        await desk.SettleAsync();

        cut.FindComponent<PaginationControls>().Instance.CurrentPage.Should().Be(1);
        desk.Arguments.OfType<StoryFilterDto>().Should().NotContain(f => f.TextQuery == "left");
    }

    [Fact]
    public async Task AFilterAppliedBeforeDiscoverHasStories_ThatFails_LeavesThemToBeReadAgain()
    {
        await using AnswerDesk desk = new();
        desk.HoldNext(nameof(IStoryReadService.GetRandomBatchAsync));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SearchPage), new Route());
        await desk.SettleAsync();
        desk.RefuseNext(nameof(IStoryReadService.GetRandomBatchAsync), new TimeoutException());
        ApplyAFilter(cut);
        await desk.SettleAsync();
        await desk.ReleaseAsync();

        cut.FindComponents<StoryCard>().Should().BeEmpty();
        cut.Markup.Should().NotContain("No stories found");
        cut.FindAll("[role='alert']").Should().ContainSingle();
        Press("Try again")(cut);
        await desk.SettleAsync();

        cut.FindComponents<StoryCard>().Should().NotBeEmpty();
        cut.FindAll("[role='alert']").Should().BeEmpty();
    }

    // The stories of a full load are there before the viewer's marks on them, and so is the panel.
    [Theory]
    [InlineData(typeof(SearchPage), nameof(IStoryReadService.GetListingsAsync))]
    [InlineData(typeof(TreeSearchPage), nameof(ITreeSearchReadService.SearchAsync))]
    public async Task AFilterThatFails_BeforeTheMarksOfAFullLoadAreThere_LeavesItsStories_TheirFilterAndTheirMarks(Type page, string read)
    {
        Route route = page == typeof(TreeSearchPage) ? new() { ["UserId"] = 7 } : [];
        UserSettingsDto byDate = await new FakeUserSettingsService { DefaultSearchSort = DefaultSortOrder.DatePublished, DefaultPaginationSize = 30 }.GetMySettingsAsync();
        AnswerDesk open()
        {
            AnswerDesk desk = new(services => services.AddSupplyValueFromPersistentComponentStateProvider());
            desk.Answers[nameof(IUserSettingsService.GetMySettingsAsync)] = byDate;
            return desk;
        }
        await using AnswerDesk prerender = open(), desk = open();
        IRenderedComponent<DynamicComponent> prerendered = prerender.Open(page, route);
        await prerender.SettleAsync();
        await desk.RestoreDeclarativeStateAsync(prerendered.Instance.Instance!);
        desk.HoldNext(nameof(IUserStoryInteractionReadService.GetStatesByStoryIdsAsync));
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, route);
        await desk.SettleAsync();
        desk.Held.Should().NotBeNull();
        desk.RefuseNext(read, new TimeoutException());

        ApplyAFilter(cut);
        await desk.SettleAsync();
        cut.FindComponent<ResultsFilterPanel>().Markup.Should().Contain("role=\"alert\"");
        await desk.ReleaseAsync();

        ShownBut(cut, changesTheControl: false).Should().Be(ShownBut(prerendered, changesTheControl: false));
        if (page != typeof(SearchPage)) return;
        TurnThePage(cut);
        await desk.SettleAsync();
        StoryFilterDto turned = desk.Arguments.OfType<StoryFilterDto>().Last(), first = prerender.Arguments.OfType<StoryFilterDto>().Last();
        (turned.Page, turned.TextQuery, turned.PageSize).Should().Be((2, null, 30));
        turned.ExcludedInteractions.Should().NotBeEmpty().And.Equal(first.ExcludedInteractions);
    }

    /// <summary>The address as a browser's: it changes only once the browser has reported the move, on the circuit a
    /// round trip later. bUnit's own changes at once.</summary>
    private sealed class BrowserAddress : NavigationManager
    {
        private readonly Queue<string> _moves = new();

        public BrowserAddress() => Initialize("http://localhost/", "http://localhost/discover/user/7");

        protected override void NavigateToCore(string uri, NavigationOptions options) => _moves.Enqueue(uri);

        public void Report()
        {
            while (_moves.TryDequeue(out string? uri))
            {
                Uri = ToAbsoluteUri(uri).AbsoluteUri;
                NotifyLocationChanged(isInterceptedLink: false);
            }
        }
    }

    private static readonly Action<IRenderedComponent<DynamicComponent>> SortByDegree = cut =>
    {
        cut.Find("#tsc-sort").Change("1");
        cut.FindComponent<TreeSearchControls>().FindButton("Apply").Click();
    };

    /// <param name="overtakes">The search that fails was applied while another one, by the controls, was on its way.</param>
    /// <param name="reported">The browser reports the address the controls ask for before the search fails.</param>
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(false, true, false)]
    public async Task AnAppliedSearchThatFailed_IsClaimedNeitherByTheAddress_NorByThePanelsOpenedAnew(bool filters, bool overtakes, bool reported)
    {
        BrowserAddress browser = new();
        await using AnswerDesk desk = new(s => s.AddSingleton<NavigationManager>(browser));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(TreeSearchPage), new Route { ["UserId"] = 7 });
        await desk.SettleAsync();
        (string before, string address) = (AnswerDesk.Shows(cut), browser.Uri);
        if (overtakes)
        {
            desk.HoldNext(nameof(ITreeSearchReadService.SearchAsync));
            SortByDegree(cut);
            if (reported) await cut.InvokeAsync(browser.Report);
            await desk.SettleAsync();
        }
        desk.RefuseNext(nameof(ITreeSearchReadService.SearchAsync), new TimeoutException());
        if (filters) ApplyAFilter(cut);
        else
        {
            cut.Find("#tsc-degrees").Input("3");
            SortByDegree(cut);
        }
        if (reported) await cut.InvokeAsync(browser.Report);
        if (reported && (overtakes || !filters)) browser.Uri.Should().NotBe(address);
        await desk.SettleAsync();
        if (overtakes) await desk.ReleaseAsync();
        await cut.InvokeAsync(browser.Report);

        cut.FindAll("[role='alert']").Should().ContainSingle();
        Raise<TreeSearchTabStrip>(t => t.OnTabChanged.InvokeAsync(TreeSearchTab.DeepDive))(cut);
        await desk.SettleAsync();
        Raise<TreeSearchTabStrip>(t => t.OnTabChanged.InvokeAsync(TreeSearchTab.Automatic))(cut);
        await desk.SettleAsync();

        AnswerDesk.Shows(cut).Should().Be(before);
        browser.Uri.Should().Be(address);
    }

    [Fact]
    public async Task AnAppliedSearchThatFails_OnceThePageWasLeft_LeavesTheAddressGoneOnTo()
    {
        BrowserAddress browser = new();
        await using AnswerDesk desk = new(s => s.AddSingleton<NavigationManager>(browser));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(TreeSearchPage), new Route { ["UserId"] = 7 });
        await desk.SettleAsync();
        desk.HoldNext(nameof(ITreeSearchReadService.SearchAsync), new TimeoutException());
        SortByDegree(cut);
        await desk.SettleAsync();
        browser.NavigateTo("/news");
        await cut.InvokeAsync(browser.Report);
        cut.Render(p => p.Add(c => c.Type, typeof(NewsPage)).Add(c => c.Parameters, new Dictionary<string, object>()));

        await desk.ReleaseAsync();
        await cut.InvokeAsync(browser.Report);

        browser.Uri.Should().Be("http://localhost/news");
    }

    [Fact]
    public async Task AnAutomaticSearchThatFails_AfterItsTabWasLeft_SaysSoWhereItsStoriesWouldBe()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(TreeSearchPage), new Route { ["UserId"] = 7 });
        await desk.SettleAsync();
        desk.HoldNext(nameof(ITreeSearchReadService.SearchAsync), new TimeoutException());
        ApplyAFilter(cut);
        await desk.SettleAsync();
        Raise<TreeSearchTabStrip>(t => t.OnTabChanged.InvokeAsync(TreeSearchTab.DeepDive))(cut);
        Raise<TreeSearchTabStrip>(t => t.OnTabChanged.InvokeAsync(TreeSearchTab.Automatic))(cut);
        await desk.ReleaseAsync();

        cut.FindAll("[role='alert']").Should().ContainSingle();
        Press("Try again")(cut);
        await desk.SettleAsync();

        desk.Arguments.OfType<StoryFilterDto>().Last().TextQuery.Should().Be("typed");
        cut.FindComponents<StoryCard>().Should().HaveCount(2);
    }

    // Another node's connections are no connections of the one selected: they do not stay beside it.
    [Theory]
    [InlineData(typeof(ExploreTab))]
    [InlineData(typeof(DeepDiveTab))]
    public async Task ANodeWhoseConnectionsCannotBeRead_SaysSoOnTheTab_AndIsReadAgain(Type tab)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(tab, TreeTab);
        await desk.SettleAsync();
        desk.RefuseNext(nameof(IManualTreeSearchReadService.GetUserNeighborsAsync), new TimeoutException());

        Raise<ManualTreeCanvas>(c => c.OnNodeClicked.InvokeAsync(c.Root))(cut);
        await desk.SettleAsync();

        cut.FindAll("[role='alert']").Should().ContainSingle();
        cut.FindComponents<ManualTreeCanvas>().Should().ContainSingle();
        if (tab == typeof(ExploreTab)) cut.FindComponents<StoryCard>().Should().BeEmpty();
        Press("Try again")(cut);
        await desk.SettleAsync();

        cut.FindAll("[role='alert']").Should().BeEmpty();
        desk.Calls.Count(c => c.StartsWith(nameof(IManualTreeSearchReadService.GetUserNeighborsAsync))).Should().Be(3);
    }

    [Fact]
    public async Task ExploresNextPage_AfterAToggleThatFailed_IsOfTheResultsShown()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ExploreTab), TreeTab);
        await desk.SettleAsync();
        desk.RefuseNext(nameof(IManualTreeSearchReadService.GetUserNeighborsAsync), new TimeoutException());
        cut.FindComponent<ManualTreeEdgeToggles>().Find("input").Change(false);
        await desk.SettleAsync();
        desk.Answers[nameof(IManualTreeSearchReadService.GetUserNeighborsAsync)] = new ManualTreeNeighborsDto();

        cut.FindAll("button").First(b => b.TextContent.Contains("Show more")).Click();
        await desk.SettleAsync();

        UserNeighborsRequest read = desk.Arguments.OfType<UserNeighborsRequest>().Last();
        (read.IncludeRecommendations, read.RecommendationsPage, read.FavoritesPage).Should().Be((true, 2, 1));
    }

    [Fact]
    public async Task ExploresShowMore_PressedAgainOnItsWay_StillSaysThatItFailed()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ExploreTab), TreeTab);
        await desk.SettleAsync();
        desk.HoldNext(nameof(IManualTreeSearchReadService.GetUserNeighborsAsync), new TimeoutException());
        void showMore() => cut.FindAll("button").First(b => b.TextContent.Contains("Show more")).Click();
        showMore();
        await desk.SettleAsync();
        showMore();
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        cut.FindAll("[role='alert']").Should().ContainSingle();
        desk.Calls.Count(c => c.StartsWith(nameof(IManualTreeSearchReadService.GetUserNeighborsAsync))).Should().Be(2);
    }

    [Fact]
    public async Task AFanonGroupOpenedAnew_WhileItsFirstReadFails_ShowsItsStories()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(FanonAxisPage), new Route { ["AxisSlug"] = "characters" });
        await desk.SettleAsync();
        desk.HoldNext(nameof(IFanonReadService.GetGroupStoriesAsync), new TimeoutException());
        void press() => cut.Find("button.text-left").Click();
        press();
        press();
        press();

        await desk.ReleaseAsync();

        cut.FindAll("a[href^='/story/']").Should().NotBeEmpty();
        cut.FindAll("[role='alert']").Should().BeEmpty();
    }

    [Fact]
    public async Task ASpotlightsPickedStory_WhoseRecommendationsCannotBeRead_StaysPicked()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SpotlightRedemptionPage), new Route());
        await desk.SettleAsync();
        desk.RefuseNext(nameof(IRecommendationReadService.GetForStoryAsync), new TimeoutException());

        Raise<StoryTitlePicker>(p => p.OnStorySelected.InvokeAsync(new(1, "A story", "author")))(cut);
        await desk.SettleAsync();

        cut.FindAll("[role='alert']").Should().ContainSingle();
        cut.Markup.Should().Contain("A story").And.NotContain("has no recommendations yet");
        Press("Try again")(cut);
        await desk.SettleAsync();

        cut.FindAll("[role='alert']").Should().BeEmpty();
        cut.FindAll("[name='spotlight-rec']").Should().HaveCount(3, "none, and the story's two");
    }

    [Theory]
    [InlineData(nameof(IMessagingReadService.GetConversationsAsync))]
    [InlineData(nameof(IMessagingWriteService.MarkConversationReadAsync))]
    public async Task AConversationThatIsRead_IsShown_ThoughTheListBesideItCannotBeBroughtUpToDate(string read)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(MessagesPage), new Route { ["ConversationId"] = null });
        await desk.SettleAsync();
        desk.RefuseNext(read, new TimeoutException());

        AnswerDesk.Move(cut, new Route { ["ConversationId"] = 7 });
        await desk.SettleAsync();

        cut.FindComponents<MessageItem>().Should().NotBeEmpty();
        cut.FindComponents<ConversationListItem>().Should().NotBeEmpty();
        cut.FindAll("[role='alert']").Should().ContainSingle().Which.TextContent.Should().Contain("The conversation list is out of date").And.NotContain("went through");
    }

    // The bell shares one boundary with the header's other menus.
    [Theory]
    [InlineData(nameof(INotificationReadService.GetUnreadCountAsync))]
    [InlineData(nameof(INotificationReadService.GetNotificationsAsync))]
    public async Task ABellThatCannotReadItsNotifications_StandsAllTheSame_AndClaimsNothingAboutThem(string read)
    {
        await using AnswerDesk desk = new();
        desk.RefuseNext(read, new TimeoutException());
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(NotificationBell), new Route());
        Click("[aria-label='Notifications']")(cut);
        cut.Markup.Should().Contain("Loading…").And.NotContain("all caught up");
        cut.FindButton("Mark all read").HasAttribute("disabled").Should().BeTrue("none has been seen");
        await desk.SettleAsync();

        cut.Markup.Should().NotContain("all caught up");
        cut.FindAll("[role='alert']").Should().ContainSingle();
        desk.Log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error, "the closed bell shows nothing of it");
        Press("Try again")(cut);
        await desk.SettleAsync();

        cut.FindAll("[role='alert']").Should().BeEmpty();
        cut.FindComponents<NotificationItem>().Should().HaveCount(2);
    }

    [Fact]
    public async Task AnOriginalCharactersName_ThatCannotBeLookedUp_Stays_AndIsLookedUpAgain()
    {
        await using AnswerDesk desk = new();
        int lookups = 0;
        TagChipDto official = new() { TagId = 9, TagName = "Ash", TagTypeId = TagTypeEnum.Character };
        Route row = new()
        {
            ["Chip"] = new TagChipDto { TagId = 8, TagName = "Trainer", TagTypeId = TagTypeEnum.Character, AllowCustomName = true },
            ["Dto"] = new StoryCharacterDto { CharacterTagId = 8, IsOc = true, CustomName = "Ash" },
            ["OfficialNameLookup"] = (Func<string, Task<TagChipDto?>>)(_ =>
                ++lookups == 1 ? Task.FromException<TagChipDto?>(new TimeoutException()) : Task.FromResult<TagChipDto?>(official)),
        };
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CharacterEntry), row);

        cut.Find("input[type=text]").Change("Ash");

        cut.FindAll("[role='alert']").Should().ContainSingle().Which.TextContent.Should().Contain("It stays as you typed it.");
        cut.Find("input[type=text]").GetAttribute("value").Should().Be("Ash");
        Press("Try again")(cut);

        cut.FindAll("[role='alert']").Should().BeEmpty();
        cut.Markup.Should().Contain("is an official tag");
    }
}
