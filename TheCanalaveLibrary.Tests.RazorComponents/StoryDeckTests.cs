using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="StoryDeck"/> (WU14). Covers:
/// - null Stories → loading text rendered; no StoryCard in the tree.
/// - Empty list → EmptyMessage rendered (default and custom); no StoryCard.
/// - Populated list → N StoryCards present inside the grid container.
/// - CurrentUserId match → that card renders the Edit-Story affordance (IsOwnStory path).
/// - CurrentUserId non-match / null → interaction buttons rendered (not Edit Story).
/// - UserStoryInteractionStates keyed lookup → the correct state slice forwarded per card.
/// - PaginationControls rendered when TotalPages > 1; absent when single page or PageSize unset.
/// - OnPageChanged callback bubbles when the pager emits a page change.
///
/// <b>Not tested here:</b> Tailwind grid/responsive layout (human sign-off for Stage 6),
/// and the loading-spinner visual (only markup content is verified, not CSS).
/// </summary>
public class StoryDeckTests : BunitContext
{
    private readonly FakeUserStoryInteractionWriteService _fakeService = new();

    public StoryDeckTests()
    {
        // StoryDeck nests StoryCard → UserStoryInteractionPanel, which injects the write service.
        Services.AddScoped<IUserStoryInteractionWriteService>(_ => _fakeService);
        // The caret menu (the Report tests open it): StoryViewStats reads views, AddToCustomListMenu sits
        // in an AuthorizeView (anonymous by default, so it renders nothing).
        Services.AddSingleton<IStoryReadService>(new FakeStoryReadService());
        Services.AddScoped<ICustomListWriteService>(_ => new FakeCustomListWriteService());
        this.AddAuthorization();
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    // ── Factory helpers ──────────────────────────────────────────────────────────

    private static StoryListingDto MakeStory(
        int storyId = 1,
        string title = "Test Story",
        int? authorId = 42) =>
        new(storyId, title, null, null, authorId, "Author", 5_000,
            StoryStatusEnum.InProgress, Rating.T, DateTime.UtcNow, []);

    private static Dictionary<int, UserStoryInteractionStateDto> MakeStates(
        params UserStoryInteractionStateDto[] states) =>
        states.ToDictionary(s => s.StoryId);

    // ── Loading state ────────────────────────────────────────────────────────────

    [Fact]
    public void NullStories_ShowsLoadingText_AndNoStoryCard()
    {
        IRenderedComponent<StoryDeck> cut = Render<StoryDeck>(p => p
            .Add(c => c.Stories, (IReadOnlyList<StoryListingDto>?)null));

        cut.FindAll("[class*='Loading'], span").Select(e => e.TextContent)
            .Should().Contain(t => t.Contains("Loading"), "loading text should appear");
        cut.FindComponents<StoryCard>().Should().BeEmpty("no cards during loading");
    }

    // ── Empty state ──────────────────────────────────────────────────────────────

    [Fact]
    public void EmptyStories_ShowsDefaultEmptyMessage_AndNoStoryCard()
    {
        IRenderedComponent<StoryDeck> cut = Render<StoryDeck>(p => p
            .Add(c => c.Stories, new List<StoryListingDto>()));

        cut.Markup.Should().Contain("No stories found.", "default empty message expected");
        cut.FindComponents<StoryCard>().Should().BeEmpty();
    }

    [Fact]
    public void EmptyStories_WithCustomEmptyMessage_ShowsCustomMessage()
    {
        IRenderedComponent<StoryDeck> cut = Render<StoryDeck>(p => p
            .Add(c => c.Stories, new List<StoryListingDto>())
            .Add(c => c.EmptyMessage, "Your bookshelf is empty."));

        cut.Markup.Should().Contain("Your bookshelf is empty.");
        cut.Markup.Should().NotContain("No stories found.");
        cut.FindComponents<StoryCard>().Should().BeEmpty();
    }

    // ── Populated state ──────────────────────────────────────────────────────────

    [Fact]
    public void PopulatedStories_RendersOneStoryCardPerStory()
    {
        var stories = new[]
        {
            MakeStory(storyId: 1, title: "Story A"),
            MakeStory(storyId: 2, title: "Story B"),
            MakeStory(storyId: 3, title: "Story C"),
        };

        IRenderedComponent<StoryDeck> cut = Render<StoryDeck>(p => p
            .Add(c => c.Stories, stories));

        cut.FindComponents<StoryCard>().Should().HaveCount(3);
    }

    // ── IsOwnStory forwarding ────────────────────────────────────────────────────

    [Fact]
    public void CurrentUserId_MatchingAuthorId_RendersEditStoryLink()
    {
        // authorId = 42, CurrentUserId = 42 → IsOwnStory = true → Edit Story link
        IRenderedComponent<StoryDeck> cut = Render<StoryDeck>(p => p
            .Add(c => c.Stories, new[] { MakeStory(storyId: 1, authorId: 42) })
            .Add(c => c.CurrentUserId, 42));

        cut.Markup.Should().Contain("Edit Story", "own-story path renders Edit Story link");
    }

    [Fact]
    public void CurrentUserId_NotMatchingAuthorId_DoesNotRenderEditStoryLink()
    {
        // authorId = 42, CurrentUserId = 99 → IsOwnStory = false → interaction buttons shown
        IRenderedComponent<StoryDeck> cut = Render<StoryDeck>(p => p
            .Add(c => c.Stories, new[] { MakeStory(storyId: 1, authorId: 42) })
            .Add(c => c.CurrentUserId, 99));

        cut.Markup.Should().NotContain("Edit Story");
    }

    // ── UserStoryInteractionStates forwarding ─────────────────────────────────────────────
    //
    // In Listing context, only clickable buttons (ReadLater/Ignore) render as <button> with
    // aria-pressed; the rest render as read-only <span>s when active, absent when inactive.
    // The deck forwards the correct slice when the IsFavorite=true state results in a
    // "Favorite" span (active read-only indicator) that would not appear for an all-false state.

    [Fact]
    public void UserStoryInteractionStates_IsFavorite_RendersActiveFavoriteSpan()
    {
        // Story 1: IsFavorite=true → active Favorite renders as span[aria-label="Favorite"] (read-only)
        // Story 2: all false → no such span
        var story1 = MakeStory(storyId: 1);
        var story2 = MakeStory(storyId: 2);
        var states = MakeStates(
            new UserStoryInteractionStateDto(1, false, false, IsFavorite: true, false, false, false, false),
            UserStoryInteractionStateDto.AllFalse(2));

        IRenderedComponent<StoryDeck> cut = Render<StoryDeck>(p => p
            .Add(c => c.Stories, new[] { story1, story2 })
            .Add(c => c.UserStoryInteractionStates, (IReadOnlyDictionary<int, UserStoryInteractionStateDto>)states));

        // Active Favorite renders as a read-only <span> in Listing context (not a clickable button)
        cut.FindAll("span[aria-label='Favorite']").Should().NotBeEmpty(
            "IsFavorite=true ⇒ the active read-only Favorite span must appear");
    }

    [Fact]
    public void NullUserStoryInteractionStates_NoActiveFavoriteSpan()
    {
        // Null state → all-false → Favorite is inactive → leaf guard hides it → no span
        IRenderedComponent<StoryDeck> cut = Render<StoryDeck>(p => p
            .Add(c => c.Stories, new[] { MakeStory(storyId: 1), MakeStory(storyId: 2) })
            .Add(c => c.UserStoryInteractionStates, (IReadOnlyDictionary<int, UserStoryInteractionStateDto>?)null));

        cut.FindAll("span[aria-label='Favorite']").Should().BeEmpty(
            "null states ⇒ IsFavorite=false ⇒ inactive read-only Favorite does not render");
    }

    // ── Pagination ───────────────────────────────────────────────────────────────

    [Fact]
    public void PaginationControls_RenderedWhenTotalPagesExceedsOne()
    {
        // 25 items, page size 10 → 3 pages → PaginationControls visible
        IRenderedComponent<StoryDeck> cut = Render<StoryDeck>(p => p
            .Add(c => c.Stories, new[] { MakeStory() })
            .Add(c => c.CurrentPage, 1)
            .Add(c => c.PageSize, 10)
            .Add(c => c.TotalCount, 25));

        cut.FindComponents<PaginationControls>().Should().ContainSingle();
        // The inner nav/button structure must be visible (PaginationControls renders when TotalPages > 1)
        cut.Markup.Should().Contain("aria-label=\"Previous page\"");
    }

    [Fact]
    public void PaginationControls_HiddenWhenSinglePage_OrWhenPageSizeIsZero()
    {
        // 5 items, page size 10 → 1 page → PaginationControls self-hides (renders nothing).
        // It is still in the tree but renders nothing (@if TotalPages > 1).
        IRenderedComponent<StoryDeck> singlePage = Render<StoryDeck>(p => p
            .Add(c => c.Stories, new[] { MakeStory() })
            .Add(c => c.CurrentPage, 1)
            .Add(c => c.PageSize, 10)
            .Add(c => c.TotalCount, 5));
        singlePage.Markup.Should().NotContain("aria-label=\"Previous page\"");

        // PageSize default = 0 → TotalPages = 0 → PaginationControls self-hides too.
        IRenderedComponent<StoryDeck> noPageSize = Render<StoryDeck>(p => p
            .Add(c => c.Stories, new[] { MakeStory() }));
        noPageSize.Markup.Should().NotContain("aria-label=\"Previous page\"");
    }

    [Fact]
    public void OnPageChanged_BubblesWhenPagerEmitsPageChange()
    {
        var received = new List<int>();

        IRenderedComponent<StoryDeck> cut = Render<StoryDeck>(p => p
            .Add(c => c.Stories, new[] { MakeStory() })
            .Add(c => c.CurrentPage, 1)
            .Add(c => c.PageSize, 5)
            .Add(c => c.TotalCount, 30)
            .Add(c => c.OnPageChanged, EventCallback.Factory.Create<int>(this, page => received.Add(page))));

        // Click "Next page" — CurrentPage is 1, so next is 2
        cut.Find("[aria-label='Next page']").Click();

        received.Should().ContainSingle().Which.Should().Be(2);
    }

    // ── A story swapped for another at the same position ─────────────────────────

    [Fact]
    public void KeyedList_WhenStorySwapped_APendingToggleIsSavedToItsOwnStory()
    {
        // Without StoryDeck's @key, Blazor reuses the panel at the position, and a toggle it has not saved
        // yet shows on, and is written to, the story that took the place.
        IRenderedComponent<StoryDeck> cut = Render<StoryDeck>(p => p.Add(c => c.Stories, new[] { MakeStory(storyId: 1) }));
        _ = cut.Find("button[aria-label='Read It Later']").ClickAsync(new());

        cut.Render(p => p.Add(c => c.Stories, new[] { MakeStory(storyId: 2) }));

        cut.Find("button[aria-label='Read It Later']").HasAttribute("aria-pressed").Should().BeFalse();
        cut.WaitForAssertion(() => _fakeService.SetStateCalls.Should().ContainSingle().Which.StoryId.Should().Be(1));
    }

    [Fact]
    public void KeyedList_WhenStorySwapped_PanelReflectsNewStorysState_NotPreviousStorysState()
    {
        // ── Arrange ──────────────────────────────────────────────────────────────
        // Story A: IsFavorite = true → the active read-only Favorite span should appear.
        StoryListingDto storyA = MakeStory(storyId: 1);
        var statesA = MakeStates(
            new UserStoryInteractionStateDto(1, false, false, IsFavorite: true, false, false, false, false));

        IRenderedComponent<StoryDeck> cut = Render<StoryDeck>(p => p
            .Add(c => c.Stories, new[] { storyA })
            .Add(c => c.UserStoryInteractionStates, (IReadOnlyDictionary<int, UserStoryInteractionStateDto>)statesA));

        // Sanity: story A's Favorite span is present before the swap.
        cut.FindAll("span[aria-label='Favorite']").Should().NotBeEmpty(
            "story A has IsFavorite=true — the read-only Favorite span must appear (pre-swap sanity)");

        // ── Act: swap in story B at the same list position ───────────────────────
        // Story B: all-false — the Favorite span must NOT appear.
        StoryListingDto storyB = MakeStory(storyId: 2);
        var statesB = MakeStates(UserStoryInteractionStateDto.AllFalse(2));

        cut.Render(p => p
            .Add(c => c.Stories, new[] { storyB })
            .Add(c => c.UserStoryInteractionStates, (IReadOnlyDictionary<int, UserStoryInteractionStateDto>)statesB));

        // ── Assert ───────────────────────────────────────────────────────────────
        cut.FindAll("span[aria-label='Favorite']").Should().BeEmpty("story B has IsFavorite=false");
    }

    // ── A card whose menu is open when its story leaves the list ────────────────

    /// <summary>Behind the card it stood behind, so that the browser does not move it, which would take the focus from
    /// its menu.</summary>
    [Theory]
    [InlineData("4 1 3", "4 1 2 3")]
    [InlineData("3 4", "2 3 4")]
    [InlineData("", "2")]
    public void ACardWithAnOpenMenu_StaysInItsPlace_WithItsMarksAndWithoutItsOverlay_UntilTheMenuCloses(string listed, string open)
    {
        int[] ids = [.. listed.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse)];
        IRenderedComponent<StoryDeck> cut = Render<StoryDeck>(p => p
            .Add(c => c.Stories, [MakeStory(1), MakeStory(2), MakeStory(3)])
            .Add(c => c.UserStoryInteractionStates, MakeStates(UserStoryInteractionStateDto.AllFalse(2) with { IsFavorite = true }))
            .Add(c => c.CardOverlay, story => $"overlay of {story.StoryId}"));
        string cards() => string.Join(' ', cut.FindComponents<StoryCard>().Select(c => c.Instance.Story.StoryId));
        cut.FindAll("button[aria-label='Story options']")[1].Click();
        StoryCard card = cut.FindComponents<StoryCard>()[1].Instance;

        cut.Render(p => p.Add(c => c.Stories, [.. ids.Select(id => MakeStory(id))]).Add(c => c.UserStoryInteractionStates, MakeStates()));

        cards().Should().Be(open);
        cut.FindComponents<StoryCard>().Should().Contain(c => c.Instance == card, "its menu keeps what is typed in it");
        cut.FindAll("span[aria-label='Favorite']").Should().ContainSingle();
        cut.Markup.Should().NotContain("overlay of 2");
        cut.Find("[data-flyout-catcher]").Click();

        cards().Should().Be(listed);
    }

    /// <summary>The host shows something else by then, as after a step back to another page of the same kind.</summary>
    [Fact]
    public void ACardWithAnOpenMenu_GoesWithADeckThatIsLoadingAnew()
    {
        IRenderedComponent<StoryDeck> cut = Render<StoryDeck>(p => p.Add(c => c.Stories, [MakeStory(1), MakeStory(2)]));
        cut.FindAll("button[aria-label='Story options']")[1].Click();

        cut.Render(p => p.Add(c => c.Stories, null));
        cut.FindComponents<StoryCard>().Should().BeEmpty();
        cut.Render(p => p.Add(c => c.Stories, [MakeStory(2)]));
        cut.Render(p => p.Add(c => c.Stories, [MakeStory(3)]));

        cut.FindComponents<StoryCard>().Should().ContainSingle().Which.Instance.Story.StoryId.Should().Be(3);
    }

    /// <summary>Its views cannot be read, say, and the card gives way to a message.</summary>
    [Fact]
    public async Task ACardThatFailsWithItsMenuOpen_IsHeldNoLonger_AndTheHostIsTold()
    {
        Services.AddSingleton(ScriptedProxy.Create<IStoryReadService>(out ScriptedProxy reads));
        reads.On(nameof(IStoryReadService.GetStoryTotalViewsAsync), _ => Task.FromException<long>(new TimeoutException()));
        int told = 0;
        IRenderedComponent<StoryDeck> cut = Render<StoryDeck>(p => p
            .Add(c => c.Stories, [MakeStory(1), MakeStory(2)])
            .Add(c => c.OnMenusClosed, () => told++));
        cut.FindAll("button[aria-label='Story options']")[1].Click();

        await cut.FindButton("View stats").ClickAsync(new());
        cut.FindAll("[data-error-boundary]").Should().ContainSingle();
        told.Should().Be(1);
        cut.Render(p => p.Add(c => c.Stories, [MakeStory(1)]));

        cut.FindAll("[data-error-boundary]").Should().BeEmpty();
        cut.FindComponents<StoryCard>().Should().ContainSingle();
    }

    // ── Report (the caret's optional item) ──────────────────────────────────────

    [Fact]
    public void Report_IsInTheCaretMenu_OnlyWhenTheHostWiresIt()
    {
        // The deck forwarded EventCallback.Empty when the host wired nothing, and Empty's no-op delegate
        // reads HasDelegate == true: every card offered a Report that did nothing, and a host's
        // signed-in-only gate could not hide it (WU-TrackerFixes browser pass, 2026-10-13).
        IRenderedComponent<StoryDeck> unwired = Render<StoryDeck>(p => p
            .Add(c => c.Stories, [MakeStory(1)]));
        unwired.Find("button[aria-label='Story options']").Click();
        unwired.FindAll("button").Should().NotContain(b => b.TextContent.Trim() == "Report");

        int? reported = null;
        IRenderedComponent<StoryDeck> wired = Render<StoryDeck>(p => p
            .Add(c => c.Stories, [MakeStory(7)])
            .Add(c => c.OnReport, (int id) => reported = id));
        wired.Find("button[aria-label='Story options']").Click();
        wired.FindAll("button").Single(b => b.TextContent.Trim() == "Report").Click();
        reported.Should().Be(7);
    }

    [Fact]
    public void Report_IsNeverOfferedOnTheViewersOwnStory()
    {
        int? reported = null;
        IRenderedComponent<StoryDeck> cut = Render<StoryDeck>(p => p
            .Add(c => c.Stories, [MakeStory(1, authorId: 42), MakeStory(2, authorId: 7)])
            .Add(c => c.CurrentUserId, 42)
            .Add(c => c.OnReport, (int id) => reported = id));

        cut.FindAll("button[aria-label='Story options']")[0].Click();
        cut.FindAll("button[aria-label='Story options']")[1].Click();

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Report").Click();
        reported.Should().Be(2, "both menus are open and only the other author's story offers Report");
    }
}
