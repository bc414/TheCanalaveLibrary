using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="ResultsFilterPanel"/> (WU23). Covers:
/// - Show* params control which axes are visible.
/// - "Apply Filters" raises OnSearch with a correct <see cref="StoryFilterDto"/>.
/// - Relevance sort hidden from dropdown when TextQuery is empty; shown when text active.
/// - InitialFilter seeds the buffered state so Apply emits the seeded values.
/// - Interaction exclusion selections are forwarded in the DTO on Apply.
///
/// <b>Not tested here:</b> TagFilter include/exclude logic (covered by TagFilterTests);
/// UserStoryInteractionFilter toggle logic (covered by UserStoryInteractionFilterTests);
/// live visual rendering (sign-off required per WU8/WU13 precedent).
/// </summary>
public class ResultsFilterPanelTests : BunitContext
{
    public ResultsFilterPanelTests()
    {
        // TagSelector injects ITagReadService and ISpriteReadService for chip rendering.
        Services.AddScoped<ITagReadService>(_ => new FakeTagReadService());
        Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService("/sprites/themes"));
        JSInterop.Mode = JSRuntimeMode.Loose;

        // TagFilter mounts SavedTagSelectionLoadFlyout/SaveDialog (WU43), both wrapped in a bare
        // <AuthorizeView> — anonymous/not-authorized by default keeps them off the DOM here (this
        // suite isn't testing that feature), matching production (hidden for anonymous viewers).
        this.AddAuthorization();
    }

    // ── Show* visibility params ──────────────────────────────────────────────────────

    [Fact]
    public void ShowTextSearch_False_NoSearchInput()
    {
        IRenderedComponent<ResultsFilterPanel> cut = Render<ResultsFilterPanel>(p => p
            .Add(c => c.ShowTextSearch, false));

        cut.FindAll("input[type='search']").Should().BeEmpty("ShowTextSearch=false must hide the FTS input");
    }

    [Fact]
    public void ShowTagFilter_False_NoTagSelectorPresent()
    {
        IRenderedComponent<ResultsFilterPanel> cut = Render<ResultsFilterPanel>(p => p
            .Add(c => c.ShowTagFilter, false));

        // TagSelector renders a typeahead <input> with placeholder; absence proves TagFilter is hidden.
        cut.FindAll("input[placeholder*='tag']").Should().BeEmpty(
            "ShowTagFilter=false must suppress the entire TagFilter axis");
    }

    [Fact]
    public void ShowInteractionFilters_False_NoCheckboxes()
    {
        IRenderedComponent<ResultsFilterPanel> cut = Render<ResultsFilterPanel>(p => p
            .Add(c => c.ShowInteractionFilters, false));

        cut.FindAll("input[type='checkbox']").Should().BeEmpty(
            "ShowInteractionFilters=false must suppress the UserStoryInteractionFilter axis");
    }

    // ── Apply emits correct DTO ──────────────────────────────────────────────────────

    [Fact]
    public async Task Apply_WithDefaultState_EmitsFilterDtoWithDefaultValues()
    {
        StoryFilterDto? emitted = null;
        IRenderedComponent<ResultsFilterPanel> cut = Render<ResultsFilterPanel>(p => p
            .Add(c => c.ShowTagFilter, false)
            .Add(c => c.ShowInteractionFilters, false)
            .Add(c => c.OnSearch, (StoryFilterDto dto) => emitted = dto));

        await cut.Find("#rfp-apply").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        emitted.Should().NotBeNull();
        emitted!.TextQuery.Should().BeNull("default text query is empty → null in DTO");
        emitted.IncludedTagIds.Should().BeEmpty();
        emitted.ExcludedTagIds.Should().BeEmpty();
        emitted.ExcludedInteractions.Should().BeEmpty();
        emitted.Page.Should().Be(1, "Apply always resets to page 1");
    }

    [Fact]
    public async Task Apply_AfterTypingText_EmitsTrimmedTextQuery()
    {
        StoryFilterDto? emitted = null;
        IRenderedComponent<ResultsFilterPanel> cut = Render<ResultsFilterPanel>(p => p
            .Add(c => c.ShowTagFilter, false)
            .Add(c => c.ShowInteractionFilters, false)
            .Add(c => c.OnSearch, (StoryFilterDto dto) => emitted = dto));

        await cut.Find("input[type='search']").TriggerEventAsync("oninput",
            new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "  Arceus  " });

        await cut.Find("#rfp-apply").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        emitted!.TextQuery.Should().Be("Arceus", "TextQuery must be trimmed");
    }

    // ── Relevance sort visibility ────────────────────────────────────────────────────

    [Fact]
    public void RelevanceSort_HiddenWhenNoTextQuery()
    {
        IRenderedComponent<ResultsFilterPanel> cut = Render<ResultsFilterPanel>(p => p
            .Add(c => c.ShowTagFilter, false)
            .Add(c => c.ShowInteractionFilters, false)
            .Add(c => c.AvailableSorts, [DefaultSortOrder.DatePublished, DefaultSortOrder.Relevance]));

        // No text entered — Relevance option must be absent from the dropdown.
        cut.FindAll("option").Select(o => o.GetAttribute("value")).Should()
            .NotContain(((short)DefaultSortOrder.Relevance).ToString(),
                "Relevance sort must be hidden when TextQuery is empty");
    }

    [Fact]
    public async Task RelevanceSort_AppearsAfterTypingText()
    {
        IRenderedComponent<ResultsFilterPanel> cut = Render<ResultsFilterPanel>(p => p
            .Add(c => c.ShowTagFilter, false)
            .Add(c => c.ShowInteractionFilters, false)
            .Add(c => c.AvailableSorts, [DefaultSortOrder.DatePublished, DefaultSortOrder.Relevance]));

        await cut.Find("input[type='search']").TriggerEventAsync("oninput",
            new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "test" });

        cut.FindAll("option").Select(o => o.GetAttribute("value")).Should()
            .Contain(((short)DefaultSortOrder.Relevance).ToString(),
                "Relevance sort must appear in the dropdown once text is entered");
    }

    [Fact]
    public async Task ARelevancePicked_GivesWayToDatePublishedWhileThereIsNoText_InWhatIsShownAndWhatIsApplied()
    {
        StoryFilterDto? emitted = null;
        IRenderedComponent<ResultsFilterPanel> cut = Render<ResultsFilterPanel>(p => p
            .Add(c => c.ShowTagFilter, false)
            .Add(c => c.ShowInteractionFilters, false)
            .Add(c => c.AvailableSorts, [DefaultSortOrder.Random, DefaultSortOrder.DatePublished, DefaultSortOrder.Relevance])
            .Add(c => c.OnSearch, (StoryFilterDto dto) => emitted = dto));
        cut.Find("input[type='search']").Input("torterra");
        cut.Find("#rfp-sort").Change(((short)DefaultSortOrder.Relevance).ToString());

        foreach ((string text, DefaultSortOrder sort) in new[] { ("", DefaultSortOrder.DatePublished), ("grotle", DefaultSortOrder.Relevance) })
        {
            cut.Find("input[type='search']").Input(text);
            await cut.Find("#rfp-apply").ClickAsync(new());

            cut.Find("#rfp-sort").GetAttribute("value").Should().Be(((short)sort).ToString());
            emitted!.Sort.Should().Be(sort, "what is applied is what the select shows");
        }
    }

    // ── InitialFilter seeds the panel ────────────────────────────────────────────────

    [Fact]
    public async Task Apply_WithInitialFilter_EmitsInitialFilterValues()
    {
        StoryFilterDto? emitted = null;
        StoryFilterDto initial = new()
        {
            Sort = DefaultSortOrder.Random,
            ExcludedInteractions = [UserStoryInteractionTypeEnum.Ignore],
            Page = 3  // Apply must reset to 1
        };

        IRenderedComponent<ResultsFilterPanel> cut = Render<ResultsFilterPanel>(p => p
            .Add(c => c.ShowTagFilter, false)
            .Add(c => c.InitialFilter, initial)
            .Add(c => c.AvailableSorts, [DefaultSortOrder.DatePublished, DefaultSortOrder.Random])
            .Add(c => c.OnSearch, (StoryFilterDto dto) => emitted = dto));

        await cut.Find("#rfp-apply").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        emitted!.Sort.Should().Be(DefaultSortOrder.Random, "InitialFilter.Sort must seed the sort dropdown");
        emitted.ExcludedInteractions.Should().Contain(UserStoryInteractionTypeEnum.Ignore,
            "InitialFilter.ExcludedInteractions must pre-check the interaction checkbox");
        emitted.Page.Should().Be(1, "Apply always resets to page 1 regardless of InitialFilter.Page");
    }

    [Fact]
    public async Task TheIncludeModeShown_IsTheFiltersOwn_AndEitherChoicePickedIsApplied()
    {
        StoryFilterDto? emitted = null;
        IRenderedComponent<ResultsFilterPanel> cut = Render<ResultsFilterPanel>(p => p
            .Add(c => c.ShowTagIncludeModeToggle, true)
            .Add(c => c.InitialFilter, new StoryFilterDto())
            .Add(c => c.OnSearch, (StoryFilterDto dto) => emitted = dto));
        AngleSharp.Dom.IElement radio(TagIncludeMode mode) => cut.FindAll("input[name='tag-include-mode']")[(int)mode];
        TagIncludeMode shown() => Enum.GetValues<TagIncludeMode>().Single(mode => radio(mode).HasAttribute("checked"));
        shown().Should().Be(TagIncludeMode.And);

        // The filter kept on the device comes back after the first render.
        cut.Render(p => p.Add(c => c.InitialFilter, new StoryFilterDto { IncludeMode = TagIncludeMode.Or }));
        shown().Should().Be(TagIncludeMode.Or);

        foreach (TagIncludeMode picked in new[] { TagIncludeMode.And, TagIncludeMode.Or })
        {
            radio(picked).Change("on");
            shown().Should().Be(picked);
            await cut.Find("#rfp-apply").ClickAsync(new());

            emitted!.IncludeMode.Should().Be(picked);
            cut.Render(p => p.Add(c => c.InitialFilter, emitted)); // the page hands the applied filter back
            shown().Should().Be(picked);
        }
    }

    // ── Late (async-resolved) InitialFilter re-syncs until first interaction ─────────

    [Fact]
    public async Task InitialFilter_ArrivingAfterFirstRender_SeedsBuffersAndCheckboxes()
    {
        // Reproduces the dispatcher shape: SearchPage/TreeSearchPage resolve the §8.7
        // default-exclusion seed in an async OnInitializedAsync, so the panel's FIRST render gets
        // no InitialFilter and the seeded filter only arrives on a later parameter set.
        StoryFilterDto? emitted = null;
        IRenderedComponent<ResultsFilterPanel> cut = Render<ResultsFilterPanel>(p => p
            .Add(c => c.ShowTagFilter, false)
            .Add(c => c.OnSearch, (StoryFilterDto dto) => emitted = dto));

        StoryFilterDto seeded = new() { ExcludedInteractions = [UserStoryInteractionTypeEnum.Ignore] };
        cut.Render(p => p.Add(c => c.InitialFilter, seeded));

        // The Ignore checkbox must now render checked (pre-fix it stayed unchecked forever)...
        cut.FindAll("input[type='checkbox']").Should().Contain(cb => cb.HasAttribute("checked"),
            "the late-arriving default-exclusion seed must reflect in the interaction checkboxes");

        // ...and Apply must emit the seeded exclusion. (#rfp-apply is the stable Apply id — the
        // interaction axis renders checkboxes, not buttons.)
        await cut.Find("#rfp-apply").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        emitted!.ExcludedInteractions.Should().Contain(UserStoryInteractionTypeEnum.Ignore);
    }

    [Fact]
    public async Task InitialFilter_AfterUserInteraction_NoLongerOverwritesUserState()
    {
        StoryFilterDto? emitted = null;
        IRenderedComponent<ResultsFilterPanel> cut = Render<ResultsFilterPanel>(p => p
            .Add(c => c.ShowTagFilter, false)
            .Add(c => c.ShowInteractionFilters, false)
            .Add(c => c.OnSearch, (StoryFilterDto dto) => emitted = dto));

        // User types a query — this is the first interaction; later param churn must not clobber it.
        await cut.Find("input[type='search']").TriggerEventAsync("oninput",
            new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "torterra" });
        cut.Render(p => p.Add(c => c.InitialFilter, new StoryFilterDto { TextQuery = "seeded" }));

        await cut.Find("#rfp-apply").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        emitted!.TextQuery.Should().Be("torterra",
            "after the user's first interaction the panel stops re-syncing from InitialFilter");
    }

    // ── Page size: the dispatcher's, echoed, never frozen ──────────────

    [Fact]
    public async Task Apply_EchoesTheInitialFiltersPageSize()
    {
        StoryFilterDto? emitted = null;
        IRenderedComponent<ResultsFilterPanel> cut = Render<ResultsFilterPanel>(p => p
            .Add(c => c.ShowTagFilter, false)
            .Add(c => c.ShowInteractionFilters, false)
            .Add(c => c.InitialFilter, new StoryFilterDto { PageSize = 50 })
            .Add(c => c.OnSearch, (StoryFilterDto dto) => emitted = dto));

        await cut.Find("#rfp-apply").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        emitted!.PageSize.Should().Be(50, "the panel echoes the dispatcher's page size, never a literal 20");
    }

    [Fact]
    public async Task PageSize_StillTracksTheDispatcher_AfterTheUsersFirstInteraction()
    {
        StoryFilterDto? emitted = null;
        IRenderedComponent<ResultsFilterPanel> cut = Render<ResultsFilterPanel>(p => p
            .Add(c => c.ShowTagFilter, false)
            .Add(c => c.ShowInteractionFilters, false)
            .Add(c => c.OnSearch, (StoryFilterDto dto) => emitted = dto));

        // The user interacts first; the dispatcher's resolved size arrives later (a late seed).
        await cut.Find("input[type='search']").TriggerEventAsync("oninput",
            new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "torterra" });
        cut.Render(p => p.Add(c => c.InitialFilter, new StoryFilterDto { TextQuery = "seeded", PageSize = 35 }));

        await cut.Find("#rfp-apply").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        emitted!.PageSize.Should().Be(35,
            "no panel control edits page size, so the interaction guard must not freeze it");
        emitted.TextQuery.Should().Be("torterra", "the guard still protects what the user did touch");
    }

    // ── Ship seeding parity (owner ruling) ────────────────────

    private static StoryFilterDto ShipSeedFilter() => new()
    {
        IncludedShips = [new ShipFilterDto { MemberTagIds = [10, 11], PairingType = CharacterPairingType.Romantic }],
        ExcludedShips = [new ShipFilterDto { MemberTagIds = [12] }]
    };

    [Fact]
    public void SeededShips_RenderTheirDispatcherResolvedLabels()
    {
        // Ships were previously the only axis with no reconstruction path: ShipFilter builds labels
        // from picked chips, so a seeded ship can only be shown if the dispatcher hands the label in.
        IRenderedComponent<ResultsFilterPanel> cut = Render<ResultsFilterPanel>(p => p
            .Add(c => c.InitialFilter, ShipSeedFilter())
            .Add(c => c.InitialIncludedShipNames, ["Ash ♥ Misty"])
            .Add(c => c.InitialExcludedShipNames, ["Brock"]));

        cut.Markup.Should().Contain("Ash ♥ Misty").And.Contain("Brock");
    }

    [Fact]
    public async Task SeededShips_SurviveApply_WithoutTheUserTouchingTheShipAxis()
    {
        StoryFilterDto? emitted = null;
        IRenderedComponent<ResultsFilterPanel> cut = Render<ResultsFilterPanel>(p => p
            .Add(c => c.InitialFilter, ShipSeedFilter())
            .Add(c => c.InitialIncludedShipNames, ["Ash ♥ Misty"])
            .Add(c => c.InitialExcludedShipNames, ["Brock"])
            .Add(c => c.OnSearch, (StoryFilterDto dto) => emitted = dto));

        await cut.Find("#rfp-apply").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        emitted!.IncludedShips.Should().ContainSingle()
            .Which.MemberTagIds.Should().Equal(10, 11);
        emitted.IncludedShips[0].PairingType.Should().Be(CharacterPairingType.Romantic);
        emitted.ExcludedShips.Should().ContainSingle().Which.MemberTagIds.Should().Equal(12);
    }

    [Fact]
    public void SeededShips_ReSyncOnLateParameterSet()
    {
        // The dispatcher resolves ship labels asynchronously, so the first render hands the panel
        // empty lists. Without the re-seed the axis would stay blank forever.
        IRenderedComponent<ResultsFilterPanel> cut = Render<ResultsFilterPanel>(p => p
            .Add(c => c.InitialFilter, new StoryFilterDto()));

        cut.Markup.Should().NotContain("Ash ♥ Misty");

        cut.Render(p => p
            .Add(c => c.InitialFilter, ShipSeedFilter())
            .Add(c => c.InitialIncludedShipNames, ["Ash ♥ Misty"])
            .Add(c => c.InitialExcludedShipNames, ["Brock"]));

        cut.Markup.Should().Contain("Ash ♥ Misty");
    }

    [Fact]
    public async Task SeededShips_StopReSyncing_OnceTheUserRemovesOne()
    {
        StoryFilterDto? emitted = null;
        IRenderedComponent<ResultsFilterPanel> cut = Render<ResultsFilterPanel>(p => p
            .Add(c => c.InitialFilter, ShipSeedFilter())
            .Add(c => c.InitialIncludedShipNames, ["Ash ♥ Misty"])
            .Add(c => c.InitialExcludedShipNames, ["Brock"])
            .Add(c => c.OnSearch, (StoryFilterDto dto) => emitted = dto));

        await cut.Find("button[aria-label='Remove ship filter']")
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        // A late re-seed must not resurrect what the user just removed.
        cut.Render(p => p
            .Add(c => c.InitialFilter, ShipSeedFilter())
            .Add(c => c.InitialIncludedShipNames, ["Ash ♥ Misty"])
            .Add(c => c.InitialExcludedShipNames, ["Brock"]));

        await cut.Find("#rfp-apply").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        emitted!.IncludedShips.Should().BeEmpty("the user's removal wins over any later seed");
    }

    [Fact]
    public void ShipListAtTheTermCeiling_SaysNoMoreCanBeAdded()
    {
        string limit = $"A filter can include at most {StoryFilterDto.MaxTerms} ships";
        IReadOnlyList<ShipFilterDto> ships(int count) =>
            [.. Enumerable.Range(1, count).Select(id => new ShipFilterDto { MemberTagIds = [id] })];

        Render<ShipFilter>(p => p.Add(c => c.InitialIncluded, ships(StoryFilterDto.MaxTerms - 1)))
            .Markup.Should().NotContain(limit);
        Render<ShipFilter>(p => p.Add(c => c.InitialIncluded, ships(StoryFilterDto.MaxTerms)))
            .Markup.Should().Contain(limit);
    }
}

// ── Test double ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// No-op ITagReadService so TagFilter can render in bUnit without a real service.
/// Knows only the tags in <see cref="SearchResults"/>: a search returns those of its type, a read by id those asked for.
/// </summary>
internal sealed class FakeTagReadService : ITagReadService
{
    public List<TagChipDto> SearchResults { get; init; } = [];

    public Task<List<TagChipDto>> SearchTagChipsAsync(TagTypeEnum type, string term) =>
        Task.FromResult(SearchResults.Where(t => t.TagTypeId == type).ToList());
    public Task<List<TagChipDto>> GetTagChipsByIdsAsync(IReadOnlyList<int> tagIds) =>
        Task.FromResult(tagIds.SelectMany(id => SearchResults.Where(t => t.TagId == id)).ToList());
    public Task<List<TagDirectoryGroupDto>> GetTagDirectoryAsync() =>
        Task.FromResult(new List<TagDirectoryGroupDto>());
}
