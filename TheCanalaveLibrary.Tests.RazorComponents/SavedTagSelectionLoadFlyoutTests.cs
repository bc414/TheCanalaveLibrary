using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="SavedTagSelectionLoadFlyout"/> (WU43). Covers: hidden for
/// anonymous viewers (the wrapper's bare <c>&lt;AuthorizeView&gt;</c> gate — see
/// <c>layer3-logic.md</c> "Deferring DI Behind AuthorizeView"), list rendering + nickname text-filter
/// + sort, Apply raising <see cref="SavedTagSelectionLoadFlyout.OnApply"/> with hydrated detail, what
/// the row ⋯ menu's Rename, Make-public and Overwrite each send, the last once its question is agreed to, and
/// its Delete action (via the nested <c>ConfirmDialog</c>).
///
/// <b>Not tested here:</b> what the server stores of a row action (Integration,
/// <c>SavedTagSelectionServiceTests</c>); live visual rendering (sign-off).
/// Tier: RazorComponents (bUnit, no host or DB).
/// </summary>
public class SavedTagSelectionLoadFlyoutTests : BunitContext
{
    private readonly FakeSavedTagSelectionReadService _readService = new();
    private readonly FakeSavedTagSelectionWriteService _writeService = new();
    private readonly FakeUserSettingsService _settingsService = new();
    private readonly BunitAuthorizationContext _auth;

    public SavedTagSelectionLoadFlyoutTests()
    {
        Services.AddScoped<ISavedTagSelectionReadService>(_ => _readService);
        Services.AddScoped<ISavedTagSelectionWriteService>(_ => _writeService);
        Services.AddScoped<IUserSettingsService>(_ => _settingsService);
        _auth = this.AddAuthorization(); // anonymous/not-authorized by default
    }

    [Fact]
    public void Anonymous_RendersNothing()
    {
        IRenderedComponent<SavedTagSelectionLoadFlyout> cut = Render<SavedTagSelectionLoadFlyout>();
        cut.Markup.Should().BeEmpty();
    }

    [Fact]
    public async Task ClickingButton_OpensFlyoutAndListsSelections()
    {
        _auth.SetAuthorized("user");
        _readService.MySelections =
        [
            new SavedTagSelectionSummaryDto(1, "Fluff Combo", "cozy note", false, DateTime.UtcNow, 2, 1)
        ];

        IRenderedComponent<SavedTagSelectionLoadFlyout> cut = Render<SavedTagSelectionLoadFlyout>();
        await cut.Find("button").ClickAsync(new MouseEventArgs());

        cut.Markup.Should().Contain("Fluff Combo");
        cut.Markup.Should().Contain("cozy note");
        cut.Markup.Should().Contain("2 included");
        cut.Markup.Should().Contain("1 excluded");
    }

    [Theory]
    [InlineData(null, SavedTagSelectionSortEnum.DateCreatedAsc)] // the reader's own
    [InlineData(SavedTagSelectionSortEnum.NicknameDesc, SavedTagSelectionSortEnum.NicknameDesc)]
    public async Task OpenedBeforeTheSettingsAreRead_ListsInTheReadersOwnSort_OrTheOnePickedMeanwhile(
        SavedTagSelectionSortEnum? picked, SavedTagSelectionSortEnum expected)
    {
        _auth.SetAuthorized("user");
        _settingsService.SavedTagSelectionSort = SavedTagSelectionSortEnum.DateCreatedAsc;
        TaskCompletionSource settingsRead = new();
        _settingsService.SettingsRead = settingsRead.Task;
        IRenderedComponent<SavedTagSelectionLoadFlyout> cut = Render<SavedTagSelectionLoadFlyout>();
        cut.Find("button").Click();
        if (picked is { } sort) cut.Find("select").Change(((short)sort).ToString());

        await cut.InvokeAsync(settingsRead.SetResult);

        _readService.SortsAsked.Should().Equal(expected);
        cut.Find("select").GetAttribute("value").Should().Be(((short)expected).ToString());
        cut.Markup.Should().NotContain("Loading…");
    }

    [Fact]
    public async Task NicknameFilter_NarrowsListToMatches()
    {
        _auth.SetAuthorized("user");
        _readService.MySelections =
        [
            new SavedTagSelectionSummaryDto(1, "Fluffy AUs", null, false, DateTime.UtcNow, 1, 0),
            new SavedTagSelectionSummaryDto(2, "Dark Multichapter", null, false, DateTime.UtcNow, 1, 0),
        ];

        IRenderedComponent<SavedTagSelectionLoadFlyout> cut = Render<SavedTagSelectionLoadFlyout>();
        await cut.Find("button").ClickAsync(new MouseEventArgs());

        IElement filterInput = cut.Find("input[type='search']");
        await filterInput.InputAsync(new ChangeEventArgs { Value = "fluff" });

        cut.Markup.Should().Contain("Fluffy AUs");
        cut.Markup.Should().NotContain("Dark Multichapter");
    }

    [Fact]
    public async Task NicknameFilter_NoMatches_ShowsNoMatchesMessage()
    {
        _auth.SetAuthorized("user");
        _readService.MySelections =
        [
            new SavedTagSelectionSummaryDto(1, "Fluffy AUs", null, false, DateTime.UtcNow, 1, 0),
        ];

        IRenderedComponent<SavedTagSelectionLoadFlyout> cut = Render<SavedTagSelectionLoadFlyout>();
        await cut.Find("button").ClickAsync(new MouseEventArgs());
        await cut.Find("input[type='search']").InputAsync(new ChangeEventArgs { Value = "zzz-no-match" });

        cut.Markup.Should().Contain("No matches.");
    }

    [Fact]
    public async Task NoSelections_ShowsEmptyStateMessage()
    {
        _auth.SetAuthorized("user");
        IRenderedComponent<SavedTagSelectionLoadFlyout> cut = Render<SavedTagSelectionLoadFlyout>();
        await cut.Find("button").ClickAsync(new MouseEventArgs());

        cut.Markup.Should().Contain("No saved tag selections yet.");
    }

    [Fact]
    public async Task Apply_InvokesOnApplyWithHydratedDetail()
    {
        _auth.SetAuthorized("user");
        _readService.MySelections =
        [
            new SavedTagSelectionSummaryDto(1, "Fluff Combo", null, false, DateTime.UtcNow, 1, 0)
        ];
        TagChipDto includedChip = new() { TagId = 10, TagName = "Adventure", TagTypeId = TagTypeEnum.Genre };
        SavedTagSelectionDetailDto detail = new(1, "Fluff Combo", null, false, 1, [includedChip], []);
        _readService.DetailsById[1] = detail;

        SavedTagSelectionDetailDto? received = null;
        IRenderedComponent<SavedTagSelectionLoadFlyout> cut = Render<SavedTagSelectionLoadFlyout>(p => p
            .Add(c => c.OnApply, (SavedTagSelectionDetailDto d) => received = d));

        await cut.Find("button").ClickAsync(new MouseEventArgs());
        IElement applyButton = cut.FindButton("Apply");
        await applyButton.ClickAsync(new MouseEventArgs());

        received.Should().NotBeNull();
        received!.Id.Should().Be(1);
        received.IncludedTags.Should().ContainSingle(t => t.TagId == 10);

        // Flyout closes after Apply.
        cut.Markup.Should().NotContain("Saved tag selections");
    }

    [Fact]
    public async Task ARowAction_SendsWhatItChanges_AndNothingElse()
    {
        // The rest, sent along, once undid the action clicked before it.
        _auth.SetAuthorized("user");
        _readService.MySelections = [new SavedTagSelectionSummaryDto(1, "Temp", "note", false, DateTime.UtcNow, 1, 0)];
        IRenderedComponent<SavedTagSelectionLoadFlyout> cut = Render<SavedTagSelectionLoadFlyout>(p => p
            .Add(c => c.CurrentIncludedTagIds, [10])
            .Add(c => c.CurrentExcludedTagIds, [20]));
        await cut.Find("button").ClickAsync(new MouseEventArgs());
        async Task chooseAsync(string action)
        {
            await cut.Find("button[aria-label='More actions']").ClickAsync(new MouseEventArgs());
            await cut.FindButton(action).ClickAsync(new MouseEventArgs());
        }

        await chooseAsync("Make public");
        _writeService.LastUpdate.Should().Be(new SavedTagSelectionUpdate(IsPublic: true));

        await chooseAsync("Overwrite tags with current");
        cut.Find("[aria-label='Overwrite tags?'] p").TextContent.Should().Contain("\"Temp\"");
        await cut.FindButton("Cancel").ClickAsync(new MouseEventArgs());
        _writeService.LastUpdate.Should().Be(new SavedTagSelectionUpdate(IsPublic: true), "nothing is sent before it is agreed to");

        await chooseAsync("Overwrite tags with current");
        await cut.FindButton("Overwrite").ClickAsync(new MouseEventArgs());
        _writeService.LastUpdate.Should().BeEquivalentTo(new SavedTagSelectionUpdate(IncludedTagIds: [10], ExcludedTagIds: [20]));

        await chooseAsync("Rename / edit note");
        await cut.Find("input[type=text]").InputAsync(new ChangeEventArgs { Value = "Kept" });
        await cut.Find("input[type=text]").InputAsync(new ChangeEventArgs { Value = "Temp" });
        await cut.FindButton("Save").ClickAsync(new MouseEventArgs());
        _writeService.LastUpdate.Should().Be(new SavedTagSelectionUpdate(Nickname: "Temp"), "a name typed back is still a change");

        await chooseAsync("Rename / edit note");
        await cut.Find("textarea").InputAsync(new ChangeEventArgs { Value = "" });
        await cut.FindButton("Save").ClickAsync(new MouseEventArgs());
        _writeService.LastUpdate.Should().Be(new SavedTagSelectionUpdate(Description: ""));
    }

    [Fact]
    public async Task DeleteAction_ConfirmedViaConfirmDialog_CallsDeleteAsync()
    {
        _auth.SetAuthorized("user");
        _readService.MySelections =
        [
            new SavedTagSelectionSummaryDto(1, "Temp", null, false, DateTime.UtcNow, 1, 0)
        ];

        IRenderedComponent<SavedTagSelectionLoadFlyout> cut = Render<SavedTagSelectionLoadFlyout>();
        await cut.Find("button").ClickAsync(new MouseEventArgs()); // open flyout

        // Open the row's ⋯ menu, then click Delete.
        await cut.Find("button[aria-label='More actions']").ClickAsync(new MouseEventArgs());
        IElement deleteButton = cut.FindButton("Delete");
        await deleteButton.ClickAsync(new MouseEventArgs());

        // ConfirmDialog is now open — click its destructive Confirm button (bg-danger, unambiguous
        // now that the row's ⋯ menu — the other "Delete" text — has closed).
        cut.Markup.Should().Contain("permanently deleted");
        await cut.Find("button.bg-danger").ClickAsync(new MouseEventArgs());

        _writeService.LastDeletedId.Should().Be(1);
    }

    [Fact]
    public async Task ARefusedSortChange_ShowsWhyInTheFlyout_WithSignIn()
    {
        // An expired session's refusal once reached the page's error boundary from here.
        _auth.SetAuthorized("user");
        IRenderedComponent<SavedTagSelectionLoadFlyout> cut = Render<SavedTagSelectionLoadFlyout>();
        await cut.Find("button").ClickAsync(new MouseEventArgs());

        _readService.MySelectionsException = new SessionExpiredException();
        await cut.Find("select").ChangeAsync(new ChangeEventArgs { Value = "2" });

        cut.Find("[role='alert']").TextContent.Should().Contain(new SessionExpiredException().Message);
        cut.FindAll("a").Should().Contain(a => a.TextContent.Trim() == "Sign in");
        cut.Markup.Should().NotContain("No saved tag selections yet.", "no read has said so");
    }
}
