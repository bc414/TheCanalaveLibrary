using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="TagFilter"/>: the Saved Tag Selections Load/Save controls, the
/// <c>ApplySavedSelectionAsync</c> replace-and-remount path, late seeds, the term ceiling, and the
/// include/exclude cross-dedup reaching the selector the tag left.
///
/// <b>Key thing under test:</b> applying a saved selection must not just update internal state — it
/// must force the underlying <c>TagSelector</c>s to visually remount with the new chips (the `@key`
/// fix documented in <c>layer3-logic.md</c> "Forcing a Child to Re-Seed via @key"), and must re-emit
/// <see cref="TagFilter.OnChanged"/> so a hosting <c>ResultsFilterPanel</c> picks up the new selection.
/// Tier: RazorComponents (bUnit, no host or DB).
/// </summary>
public class TagFilterTests : BunitContext
{
    private readonly FakeSavedTagSelectionReadService _stsReadService = new();
    private readonly FakeSavedTagSelectionWriteService _stsWriteService = new();
    private readonly BunitAuthorizationContext _auth;

    public TagFilterTests()
    {
        Services.AddScoped<ITagReadService>(_ => new FakeTagReadService());
        Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService("/sprites/themes"));
        Services.AddScoped<ISavedTagSelectionReadService>(_ => _stsReadService);
        Services.AddScoped<ISavedTagSelectionWriteService>(_ => _stsWriteService);
        Services.AddScoped<IUserSettingsService>(_ => new FakeUserSettingsService());
        JSInterop.Mode = JSRuntimeMode.Loose;
        _auth = this.AddAuthorization();
    }

    [Fact]
    public void Authorized_ShowsLoadAndSaveButtons()
    {
        _auth.SetAuthorized("user");
        IRenderedComponent<TagFilter> cut = Render<TagFilter>();
        cut.Markup.Should().Contain("Load saved");
        cut.Markup.Should().Contain("Save current…");
    }

    [Fact]
    public void AllowSavedSelectionsFalse_HidesLoadAndSaveButtonsEvenWhenAuthorized()
    {
        _auth.SetAuthorized("user");
        IRenderedComponent<TagFilter> cut = Render<TagFilter>(p => p
            .Add(c => c.AllowSavedSelections, false));

        cut.Markup.Should().NotContain("Load saved");
        cut.Markup.Should().NotContain("Save current");
    }

    [Fact]
    public async Task ApplyingSavedSelection_ReplacesChipsAndReemitsOnChanged()
    {
        _auth.SetAuthorized("user");

        TagChipDto includedChip = new() { TagId = 100, TagName = "Adventure", TagTypeId = TagTypeEnum.Genre };
        TagChipDto excludedChip = new() { TagId = 200, TagName = "Angst", TagTypeId = TagTypeEnum.Genre };
        _stsReadService.MySelections =
        [
            new SavedTagSelectionSummaryDto(1, "Fluff Combo", null, false, DateTime.UtcNow, 1, 1)
        ];
        _stsReadService.DetailsById[1] = new SavedTagSelectionDetailDto(
            1, "Fluff Combo", null, false, 1, [includedChip], [excludedChip]);

        TagFilterSelection? emitted = null;
        IRenderedComponent<TagFilter> cut = Render<TagFilter>(p => p
            .Add(c => c.TagTypes, [TagTypeEnum.Genre])
            .Add(c => c.IncludeMode, TagIncludeMode.Or)
            .Add(c => c.OnChanged, (TagFilterSelection s) => emitted = s));

        // Open the Load flyout and Apply the one saved selection.
        IElement loadButton = cut.FindButton("Load saved");
        await loadButton.ClickAsync(new MouseEventArgs());
        IElement applyButton = cut.FindButton("Apply");
        await applyButton.ClickAsync(new MouseEventArgs());

        // The include/exclude TagSelectors must now display the applied chips.
        cut.Markup.Should().Contain("Adventure");
        cut.Markup.Should().Contain("Angst");

        // TagFilter re-emitted the new aggregate selection to its parent (ResultsFilterPanel).
        emitted.Should().NotBeNull();
        emitted!.IncludedTagIds.Should().Equal(100);
        emitted.ExcludedTagIds.Should().Equal(200);
        emitted.IncludeMode.Should().Be(TagIncludeMode.Or, "a saved selection is its tags alone");
    }

    // ── Late seed arrival (regression: WU-DiscoveryFilterRestore browser pass) ────────

    [Fact]
    public void LateSeed_AfterFirstRender_DisplaysItsChips()
    {
        // Found in the browser, not by the suite: the device-local filter restore resolves chips
        // only once JS interop is available, i.e. AFTER first render. TagFilter used to seed in
        // OnInitialized only, so the selectors sat visibly empty while the query behind them WAS
        // filtered — the worst kind of mismatch, because the page looks unfiltered and isn't.
        IRenderedComponent<TagFilter> cut = Render<TagFilter>(p => p
            .Add(c => c.TagTypes, [TagTypeEnum.Genre]));

        cut.Markup.Should().NotContain("Adventure");

        cut.Render(p => p
            .Add(c => c.TagTypes, [TagTypeEnum.Genre])
            .Add(c => c.IncludedTags, [new TagChipDto { TagId = 100, TagName = "Adventure", TagTypeId = TagTypeEnum.Genre }]));

        cut.Markup.Should().Contain("Adventure",
            "a seed arriving after first render must still reach the TagSelectors (@key remount)");
    }

    [Fact]
    public async Task LateSeed_DoesNotClobberTheUsersOwnEdit()
    {
        // Once the user has touched the axis, a later seed must lose.
        TagFilterSelection? emitted = null;
        IRenderedComponent<TagFilter> cut = Render<TagFilter>(p => p
            .Add(c => c.TagTypes, [TagTypeEnum.Genre])
            .Add(c => c.IncludedTags, [new TagChipDto { TagId = 100, TagName = "Adventure", TagTypeId = TagTypeEnum.Genre }])
            .Add(c => c.OnChanged, (TagFilterSelection s) => emitted = s));

        // The user removes the seeded chip (only one chip is on screen, so one remove button).
        await cut.Find("button[aria-label='Remove tag']").ClickAsync(new MouseEventArgs());
        emitted!.IncludedTagIds.Should().BeEmpty();

        // A late re-seed of the same content must not resurrect it.
        cut.Render(p => p
            .Add(c => c.TagTypes, [TagTypeEnum.Genre])
            .Add(c => c.IncludedTags, [new TagChipDto { TagId = 100, TagName = "Adventure", TagTypeId = TagTypeEnum.Genre }]));

        cut.Markup.Should().NotContain("Adventure");
    }

    [Fact]
    public async Task TagPickedInExclude_LeavesTheIncludeSelector()
    {
        // The cross-dedup took the tag out of TagFilter's lists only: the Include selector kept its
        // chip, so it showed a tag the filter no longer included, and its next change added it back.
        TagChipDto adventure = new() { TagId = 100, TagName = "Adventure", TagTypeId = TagTypeEnum.Genre };
        TagChipDto mystery = new() { TagId = 101, TagName = "Mystery", TagTypeId = TagTypeEnum.Genre };
        Services.AddScoped<ITagReadService>(_ => new FakeTagReadService { SearchResults = [adventure] });

        TagFilterSelection? emitted = null;
        IRenderedComponent<TagFilter> cut = Render<TagFilter>(p => p
            .Add(c => c.TagTypes, [TagTypeEnum.Genre])
            .Add(c => c.IncludedTags, [adventure, mystery])
            .Add(c => c.OnChanged, (TagFilterSelection s) => emitted = s));

        cut.Find("input[aria-label='Search for a Exclude genre tags tag']").Input("Ad");
        cut.WaitForAssertion(() => cut.FindAll("button[type='button']:not([aria-label])").Should().ContainSingle());
        await cut.Find("button[type='button']:not([aria-label])").ClickAsync(new MouseEventArgs());

        emitted!.IncludedTagIds.Should().Equal(101);
        emitted.ExcludedTagIds.Should().Equal(100);
        IElement[] groups = [.. cut.FindAll("[role='group']")];
        groups[0].TextContent.Should().NotContain("Adventure").And.Contain("Mystery");
        groups[1].TextContent.Should().Contain("Adventure");

        // The Include selector's next change carries only what it shows.
        await cut.FindAll("[role='group']")[0].QuerySelector("button[aria-label='Remove tag']")!.ClickAsync(new MouseEventArgs());
        emitted.IncludedTagIds.Should().BeEmpty();
        emitted.ExcludedTagIds.Should().Equal(100);
    }

    [Fact]
    public void IncludeListAtTheTermCeiling_OffersNoMoreIncludes_AndSaysWhy()
    {
        // The server reads each list cut to MaxTerms, so a chip past it would show as filtering
        // while the results ignored it.
        IRenderedComponent<TagFilter> cut = Render<TagFilter>(p => p
            .Add(c => c.TagTypes, [TagTypeEnum.Genre])
            .Add(c => c.IncludedTags, [.. Enumerable.Range(1, StoryFilterDto.MaxTerms)
                .Select(id => new TagChipDto { TagId = id, TagName = $"Tag {id}", TagTypeId = TagTypeEnum.Genre })]));

        cut.FindAll("input[aria-label='Search for a Include genre tags tag']").Should().BeEmpty();
        cut.FindAll("input[aria-label='Search for a Exclude genre tags tag']").Should().ContainSingle();
        cut.Markup.Should().Contain($"A filter can include at most {StoryFilterDto.MaxTerms} tags");
    }
}
