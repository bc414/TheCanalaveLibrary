using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.ManualTreeTestSupport;
using static TheCanalaveLibrary.Tests.RazorComponents.StoryListingTestSupport;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="ExploreTab"/> (WU40) — the build-your-own-map manual
/// tree search paradigm. Covers: direction-swapped toggle rows, the section model (compound rows,
/// per-section Show more), the deliberate Add-to-tree gesture growing the canvas, and toggle
/// changes re-querying with the right (edge, direction) flags. Tier: RazorComponents (bUnit;
/// the JS pan/persistence module is mocked loose — E2E covers gestures).
/// </summary>
public class ExploreTabTests : BunitContext
{
    private readonly FakeManualTreeSearchReadService _manualTree = new();
    private readonly FakeUserStoryInteractionWriteService _fakeInteractions = new();
    private readonly FakeDiscoveryDefaultsReadService _defaults = new();

    public ExploreTabTests()
    {
        Services.AddScoped<IManualTreeSearchReadService>(_ => _manualTree);
        Services.AddScoped<IUserStoryInteractionReadService>(_ => new FakeInteractionReadService());
        Services.AddScoped<IUserStoryInteractionWriteService>(_ => _fakeInteractions);
        Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService("/sprites/themes"));
        // WU-ExploreFilterAxes: the filter disclosure seeds from the §8.7 matrix and composes
        // TagFilter/ShipFilter, whose nested selectors read tags.
        Services.AddScoped<IDiscoveryDefaultsReadService>(_ => _defaults);
        Services.AddScoped<ITagReadService>(_ => new FakeTagReadService());
        Services.AddScoped<ManualTreeStore>();
        Services.AddScoped<DeviceStore>();
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private IRenderedComponent<ExploreTab> RenderStoryRoot()
    {
        IRenderedComponent<ExploreTab> cut = Render<ExploreTab>(p => p
            .Add(c => c.RootStory, MakeStory(1, "Root Story"))
            .Add(c => c.CurrentUserId, 99));
        cut.WaitForState(() => cut.FindComponents<ManualTreeCanvas>().Count > 0);
        return cut;
    }

    [Fact]
    public void StoryRoot_ShowsStoryDirectionToggles_NotUserDirection()
    {
        _manualTree.StoryResult = new ManualTreeNeighborsDto();

        IRenderedComponent<ExploreTab> cut = RenderStoryRoot();

        cut.WaitForAssertion(() =>
        {
            // Story anchor: story→user controls only — the whole row swaps per direction.
            cut.Markup.Should().Contain("Favorited by").And.Contain("Author Spotlight");
            cut.Markup.Should().NotContain("Vouch", "user→story controls never render for a story anchor");
        });
    }

    [Fact]
    public void StoryRoot_RendersAuthorSection_AndFavoriterCards()
    {
        _manualTree.StoryResult = new ManualTreeNeighborsDto
        {
            Author = MakeUser(10, "TheAuthor"),
            Favoriters = new ManualTreeSectionDto<UserCardDto>([MakeUser(20, "FavFan")], 1),
        };

        IRenderedComponent<ExploreTab> cut = RenderStoryRoot();

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("TheAuthor").And.Contain("FavFan");
            cut.FindComponents<UserCard>().Should().HaveCount(2);
        });
    }

    [Fact]
    public void FamilySection_RendersCompoundRow_RecommendationCardPresent_BadgesStack()
    {
        UserCardDto rec = MakeUser(30, "GemSpotter");
        _manualTree.StoryResult = new ManualTreeNeighborsDto
        {
            RecommendationFamily = new ManualTreeSectionDto<ManualTreeRecItemDto>(
                [new ManualTreeRecItemDto(MakeRec(1, 1, rec, gem: true, spotlight: true), MakeStory(1, "Root Story"))], 1),
        };

        IRenderedComponent<ExploreTab> cut = RenderStoryRoot();

        cut.WaitForAssertion(() =>
        {
            // One row, both badges stacked on the ONE RecommendationCard — never split.
            cut.FindComponents<RecommendationCard>().Should().ContainSingle();
            cut.Markup.Should().Contain("Hidden Gem").And.Contain("Author's Pick");
        });
    }

    [Fact]
    public async Task FamilyRow_ReadItLaterOnTheRecommendation_SavesIt_AndTheStoryCardPanelAdoptsIt()
    {
        // User anchor → the compound row renders StoryCard (with its interaction panel) beside the
        // recommendation (owner ruling, WU-InertFeatures).
        _manualTree.UserResult = new ManualTreeNeighborsDto
        {
            RecommendationFamily = new ManualTreeSectionDto<ManualTreeRecItemDto>(
                [new ManualTreeRecItemDto(MakeRec(8, 5, MakeUser(10, "RootUser")), MakeStory(5, "Recommended"))], 1),
        };
        IRenderedComponent<ExploreTab> cut = RenderUserRoot();
        cut.WaitForAssertion(() => cut.Find("[aria-label='Save this story to Read It Later']"));
        cut.Find("button[aria-label='Read It Later']").HasAttribute("aria-pressed").Should().BeFalse();

        await cut.Find("[aria-label='Save this story to Read It Later']").ClickAsync(new());

        _fakeInteractions.ReadItLaterFromRecommendationCalls.Should().Equal([8]);
        cut.WaitForAssertion(() =>
            cut.Find("button[aria-label='Read It Later']").HasAttribute("aria-pressed").Should().BeTrue(
                "the tab refreshes the story's state entry so the StoryCard panel adopts the save"));
    }

    [Fact]
    public async Task FamilyRow_ReadItLaterClearedInThePanel_ReEnablesTheRecommendationCard()
    {
        // The panel reports its accepted flush, the tab updates the story's entry, and the card — which
        // has no saved state of its own — follows. A latched "Saved for later" here blocked the owner ruling's "a
        // re-RIL after a clear starts a new one" (review fixes).
        _manualTree.UserResult = new ManualTreeNeighborsDto
        {
            RecommendationFamily = new ManualTreeSectionDto<ManualTreeRecItemDto>(
                [new ManualTreeRecItemDto(MakeRec(8, 5, MakeUser(10, "RootUser")), MakeStory(5, "Recommended"))], 1),
        };
        IRenderedComponent<ExploreTab> cut = RenderUserRoot();
        cut.WaitForAssertion(() => cut.Find("[aria-label='Save this story to Read It Later']"));
        await cut.Find("[aria-label='Save this story to Read It Later']").ClickAsync(new());
        cut.WaitForAssertion(() => cut.Find("[aria-label='Saved to Read It Later']"));

        // Un-save in the StoryCard's panel; the click runs through its debounce and flush.
        await cut.Find("button[aria-label='Read It Later']").ClickAsync(new());

        _fakeInteractions.SetStateCalls.Should().ContainSingle().Which.Update.IsReadItLater.Should().BeFalse();
        cut.WaitForAssertion(() =>
            cut.Find("[aria-label='Save this story to Read It Later']").HasAttribute("disabled").Should().BeFalse());
    }

    [Fact]
    public void ShowMore_RendersOnlyWhenMoreExist_WithHonestCount()
    {
        _manualTree.StoryResult = new ManualTreeNeighborsDto
        {
            Favoriters = new ManualTreeSectionDto<UserCardDto>([MakeUser(20)], 41),
        };

        IRenderedComponent<ExploreTab> cut = RenderStoryRoot();

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Show more (40 more)"));
    }

    [Fact]
    public void ShowMore_WhoseFavoritersHaveMovedDownAPlace_ShowsEachOnce()
    {
        _manualTree.StoryResult = new ManualTreeNeighborsDto
        {
            Favoriters = new ManualTreeSectionDto<UserCardDto>([MakeUser(20), MakeUser(21)], 3),
        };
        IRenderedComponent<ExploreTab> cut = RenderStoryRoot();
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Show more"));

        _manualTree.StoryResult = new ManualTreeNeighborsDto
        {
            Favoriters = new ManualTreeSectionDto<UserCardDto>([MakeUser(21), MakeUser(22)], 4),
        };
        cut.FindAll("button").First(b => b.TextContent.Contains("Show more")).Click();

        cut.WaitForAssertion(() => cut.FindComponents<UserCard>().Select(c => c.Instance.User.UserId).Should().Equal(20, 21, 22));
    }

    [Fact]
    public void AddToTree_GrowsTheCanvas_AsGhostNode()
    {
        _manualTree.StoryResult = new ManualTreeNeighborsDto { Author = MakeUser(10, "TheAuthor") };

        IRenderedComponent<ExploreTab> cut = RenderStoryRoot();
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("+ Add to tree"));

        cut.FindAll("button").First(b => b.TextContent.Contains("+ Add to tree")).Click();

        cut.WaitForAssertion(() =>
        {
            cut.FindComponents<ManualTreeCanvas>().Single().FindAll("[data-tree-node]")
                .Should().HaveCount(2, "root + the added author node");
            cut.Markup.Should().Contain("✓ In tree", "the add button reflects per-node dedup");
        });
    }

    [Fact]
    public void TogglingAuthorOff_RequeriesWithIncludeAuthorFalse()
    {
        _manualTree.StoryResult = new ManualTreeNeighborsDto { Author = MakeUser(10) };

        IRenderedComponent<ExploreTab> cut = RenderStoryRoot();
        cut.WaitForAssertion(() => _manualTree.LastStoryRequest.Should().NotBeNull());
        _manualTree.LastStoryRequest!.IncludeAuthor.Should().BeTrue();

        cut.FindAll("input[type=checkbox]")[0].Change(false); // first pill = Author (story anchor)

        cut.WaitForAssertion(() => _manualTree.LastStoryRequest!.IncludeAuthor.Should().BeFalse(
            "the Author pair is independently toggleable — never hardcoded on"));
    }

    [Fact]
    public void UserRoot_ShowsUserDirectionToggles_AndPinnedBadgeOnAuthoredRow()
    {
        _manualTree.UserResult = new ManualTreeNeighborsDto
        {
            Authored = new ManualTreeSectionDto<StoryListingDto>(
                [MakeStory(5, "Pinned One"), MakeStory(6, "Other")], 2),
            PinnedStoryId = 5,
        };

        IRenderedComponent<ExploreTab> cut = Render<ExploreTab>(p => p
            .Add(c => c.RootUser, MakeUser(10, "RootUser"))
            .Add(c => c.CurrentUserId, 99));

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Vouch").And.Contain("Authored");
            cut.Markup.Should().NotContain("Favorited by", "story→user controls never render for a user anchor");
            cut.Markup.Should().Contain("📌 Pinned", "the pinned story is badged within Authored, not a separate section");
        });
    }

    [Fact]
    public void TheRootsMarks_AreThePages_OverWhatTheTabReadOfThem()
    {
        _manualTree.UserResult = new ManualTreeNeighborsDto { Authored = new ManualTreeSectionDto<StoryListingDto>([MakeStory(1)], 1) };
        UserStoryInteractionStateDto saved = UserStoryInteractionStateDto.AllFalse(1) with { IsReadItLater = true };
        IRenderedComponent<ExploreTab> cut = Render<ExploreTab>(p => p
            .Add(c => c.RootUser, MakeUser(10))
            .Add(c => c.CurrentUserId, 99)
            .Add(c => c.RootUserStoryInteractionState, saved));
        cut.WaitForAssertion(() => cut.FindComponent<StoryCard>().Instance.UserStoryInteractionState.Should().Be(saved));

        UserStoryInteractionStateDto later = saved with { IsFavorite = true };
        cut.Render(p => p.Add(c => c.RootUserStoryInteractionState, later));

        cut.FindComponent<StoryCard>().Instance.UserStoryInteractionState.Should().Be(later);
    }

    // ── Filter axes (WU-ExploreFilterAxes) ──────────────────────────────────────────────────────

    private IRenderedComponent<ExploreTab> RenderUserRoot(int? currentUserId = 99)
    {
        IRenderedComponent<ExploreTab> cut = Render<ExploreTab>(p => p
            .Add(c => c.RootUser, MakeUser(10, "RootUser"))
            .Add(c => c.CurrentUserId, currentUserId));
        cut.WaitForState(() => cut.FindComponents<ManualTreeCanvas>().Count > 0);
        return cut;
    }

    [Fact]
    public void UserAnchor_RendersFilterDisclosure_StoryAnchorDoesNot()
    {
        IRenderedComponent<ExploreTab> userCut = RenderUserRoot();
        userCut.WaitForAssertion(() =>
        {
            userCut.Markup.Should().Contain("Narrow these results");
            userCut.FindComponents<TagFilter>().Should().ContainSingle();
            userCut.FindComponents<ShipFilter>().Should().ContainSingle();
        });

        IRenderedComponent<ExploreTab> storyCut = RenderStoryRoot();
        storyCut.WaitForAssertion(() => storyCut.Markup.Should().NotContain(
            "Narrow these results",
            "a story anchor has no story-valued section to narrow — every section is users or the anchor itself"));
    }

    [Fact]
    public void FirstPivot_SeedsExcludedInteractionsFromTheTreeSearchDefaults()
    {
        _defaults.Defaults = [UserStoryInteractionTypeEnum.Ignore];

        IRenderedComponent<ExploreTab> cut = RenderUserRoot();

        cut.WaitForAssertion(() =>
        {
            _manualTree.LastUserRequest!.Filter.Should().NotBeNull(
                "the §8.7 default must reach the very first pivot — never a briefly-unfiltered pane");
            _manualTree.LastUserRequest!.Filter!.ExcludedInteractions
                .Should().ContainSingle().Which.Should().Be(UserStoryInteractionTypeEnum.Ignore);
            cut.Markup.Should().Contain("(1 active)",
                "a filter that silently hides results must be visible while the panel is collapsed");
        });
    }

    [Fact]
    public void AnonymousViewer_SendsNoFilter_AndGetsNoInteractionAxis()
    {
        IRenderedComponent<ExploreTab> cut = RenderUserRoot(currentUserId: null);

        cut.WaitForAssertion(() =>
        {
            _manualTree.LastUserRequest!.Filter.Should().BeNull();
            cut.FindComponents<UserStoryInteractionFilter>().Should().BeEmpty(
                "interaction exclusions are viewer-relative and are ignored server-side without a viewer");
        });
    }

    [Fact]
    public async Task Apply_SendsBufferedTagSelection_AndResetsPaging()
    {
        _manualTree.UserResult = new ManualTreeNeighborsDto
        {
            Authored = new ManualTreeSectionDto<StoryListingDto>([MakeStory(5)], 40),
        };

        IRenderedComponent<ExploreTab> cut = RenderUserRoot();
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Show more (39 more)"));

        // Page one section forward, then narrow: Apply must reset paging, not append page 2 of a
        // now-different result set. Page 2 must carry a DIFFERENT story — the accumulated list is
        // @key'd by StoryId, so replaying page 1 would be a duplicate-key render error the real
        // stable-ordered offset query can't produce.
        _manualTree.UserResult = new ManualTreeNeighborsDto
        {
            Authored = new ManualTreeSectionDto<StoryListingDto>([MakeStory(6)], 40),
        };
        cut.FindAll("button").First(b => b.TextContent.Contains("Show more")).Click();
        cut.WaitForAssertion(() => _manualTree.LastUserRequest!.AuthoredPage.Should().Be(2));

        // Emit a tag selection the way TagFilter does, then Apply.
        await cut.InvokeAsync(() => cut.FindComponent<TagFilter>().Instance.OnChanged.InvokeAsync(
            new TagFilterSelection([7], [8], TagIncludeMode.And)));
        cut.Find("#explore-apply-filters").Click();

        cut.WaitForAssertion(() =>
        {
            StoryFilterDto filter = _manualTree.LastUserRequest!.Filter!;
            filter.IncludedTagIds.Should().Equal(7);
            filter.ExcludedTagIds.Should().Equal(8);
            filter.TextQuery.Should().BeNull("Explore offers no text axis — the service ignores it");
            _manualTree.LastUserRequest!.AuthoredPage.Should().Be(1, "narrowing resets per-section paging");
        });
    }

    [Fact]
    public async Task Clear_DropsTheFilterEntirely_IncludingTheSeededDefault()
    {
        IRenderedComponent<ExploreTab> cut = RenderUserRoot();
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("(1 active)"));

        await cut.InvokeAsync(() => cut.FindComponent<TagFilter>().Instance.OnChanged.InvokeAsync(
            new TagFilterSelection([7], [], TagIncludeMode.And)));
        cut.Find("#explore-apply-filters").Click();
        cut.WaitForAssertion(() => _manualTree.LastUserRequest!.Filter!.IncludedTagIds.Should().Equal(7));

        cut.FindButton("Clear").Click();

        cut.WaitForAssertion(() =>
        {
            _manualTree.LastUserRequest!.Filter.Should().BeNull(
                "an explicit 'show me everything' outranks the §8.7 seed");
            cut.Markup.Should().NotContain("active)");
        });
    }
}
