using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// A read that a page makes as it opens can fail long after the page is in use: a request is given up on after 100
/// seconds, and by then a comment, a filter or a story may be typed beside what is still loading. Such a failure takes
/// the place of what was read, by an error boundary around that part or by a message in it, and leaves the rest. Pages
/// were corrected for it twice (2026-12-23), so the first test finds each by itself: it opens every page, straight and
/// as a full load leaves it after its prerender, and the tree search's two tabs, and has each read fail in turn once
/// the others are answered. It does not see what else a press opens, as the recommendation box, what is kept on the
/// device, nor a page without a field or a button. Tier: RazorComponents (bUnit).
/// </summary>
public class FirstReadTests
{
    private const int Entity = 7;

    private static readonly TimeoutException GivenUpOn = new();

    // The reads whose failure still takes away something a reader could be using.
    private static readonly string[] Known =
    [
        // One tick box beside what is read, and a tick reads anew, which drops the failure of the read before it.
        "ModReportsPage GetReportQueueAsync",
        // The same, but its first read is not dropped yet.
        "RelatedStoriesSection GetAlsoFavoritedAsync", "RelatedStoriesSection GetAlsoRecommendedAsync",
        "RelatedStoriesSection GetDefaultExcludedInteractionsAsync", "RelatedStoriesSection GetListingsByIdsAsync",
        "RelatedStoriesSection GetStatesByStoryIdsAsync",
    ];

    [Fact]
    public async Task AFirstReadThatFailsLate_LeavesWhatElseThePageIsUsedFor()
    {
        HashSet<string> losing = [];
        int held = 0;
        foreach ((Type page, Route route) in Pages().Append((typeof(ExploreTab), TreeTab)).Append((typeof(DeepDiveTab), TreeTab)))
        {
            await using AnswerDesk prerender = Desk();
            IRenderedComponent<DynamicComponent> prerendered = prerender.Open(page, route);
            await prerender.SettleAsync();

            foreach (bool restored in new[] { false, true })
                for (int call = 1; ; call++, held++)
                {
                    await using AnswerDesk desk = Desk();
                    if (restored) await desk.RestoreDeclarativeStateAsync(prerendered.Instance.Instance!);
                    desk.HoldCall(call, GivenUpOn);
                    IRenderedComponent<DynamicComponent> cut = desk.Open(page, route);
                    await desk.SettleAsync();
                    if (desk.Held is null) break;

                    List<object> inUse = InUse(cut);
                    bool canBeUsed = inUse.Count > 0 || cut.FindAll("button").Count > 0;
                    bool stays;
                    try
                    {
                        await desk.ReleaseAsync();
                        stays = !inUse.Except(InUse(cut)).Any();
                    }
                    catch (TimeoutException) // reached the page's boundary, which would replace the page
                    {
                        stays = !canBeUsed;
                    }
                    if (!stays) losing.Add($"{desk.HeldBy!.Name} {desk.Held}");
                }
        }

        held.Should().BeGreaterThan(100, "most pages read several things as they open");
        losing.Should().BeEquivalentTo(Known);
    }

    // ── What was read can be asked for again in its place ───────────────────────────

    public static TheoryData<Type, string, Route> Reads() => new()
    {
        { typeof(HomePage), nameof(IPollReadService.GetSitePollsAsync), [] },
        { typeof(HomePage), nameof(ISpotlightReadService.GetActiveSpotlightsAsync), [] },
        { typeof(MyListsPage), nameof(ICustomListReadService.GetMyListsAsync), [] },
        { typeof(PollsPage), nameof(IPollReadService.GetSitePollsAsync), [] },
        { typeof(BlogPostPage), nameof(ICommentReadService.GetBlogPostCommentsAsync), new Route { ["BlogPostId"] = Entity } },
        { typeof(StoryPage), nameof(IRecommendationReadService.GetForStoryAsync), new Route { ["StoryId"] = Entity } },
        { typeof(StoryEditorPage), nameof(IChapterReadService.GetChapterListAsync), new Route { ["StoryId"] = Entity } }, // the chapters' panel's
        { typeof(StoryEditorPage), nameof(IStoryArcReadService.GetArcsForStoryAsync), new Route { ["StoryId"] = Entity } },
        { typeof(SearchPage), nameof(IDiscoveryDefaultsReadService.GetDefaultExcludedInteractionsAsync), [] },
        { typeof(SearchPage), nameof(IStoryReadService.GetRandomBatchAsync), [] },
        { typeof(SearchPage), nameof(IUserStoryInteractionReadService.GetStatesByStoryIdsAsync), [] },
        { typeof(SearchPage), nameof(ISavedTagSelectionReadService.GetPublicSelectionByIdAsync), new Route { ["SelectionId"] = Entity } },
        { typeof(TreeSearchPage), nameof(IStoryReadService.GetListingsByIdsAsync), new Route { ["StoryId"] = Entity } },
        { typeof(TreeSearchPage), nameof(IUserProfileReadService.GetProfileHeaderAsync), new Route { ["UserId"] = Entity } },
        { typeof(TreeSearchPage), nameof(IDiscoveryDefaultsReadService.GetDefaultExcludedInteractionsAsync), new Route { ["UserId"] = Entity } },
        { typeof(TreeSearchPage), nameof(ITreeSearchReadService.SearchAsync), new Route { ["UserId"] = Entity } },
        { typeof(ExploreTab), nameof(IDiscoveryDefaultsReadService.GetDefaultExcludedInteractionsAsync), TreeTab },
        { typeof(ExploreTab), nameof(IManualTreeSearchReadService.GetUserNeighborsAsync), TreeTab },
        { typeof(DeepDiveTab), nameof(IManualTreeSearchReadService.GetUserNeighborsAsync), TreeTab },
        { typeof(FanonAxisPage), nameof(IFanonReadService.GetGroupsAsync), new Route { ["AxisSlug"] = "characters" } },
        { typeof(ModSubmissionsPage), nameof(IModerationReadService.GetPendingSubmissionsAsync), [] },
        { typeof(ModUsersPage), nameof(IModerationReadService.GetReportQueueAsync), [] },
    };

    [Theory]
    [MemberData(nameof(Reads), DisableDiscoveryEnumeration = true)]
    public async Task TryAgain_ReadsItInItsPlace(Type page, string read, Route route)
    {
        await using AnswerDesk undisturbed = Desk();
        IRenderedComponent<DynamicComponent> direct = undisturbed.Open(page, route);
        await SettleDeviceAsync(undisturbed, direct);

        await using AnswerDesk desk = Desk();
        IRenderedComponent<DynamicComponent> cut = await OpenAndFailAsync(desk, page, read, route);
        cut.FindAll("[data-error-boundary]").Should().ContainSingle("the smoke tier finds a part that could not be read by it");
        desk.Log.Entries.Should().ContainSingle(e => e.Exception is TimeoutException);

        LateAnswerTests.Press("Try again")(cut);
        await SettleDeviceAsync(desk, cut);

        AnswerDesk.Shows(cut).Should().Be(AnswerDesk.Shows(direct));
    }

    [Theory]
    [InlineData(nameof(IExternalVerificationReadService.GetPendingAccountVerificationsAsync))]
    [InlineData(nameof(IExternalVerificationReadService.GetPendingLinkVerificationsAsync))]
    public async Task AnImportsQueueThatCannotBeRead_SaysSoInItsOwnPart_AndLeavesTheOtherAndTheStories(string read)
    {
        await using AnswerDesk undisturbed = Desk();
        IRenderedComponent<DynamicComponent> direct = undisturbed.Open(typeof(ModSubmissionsPage), new Route());
        await undisturbed.SettleAsync();
        string stories = AnswerDesk.Shows(direct);
        LateAnswerTests.Press("Imports")(direct);

        await using AnswerDesk desk = Desk();
        IRenderedComponent<DynamicComponent> cut = await OpenAndFailAsync(desk, typeof(ModSubmissionsPage), read, [],
            meanwhile: page => AnswerDesk.Shows(page).Should().Be(stories, "they do not wait for the imports"));
        AnswerDesk.Shows(cut).Should().Be(stories);

        LateAnswerTests.Press("Imports")(cut);
        cut.FindAll("section").Select(s => (Failed: s.QuerySelector("[data-error-boundary]") is not null, Rows: s.QuerySelectorAll("a").Length > 0))
            .Should().BeEquivalentTo([(true, false), (false, true)]);
        LateAnswerTests.Press("Try again")(cut);
        await desk.SettleAsync();

        AnswerDesk.Shows(cut).Should().Be(AnswerDesk.Shows(direct));
    }

    // The list is read as the page opens, and a user can be picked above it before it is there.
    [Fact]
    public async Task AUserPickedBeforeTheReportedUsersAreRead_IsShownWithoutThem_AndTheirFailureSaysSoOnTheLookUp()
    {
        await using AnswerDesk desk = Desk();
        desk.HoldNext(nameof(IModerationReadService.GetReportQueueAsync), GivenUpOn);
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModUsersPage), new Route { ["UserId"] = null });
        AnswerDesk.Move(cut, new Route { ["UserId"] = Entity });
        await desk.SettleAsync();
        LateAnswerTests.Press("Warn")(cut);
        cut.Find("textarea").Change("typed");

        await desk.ReleaseAsync();

        cut.Find("textarea").GetAttribute("value").Should().Be("typed");
        cut.FindAll("[role='alert']").Should().BeEmpty();

        AnswerDesk.Move(cut, new Route { ["UserId"] = null });
        cut.FindAll("[data-error-boundary]").Should().ContainSingle();
    }

    [Fact]
    public async Task ARecommendationTypedMeanwhile_Stays()
    {
        await using AnswerDesk desk = Desk();
        // Another member's story, so that the box is offered.
        IRenderedComponent<DynamicComponent> cut = await OpenAndFailAsync(desk, typeof(RecommendationSection),
            nameof(IRecommendationReadService.GetForStoryAsync),
            new Route { ["StoryId"] = Entity, ["StoryAuthorId"] = Entity, ["CurrentUserId"] = AnswerDesk.Viewer },
            meanwhile: LateAnswerTests.Press("Recommend this story"));

        cut.FindComponents<EditorView>().Should().ContainSingle();
        cut.Markup.Should().Contain(ExceptionPresenter.GenericMessage);
    }

    [Fact]
    public async Task APollTypedBeforeThePollsCouldNotBeRead_Stays_AndIsShownWithTheOthersOnceCreated()
    {
        await using AnswerDesk desk = Desk();
        IRenderedComponent<DynamicComponent> cut = await OpenAndFailAsync(desk, typeof(PollsPage), nameof(IPollReadService.GetSitePollsAsync), [],
            meanwhile: page =>
            {
                LateAnswerTests.Press("New Site Poll")(page);
                page.Find("input[maxlength='256']").Change("typed");
            });
        cut.Find("input[maxlength='256']").GetAttribute("value").Should().Be("typed");
        cut.FindAll("[data-error-boundary]").Should().ContainSingle();

        LateAnswerTests.Press("Create Poll")(cut);
        await desk.SettleAsync();

        cut.FindComponents<PollEditorForm>().Should().BeEmpty();
        cut.FindComponents<PollView>().Should().NotBeEmpty();
        cut.FindAll("[role='alert']").Should().BeEmpty();
    }

    [Fact]
    public async Task AListMadeAfterTheListsCouldNotBeRead_ShowsWithTheOthers()
    {
        await using AnswerDesk desk = Desk();
        IRenderedComponent<DynamicComponent> cut = await OpenAndFailAsync(desk, typeof(MyListsPage), nameof(ICustomListReadService.GetMyListsAsync), [],
            meanwhile: page => page.Find("[aria-label='New list name']").Input("typed"));
        cut.Find("[aria-label='New list name']").GetAttribute("value").Should().Be("typed");

        LateAnswerTests.Press("Create list")(cut);
        await desk.SettleAsync();

        cut.FindAll("a[href^='/lists/']").Should().NotBeEmpty();
        cut.Markup.Should().NotContain(ExceptionPresenter.GenericMessage);
    }

    [Fact]
    public async Task AChapterChange_AfterTheArcsCouldNotBeRead_LeavesTheEditorOpen()
    {
        await using AnswerDesk desk = Desk();
        IRenderedComponent<DynamicComponent> cut = await OpenAndFailAsync(desk, typeof(StoryEditorPage),
            nameof(IStoryArcReadService.GetArcsForStoryAsync), new Route { ["StoryId"] = Entity });

        LateAnswerTests.Raise<ChapterManagerPanel>(p => p.OnChaptersChanged.InvokeAsync())(cut);
        await desk.SettleAsync();

        cut.FindComponents<StoryPropertiesForm>().Should().ContainSingle();
        cut.FindAll("[data-error-boundary]").Should().ContainSingle();
    }

    // ── Discover ────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(nameof(IDiscoveryDefaultsReadService.GetDefaultExcludedInteractionsAsync))]
    [InlineData(nameof(ISavedTagSelectionReadService.GetPublicSelectionByIdAsync))]
    public async Task AFilterAppliedMeanwhile_KeepsItsStories(string read)
    {
        await using AnswerDesk desk = Desk();
        IRenderedComponent<DynamicComponent> cut = await OpenAndFailAsync(desk, typeof(SearchPage), read, new Route { ["SelectionId"] = Entity },
            meanwhile: ApplyTyped);

        cut.FindComponent<StoryDeck>().Instance.Stories.Should().NotBeEmpty();
        cut.Find("#rfp-text-query").GetAttribute("value").Should().Be("typed");
        cut.Markup.Should().NotContain(ExceptionPresenter.GenericMessage);
        desk.Log.Entries.Should().ContainSingle(e => e.Exception is TimeoutException);
    }

    private static readonly DiscoveryFilterSnapshot Kept =
        new("kept", [Entity], [], TagIncludeMode.And, [], [], [], DefaultSortOrder.DatePublished);

    [Theory]
    [InlineData(nameof(ITagReadService.GetTagChipsByIdsAsync), true)]
    [InlineData(nameof(IStoryReadService.GetListingsAsync), false)] // the kept filter's stories, in whose place it says so
    public async Task TheFilterKeptOnTheDevice_CanBeAskedForAgain(string read, bool storiesStay)
    {
        await using AnswerDesk desk = Desk();
        KeepFilter(desk);
        IRenderedComponent<DynamicComponent> cut = await OpenAndFailAsync(desk, typeof(SearchPage), read, []);
        cut.FindComponents<StoryDeck>().Should().HaveCount(storiesStay ? 1 : 0);

        LateAnswerTests.Press("Try again")(cut);
        await SettleDeviceAsync(desk, cut);

        cut.Markup.Should().NotContain(ExceptionPresenter.GenericMessage);
        cut.Find("#rfp-text-query").GetAttribute("value").Should().Be("kept");
        cut.FindComponent<StoryDeck>().Instance.Stories.Should().NotBeEmpty();
    }

    [Fact]
    public async Task TheKeptFiltersLookUp_SaysNothingOnceAnotherIsApplied()
    {
        await using AnswerDesk desk = Desk();
        KeepFilter(desk);
        IRenderedComponent<DynamicComponent> cut = await OpenAndFailAsync(desk, typeof(SearchPage), nameof(ITagReadService.GetTagChipsByIdsAsync), [],
            meanwhile: ApplyTyped);

        cut.Markup.Should().NotContain(ExceptionPresenter.GenericMessage);
        cut.FindComponent<ResultsFilterPanel>().Instance.InitialFilter!.TextQuery.Should().Be("typed");
        desk.Log.Entries.Should().ContainSingle(e => e.Exception is TimeoutException);
    }

    private static void KeepFilter(AnswerDesk desk) =>
        desk.JSInterop.Setup<string?>("canalaveDeviceStore.load", SearchPage.FilterKey(AnswerDesk.Viewer))
            .SetResult(JsonSerializer.Serialize(Kept, JsonSerializerOptions.Web));

    private static void ApplyTyped(IRenderedComponent<DynamicComponent> cut)
    {
        cut.Find("#rfp-text-query").Input("typed");
        cut.Find("#rfp-apply").Click();
    }

    // ── The tree search ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(TreeSearchTab.Automatic)]
    [InlineData(TreeSearchTab.Explore)]
    public async Task ATreeSearchsRootThatCannotBeRead_SaysSoOverEveryTab_AndAnApplyReadsItAgain(TreeSearchTab shown)
    {
        await using AnswerDesk desk = Desk();
        IRenderedComponent<DynamicComponent> cut = await OpenAndFailAsync(desk, typeof(TreeSearchPage),
            nameof(IUserProfileReadService.GetProfileHeaderAsync), new Route { ["UserId"] = Entity },
            meanwhile: LateAnswerTests.Raise<TreeSearchTabStrip>(s => s.OnTabChanged.InvokeAsync(shown)));
        cut.Markup.Should().Contain(ExceptionPresenter.GenericMessage);
        cut.FindComponents<StoryDeck>().Should().BeEmpty("it would say that the search is still on its way");

        LateAnswerTests.Raise<TreeSearchTabStrip>(s => s.OnTabChanged.InvokeAsync(TreeSearchTab.Automatic))(cut);
        ApplyTyped(cut);
        await desk.SettleAsync();

        cut.Markup.Should().NotContain(ExceptionPresenter.GenericMessage);
        cut.FindComponent<StoryDeck>().Instance.Stories.Should().NotBeEmpty();
        cut.FindComponent<ResultsFilterPanel>().Instance.InitialFilter!.TextQuery.Should().Be("typed");
    }

    [Theory]
    [InlineData("UserId", nameof(IUserStoryInteractionReadService.GetStatesByStoryIdsAsync))]
    [InlineData("StoryId", nameof(IUserStoryInteractionReadService.GetStateAsync))] // the root's own
    public async Task TheMarksOfATreeSearchKeptFromThePrerender_CanBeAskedForAgain(string root, string read)
    {
        Route route = new() { [root] = Entity };
        await using AnswerDesk prerender = Desk();
        IRenderedComponent<DynamicComponent> prerendered = prerender.Open(typeof(TreeSearchPage), route);
        await prerender.SettleAsync();
        await using AnswerDesk desk = Desk();
        await desk.RestoreDeclarativeStateAsync(prerendered.Instance.Instance!);
        IRenderedComponent<DynamicComponent> cut = await OpenAndFailAsync(desk, typeof(TreeSearchPage), read, route);
        cut.FindAll("[data-error-boundary]").Should().ContainSingle();

        LateAnswerTests.Press("Try again")(cut);
        await desk.SettleAsync();

        AnswerDesk.Shows(cut).Should().Be(AnswerDesk.Shows(prerendered));
        desk.Calls.Should().NotContain(c => c.StartsWith("SearchAsync"), "another draw would show other stories");
    }

    [Fact]
    public async Task TheMarksOfATreeSearchsRoot_CanBeAskedForAgain_BesideItsCardAndTheStoriesOfAnApplySinceThen()
    {
        await using AnswerDesk desk = Desk();
        StoryCard? inUse = null;
        IRenderedComponent<DynamicComponent> cut = await OpenAndFailAsync(desk, typeof(TreeSearchPage),
            nameof(IUserStoryInteractionReadService.GetStateAsync), new Route { ["StoryId"] = Entity }, meanwhile: page =>
            {
                inUse = page.FindComponents<StoryCard>()[0].Instance;
                ApplyTyped(page);
            });
        cut.FindAll("[data-error-boundary]").Should().ContainSingle();
        cut.FindComponents<StoryCard>()[0].Instance.Should().BeSameAs(inUse, "a list's name may be typed in its menu");
        cut.FindComponent<StoryDeck>().Instance.Stories.Should().NotBeEmpty();
        int searches = desk.Calls.Count(c => c.StartsWith("SearchAsync"));

        LateAnswerTests.Press("Try again")(cut);
        await desk.SettleAsync();

        cut.Markup.Should().NotContain(ExceptionPresenter.GenericMessage);
        inUse!.UserStoryInteractionState.Should().NotBeNull();
        desk.Calls.Count(c => c.StartsWith("SearchAsync")).Should().Be(searches);
    }

    public static TheoryData<Type, Route> DecksShownBeforeTheirMarks() => new()
    {
        { typeof(TreeSearchPage), new Route { ["UserId"] = Entity } },
        { typeof(RelatedStoriesSection), new Route { ["StoryId"] = Entity, ["CurrentUserId"] = AnswerDesk.Viewer } },
    };

    [Theory]
    [MemberData(nameof(DecksShownBeforeTheirMarks), DisableDiscoveryEnumeration = true)]
    public async Task AMarkSavedOnAFoundStoryMeanwhile_HasTheMarksReadAnew(Type component, Route route)
    {
        const string read = nameof(IUserStoryInteractionReadService.GetStatesByStoryIdsAsync);
        await using AnswerDesk prerender = Desk();
        IRenderedComponent<DynamicComponent> prerendered = prerender.Open(component, route);
        await prerender.SettleAsync();
        await using AnswerDesk desk = Desk();
        await desk.RestoreDeclarativeStateAsync(prerendered.Instance.Instance!);
        desk.HoldNext(read);
        IRenderedComponent<DynamicComponent> cut = desk.Open(component, route);
        await desk.SettleAsync();
        desk.Held.Should().Be(read);
        StoryCard card() => cut.FindComponent<StoryDeck>().FindComponents<StoryCard>()[0].Instance;
        card().UserStoryInteractionState.Should().BeNull();
        UserStoryInteractionStateDto saved = UserStoryInteractionStateDto.AllFalse(card().Story.StoryId) with { IsReadItLater = true };
        await cut.InvokeAsync(() => card().OnUserStoryInteractionStateSaved.InvokeAsync(saved));
        card().UserStoryInteractionState.Should().Be(saved);

        await desk.ReleaseAsync();

        desk.Calls.Count(c => c.StartsWith(read)).Should().Be(2, "the first answer may be older than the save, and the save knows none of the story's other marks");
        card().UserStoryInteractionState.Should().NotBeNull().And.NotBe(saved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATreeSearchsRoot_WhoseMarksWereAskedForTwice_ShowsTheLaterAnswer(bool earlierFails)
    {
        await using AnswerDesk desk = Desk();
        desk.HoldNext(nameof(IUserStoryInteractionReadService.GetStateAsync), earlierFails ? GivenUpOn : null);
        desk.RefuseNext(nameof(ITreeSearchReadService.SearchAsync), GivenUpOn);
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(TreeSearchPage), new Route { ["StoryId"] = Entity });
        await desk.SettleAsync();
        LateAnswerTests.Press("Try again")(cut); // the search's
        await desk.SettleAsync();
        StoryCard root = cut.FindComponents<StoryCard>()[0].Instance;
        UserStoryInteractionStateDto? later = root.UserStoryInteractionState;
        later.Should().NotBeNull();

        await desk.ReleaseAsync();

        root.UserStoryInteractionState.Should().BeSameAs(later);
        cut.Markup.Should().NotContain(ExceptionPresenter.GenericMessage);
    }

    [Theory]
    [InlineData(nameof(IUserStoryInteractionReadService.GetStateAsync))] // the viewer's marks on the root
    [InlineData(nameof(ITreeSearchReadService.SearchAsync))]
    public async Task ATreeSearchsNextRoot_AndTheStoriesFromIt_DoNotWaitForEachOther(string held)
    {
        await using AnswerDesk desk = Desk();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(TreeSearchPage), new Route { ["StoryId"] = Entity });
        await desk.SettleAsync();
        desk.HoldNext(held);

        AnswerDesk.Move(cut, new Route { ["StoryId"] = Entity + 1 });
        await desk.SettleAsync();

        desk.Held.Should().Be(held);
        int found = cut.FindComponent<StoryDeck>().Instance.Stories?.Count ?? 0;
        (found > 0).Should().Be(held != nameof(ITreeSearchReadService.SearchAsync));
        cut.FindComponents<StoryCard>().Should().HaveCount(1 + found);
    }

    [Fact]
    public async Task TheMarksOfATreeSearchsRoot_AnsweredAfterAMoveToAnother_AreNotShownOnThatOne()
    {
        await using AnswerDesk desk = Desk();
        desk.HoldNext(nameof(IUserStoryInteractionReadService.GetStateAsync));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(TreeSearchPage), new Route { ["StoryId"] = Entity });
        await desk.SettleAsync();
        AnswerDesk.Move(cut, new Route { ["StoryId"] = Entity + 1 }); // whose own reads are still to be answered

        await desk.ReleaseAsync();

        StoryCard root = cut.FindComponents<StoryCard>()[0].Instance;
        root.UserStoryInteractionState!.StoryId.Should().Be(root.Story.StoryId);
    }

    [Fact]
    public async Task ATagPickedInExploreMeanwhile_StaysToBeApplied()
    {
        await using AnswerDesk desk = Desk();
        IRenderedComponent<DynamicComponent> cut = await OpenAndFailAsync(desk, typeof(ExploreTab), nameof(IManualTreeSearchReadService.GetUserNeighborsAsync), TreeTab,
            meanwhile: LateAnswerTests.Raise<TagFilter>(f => f.OnChanged.InvokeAsync(new TagFilterSelection([Entity], [], TagIncludeMode.And))));
        cut.Markup.Should().Contain(ExceptionPresenter.GenericMessage);

        cut.Find("#explore-apply-filters").Click();
        await desk.SettleAsync();

        cut.Markup.Should().NotContain(ExceptionPresenter.GenericMessage).And.NotContain("Loading connections");
        cut.Find("summary").TextContent.Should().Contain("(3 active)", "the tag stands beside the viewer's two default exclusions");
    }

    [Theory]
    [InlineData(typeof(ExploreTab), nameof(IDiscoveryDefaultsReadService.GetDefaultExcludedInteractionsAsync))]
    [InlineData(typeof(ExploreTab), nameof(IManualTreeSearchReadService.GetNodeDisplaysAsync))]
    [InlineData(typeof(DeepDiveTab), nameof(IManualTreeSearchReadService.GetNodeDisplaysAsync))]
    [InlineData(typeof(DeepDiveTab), nameof(IManualTreeSearchReadService.GetUserNeighborsAsync))]
    public async Task AConnectionTypeSwitchedOffMeanwhile_StaysOff(Type tab, string read)
    {
        await using AnswerDesk desk = Desk();
        bool keptMap = read == nameof(IManualTreeSearchReadService.GetNodeDisplaysAsync);
        if (keptMap)
        {
            ManualTreeNode root = new() { EntityId = Entity, IsStory = false };
            root.AddChild(true, 70, ManualTreeEdge.UserGemmedStory, ghost: false);
            desk.JSInterop.Setup<string?>("canalaveDeviceStore.load",
                    ManualTreeStore.TreeKey(tab == typeof(ExploreTab) ? "explore" : "deepdive", rootIsStory: false, Entity))
                .SetResult(JsonSerializer.Serialize(root.ToPersisted(), JsonSerializerOptions.Web));
        }
        IElement hiddenGem(IRenderedComponent<DynamicComponent> cut) =>
            cut.FindAll("label").First(l => l.TextContent.Contains("Hidden Gem")).QuerySelector("input")!;

        IRenderedComponent<DynamicComponent> cut = await OpenAndFailAsync(desk, tab, read, TreeTab, meanwhile: c => hiddenGem(c).Change(false));
        cut.FindAll("[data-error-boundary]").Should().ContainSingle();
        hiddenGem(cut).HasAttribute("checked").Should().BeFalse();

        LateAnswerTests.Press("Try again")(cut);
        await SettleDeviceAsync(desk, cut);

        cut.Markup.Should().NotContain(ExceptionPresenter.GenericMessage).And.NotContain("Loading connections");
        hiddenGem(cut).HasAttribute("checked").Should().BeFalse();
        cut.FindComponents<ManualTreeCanvas>().Should().ContainSingle();
        if (tab == typeof(ExploreTab) || !keptMap)
            desk.Calls.Last(c => c.StartsWith("GetUserNeighborsAsync")).Should().Contain("IncludeHiddenGems = False");
    }

    [Theory]
    [InlineData(false)] // pressed while the read is on its way, whose failure then says nothing
    [InlineData(true)]
    public async Task ExploresReset_ReadsTheViewersExclusionsItself(bool afterTheFailure)
    {
        await using AnswerDesk desk = Desk();
        IRenderedComponent<DynamicComponent> cut = await OpenAndFailAsync(desk, typeof(ExploreTab),
            nameof(IDiscoveryDefaultsReadService.GetDefaultExcludedInteractionsAsync), TreeTab,
            meanwhile: c => { if (!afterTheFailure) LateAnswerTests.Press("Reset")(c); });
        if (afterTheFailure) LateAnswerTests.Press("Reset")(cut);
        await SettleDeviceAsync(desk, cut);

        cut.Markup.Should().NotContain(ExceptionPresenter.GenericMessage).And.NotContain("Loading connections");
        cut.Find("summary").TextContent.Should().Contain("(2 active)");
        desk.Calls.Where(c => c.StartsWith("GetUserNeighborsAsync")).Should().ContainSingle();
        desk.Log.Entries.Should().ContainSingle(e => e.Exception is TimeoutException);
    }

    [Fact]
    public async Task ExploresReset_WhoseExclusionsCannotBeRead_KeepsTheTab()
    {
        await using AnswerDesk desk = Desk();
        string read = nameof(IDiscoveryDefaultsReadService.GetDefaultExcludedInteractionsAsync);
        IRenderedComponent<DynamicComponent> cut = await OpenAndFailAsync(desk, typeof(ExploreTab), read, TreeTab, meanwhile: c =>
        {
            desk.RefuseNext(read, GivenUpOn);
            LateAnswerTests.Press("Reset")(c);
        });
        cut.FindComponents<ManualTreeCanvas>().Should().ContainSingle();
        cut.FindAll("[data-error-boundary]").Should().ContainSingle();
        desk.Calls.Should().NotContain(c => c.StartsWith("GetUserNeighborsAsync"), "they would show what the viewer hides");

        LateAnswerTests.Press("Try again")(cut);
        await SettleDeviceAsync(desk, cut);

        cut.Markup.Should().NotContain(ExceptionPresenter.GenericMessage).And.NotContain("Loading connections");
        cut.Find("summary").TextContent.Should().Contain("(2 active)");
    }

    [Theory]
    [InlineData("the root clicked again")]
    [InlineData("Reset")]
    public async Task ADeepDivesFirstRead_SaysNothingOnceItsNodeIsOpenedAnew(string by)
    {
        await using AnswerDesk undisturbed = Desk();
        IRenderedComponent<DynamicComponent> direct = undisturbed.Open(typeof(DeepDiveTab), TreeTab);
        await SettleDeviceAsync(undisturbed, direct);

        await using AnswerDesk desk = Desk();
        IRenderedComponent<DynamicComponent> cut = await OpenAndFailAsync(desk, typeof(DeepDiveTab),
            nameof(IManualTreeSearchReadService.GetUserNeighborsAsync), TreeTab,
            meanwhile: by == "Reset" ? LateAnswerTests.Press("Reset") : c =>
            {
                c.Render(); // the root shows once anything on the page is used
                c.Find("[data-tree-node]").Click();
            });

        AnswerDesk.Shows(cut).Should().Be(AnswerDesk.Shows(direct));
        desk.Log.Entries.Should().ContainSingle(e => e.Exception is TimeoutException);
    }

    /// <summary>Opens <paramref name="component"/> with the next answer of <paramref name="read"/> held back, does
    /// <paramref name="meanwhile"/> once every other is given out, and then has that one fail.</summary>
    private static async Task<IRenderedComponent<DynamicComponent>> OpenAndFailAsync(AnswerDesk desk, Type component, string read, Route route,
        Action<IRenderedComponent<DynamicComponent>>? meanwhile = null)
    {
        desk.HoldNext(read, GivenUpOn);
        IRenderedComponent<DynamicComponent> cut = desk.Open(component, route);
        await SettleDeviceAsync(desk, cut);
        desk.Held.Should().Be(read);
        meanwhile?.Invoke(cut);
        await SettleDeviceAsync(desk, cut);
        await desk.ReleaseAsync();
        return cut;
    }

    // What the device answers reaches the page through a few turns of its dispatcher, not through the desk.
    private static async Task SettleDeviceAsync(AnswerDesk desk, IRenderedComponent<DynamicComponent> cut)
    {
        await desk.SettleAsync();
        for (int turn = 0; turn < 10; turn++) await cut.InvokeAsync(() => { });
        await desk.SettleAsync();
    }

    /// <summary>What a reader may have typed or picked in: the fields, and the text editors by instance, since a new one is empty.</summary>
    private static List<object> InUse(IRenderedComponent<DynamicComponent> cut) =>
    [
        .. cut.FindAll("input, textarea, select").Select(f => f.Id ?? f.GetAttribute("aria-label") ?? f.GetAttribute("placeholder") ?? f.OuterHtml),
        .. cut.FindComponents<EditorView>().Select(e => e.Instance),
    ];

    private static IEnumerable<(Type Page, Route Route)> Pages() =>
        from page in typeof(StoryPage).Assembly.GetTypes().OrderBy(t => t.Name)
        where !page.Name.StartsWith("Dev") && page != typeof(DesignGalleryPage) // made of samples, for a developer
        from template in page.GetCustomAttributes<RouteAttribute>(false).Select(r => r.Template)
        from route in Routes(page, template)
        select (page, route);

    /// <summary>The route with each text its page reads from it, and with and without an id it may leave out.</summary>
    private static IEnumerable<Route> Routes(Type page, string template)
    {
        object?[] texts = [.. OvertakenLoadTests.TextValues.GetValueOrDefault(page.Name, [(null, null)])
            .SelectMany(v => new[] { v.Left, v.Shown }).Distinct()];
        IEnumerable<Route> routes = [[]];
        foreach (Match m in Regex.Matches(template, @"\{\*?(\w+)(:int)?(\?)?\}"))
        {
            object?[] values = !m.Groups[2].Success ? texts : m.Groups[3].Success ? [Entity, null] : [Entity];
            routes = [.. routes.SelectMany(r => values.Select(v => new Route(r) { [m.Groups[1].Value] = v }))];
        }
        return routes;
    }

    // The tree search's own, which a press opens.
    private static readonly Route TreeTab = new()
    {
        ["RootUser"] = new UserCardDto(Entity, "root", null, null, []), ["CurrentUserId"] = AnswerDesk.Viewer,
    };

    private static AnswerDesk Desk()
    {
        AnswerDesk desk = new(services => services.AddSupplyValueFromPersistentComponentStateProvider());
        desk.ComponentFactories.AddStub<DevLoginBar>();
        return desk;
    }
}
