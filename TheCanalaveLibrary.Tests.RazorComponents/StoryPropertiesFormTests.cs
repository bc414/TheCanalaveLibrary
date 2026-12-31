using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render + interaction tests for <see cref="StoryPropertiesForm"/> (WU24).
/// Covers: required fields present, Rating select present, the "Status when published" select
/// gated on ShowPostApprovalStatus (WU-StoryLifecycle — the live status is never a form field),
/// InputFile present,
/// validation messages fire, OnValidSubmit callback raised on valid submit.
/// StoryPropertiesForm has no @inject (presentational) — no DI setup needed for the form itself,
/// but child TagSelector instances inject ITagReadService, so we register a no-op fake.
///
/// Not tested here: EditorView rich-text interaction (JS interop; JS runtime not available in bUnit
/// without a JS interpreter), TagSelector typeahead (async search, covered in TagSelectorTests),
/// visual Tailwind layout (human sign-off).
/// Tier: RazorComponents (bUnit).
/// </summary>
public class StoryPropertiesFormTests : BunitContext
{
    public StoryPropertiesFormTests()
    {
        // EditorView (Quill.js) makes
        // JS calls on render. Loose mode accepts any JS invocation without erroring so we can test the
        // form fields without needing a real JS runtime.
        JSInterop.Mode = JSRuntimeMode.Loose;
        // StoryPropertiesForm renders TagSelector children, which inject ITagReadService.
        Services.AddSingleton<ITagReadService>(new FakeTagReadService());
        // TagChip and TagSelector inject ISpriteReadService for sprite URL resolution.
        Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService("/sprites/themes"));
    }

    private StoryPropertiesViewModel MakeValidViewModel() => new()
    {
        Title = "Valid Story Title",
        ShortDescription = "A valid short description"
    };

    [Fact]
    public void Form_Renders_TitleInput_ShortDescriptionTextarea_AndRatingSelect()
    {
        // Merged from three one-field render tests. AllFields_HaveAccessibleNames below checks
        // naming, not presence, so the presence checks stay here.
        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(
            p => p.Add(f => f.ViewModel, MakeValidViewModel()));

        cut.Find("input[placeholder='Story title']").Should().NotBeNull();
        cut.FindAll("textarea").Should().NotBeEmpty();
        // Rating + "Status when published" (the latter only while ShowPostApprovalStatus) are
        // selects; Rating alone guarantees at least one.
        cut.FindAll("select").Should().HaveCountGreaterThan(0);
    }

    // ── WU-StoryLifecycle (owner ruling): status is off the property path ───────────────────

    [Fact]
    public void Form_NeverRendersALiveStatusSelect()
    {
        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(p =>
        {
            p.Add(f => f.ViewModel, MakeValidViewModel());
            p.Add(f => f.ShowPostApprovalStatus, true);
        });

        cut.FindAll("#story-status").Should().BeEmpty(
            "the story's live status moves only through StoryLifecyclePanel, never a form save");
    }

    [Fact]
    public void ShowPostApprovalStatus_RendersEntrySetOnly()
    {
        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(p =>
        {
            p.Add(f => f.ViewModel, MakeValidViewModel());
            p.Add(f => f.ShowPostApprovalStatus, true);
        });

        List<string> options = cut.FindAll("#story-post-approval-status option")
            .Select(o => o.GetAttribute("value")!).ToList();
        options.Should().Equal(
            [nameof(StoryStatusEnum.Draft), nameof(StoryStatusEnum.InProgress),
             nameof(StoryStatusEnum.Completed), nameof(StoryStatusEnum.OpenBeta)],
            "Draft is the 'not chosen yet' placeholder; the rest is exactly the entry set a story " +
            "can be published as");
    }

    [Fact]
    public void ShowPostApprovalStatus_False_HidesTheSelect()
    {
        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(
            p => p.Add(f => f.ViewModel, MakeValidViewModel()));

        cut.FindAll("#story-post-approval-status").Should().BeEmpty(
            "a published story changes status through the lifecycle panel, not this select");
    }

    [Fact]
    public void Form_Renders_InputFile()
    {
        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(
            p => p.Add(f => f.ViewModel, MakeValidViewModel()));

        cut.FindAll("input[type='file']").Should().NotBeEmpty();
    }

    // ── Cover: raised at once, never part of the submit (owner ruling, WU-BlobCleanup) ────────

    [Fact]
    public void PickingACoverFile_RaisesOnCoverSelected_WithThatFile()
    {
        IBrowserFile? raised = null;
        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(p =>
        {
            p.Add(f => f.ViewModel, MakeValidViewModel());
            p.Add(f => f.OnCoverSelected, (IBrowserFile file) => raised = file);
        });

        cut.FindComponent<InputFile>().UploadFiles(
            InputFileContent.CreateFromBinary([1, 2, 3], "cover.webp", contentType: "image/webp"));

        raised.Should().NotBeNull("the page uploads on pick, so the form hands the file over at once");
        raised!.Name.Should().Be("cover.webp");
        raised.ContentType.Should().Be("image/webp");
    }

    [Fact]
    public void CoverUploadBusy_DisablesThePickerAndRemove_AndShowsUploading()
    {
        StoryPropertiesViewModel vm = MakeValidViewModel();
        vm.CoverArtRelativeUrl = "/uploads/stories/1/cover-11111111-1111-1111-1111-111111111111.png";

        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(p =>
        {
            p.Add(f => f.ViewModel, vm);
            p.Add(f => f.CoverUploadBusy, true);
        });

        cut.Find("#story-cover-art").HasAttribute("disabled").Should().BeTrue();
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Remove cover")
            .HasAttribute("disabled").Should().BeTrue();
        cut.Markup.Should().Contain("Uploading…");
        cut.Find("button[type=submit]").HasAttribute("disabled").Should().BeTrue(
            "a save must not start under a cover call that commits on its own (review fixes, 2026-10-13)");
    }

    [Fact]
    public void NotBusy_ThePickerIsEnabled_AndNoUploadingText()
    {
        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(
            p => p.Add(f => f.ViewModel, MakeValidViewModel()));

        cut.Find("#story-cover-art").HasAttribute("disabled").Should().BeFalse();
        cut.Markup.Should().NotContain("Uploading…");
        cut.Find("button[type=submit]").HasAttribute("disabled").Should().BeFalse();
    }

    [Theory]
    [InlineData(true, false)]  // a save in flight
    [InlineData(false, true)]  // another write on the page (the editor's status change)
    public void ASaveOrAnotherWriteInFlight_DisablesThePickerRemoveAndSubmit(bool saving, bool otherWrite)
    {
        StoryPropertiesViewModel vm = MakeValidViewModel();
        vm.CoverArtRelativeUrl = "/uploads/stories/1/cover-11111111-1111-1111-1111-111111111111.png";
        vm.IsLoading = saving;

        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(p =>
        {
            p.Add(f => f.ViewModel, vm);
            p.Add(f => f.OtherWriteInFlight, otherWrite);
        });

        cut.Find("#story-cover-art").HasAttribute("disabled").Should().BeTrue();
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Remove cover")
            .HasAttribute("disabled").Should().BeTrue();
        cut.Markup.Should().NotContain("Uploading…", "nothing is uploading; the cover controls just wait");
        cut.Find("button[type=submit]").HasAttribute("disabled").Should().BeTrue();
    }

    [Fact]
    public void RemoveCover_RendersOnlyWhenACoverIsSet()
    {
        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(
            p => p.Add(f => f.ViewModel, MakeValidViewModel()));

        cut.FindAll("button").Should().NotContain(b => b.TextContent.Trim() == "Remove cover",
            "there is nothing to remove");
    }

    [Fact]
    public async Task RemoveCover_AsksFirst_AndRaisesOnRemoveCover_OnlyOnceAgreedTo()
    {
        StoryPropertiesViewModel vm = MakeValidViewModel();
        vm.CoverArtRelativeUrl = "/uploads/stories/1/cover-11111111-1111-1111-1111-111111111111.png";
        int raised = 0;
        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(p =>
        {
            p.Add(f => f.ViewModel, vm);
            p.Add(f => f.OnRemoveCover, () => raised++);
        });

        await cut.FindButton("Remove cover").ClickAsync(new());
        cut.Find("[role=dialog] p").TextContent.Should().Contain("deleted at once, whether or not you press Save");
        await cut.FindButton("Cancel").ClickAsync(new());
        cut.FindAll("[role=dialog]").Should().BeEmpty();
        raised.Should().Be(0);

        await cut.FindButton("Remove cover").ClickAsync(new());
        await cut.FindButton("Remove").ClickAsync(new());

        raised.Should().Be(1);
    }

    [Fact]
    public void MissingCoverFile_ShowsThePlaceholder_UntilAnotherCoverReplacesIt()
    {
        StoryPropertiesViewModel vm = MakeValidViewModel();
        vm.CoverArtRelativeUrl = "/uploads/stories/1/cover-11111111-1111-1111-1111-111111111111.png";
        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(
            p => p.Add(f => f.ViewModel, vm));

        cut.Find("img[alt='Current cover']").HasAttribute("data-hide-on-error")
            .Should().BeTrue("the prerendered image has no @onerror, so img-fallback.js must hide the miss");
        cut.Find("img[alt='Current cover']").TriggerEvent("onerror", new Microsoft.AspNetCore.Components.Web.ErrorEventArgs());

        cut.FindAll("img[alt='Current cover']").Should().BeEmpty("a missing file must not show a broken-image glyph");
        cut.Find("[role='img'][aria-label='Current cover, image missing']").TextContent.Trim().Should().Be("V");
        cut.FindAll("button").Should().Contain(b => b.TextContent.Trim() == "Remove cover");

        const string replacement = "/uploads/stories/1/cover-22222222-2222-2222-2222-222222222222.png";
        vm.CoverArtRelativeUrl = replacement;
        cut.Render(p => p.Add(f => f.ViewModel, vm));

        cut.Find("img[alt='Current cover']").GetAttribute("src").Should().Be(replacement);
    }

    [Fact]
    public void Form_Renders_SubmitButton_WithDefaultLabel()
    {
        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(
            p => p.Add(f => f.ViewModel, MakeValidViewModel()));

        cut.Find("button[type='submit']").TextContent.Trim().Should().Be("Save");
    }

    [Fact]
    public void Form_Renders_SubmitButton_WithCustomLabel()
    {
        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(p =>
        {
            p.Add(f => f.ViewModel, MakeValidViewModel());
            p.Add(f => f.SubmitLabel, "Create Story");
        });

        cut.Find("button[type='submit']").TextContent.Trim().Should().Be("Create Story");
    }

    [Fact]
    public async Task ValidSubmit_RaisesOnValidSubmit_Callback()
    {
        bool callbackFired = false;
        StoryPropertiesViewModel vm = MakeValidViewModel();

        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(p =>
        {
            p.Add(f => f.ViewModel, vm);
            p.Add(f => f.OnValidSubmit, EventCallback.Factory.Create(this, () => callbackFired = true));
        });

        await cut.Find("form").SubmitAsync();

        callbackFired.Should().BeTrue();
    }

    [Fact]
    public async Task InvalidSubmit_TitleEmpty_DoesNotRaise_OnValidSubmit()
    {
        bool callbackFired = false;
        StoryPropertiesViewModel vm = new()
        {
            Title = string.Empty,      // fails [Required]
            ShortDescription = "ok"
        };

        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(p =>
        {
            p.Add(f => f.ViewModel, vm);
            p.Add(f => f.OnValidSubmit, EventCallback.Factory.Create(this, () => callbackFired = true));
        });

        await cut.Find("form").SubmitAsync();

        callbackFired.Should().BeFalse();
    }

    [Fact]
    public void ServerValidationErrors_AreRendered_WhenPresent()
    {
        StoryPropertiesViewModel vm = MakeValidViewModel();
        vm.ServerValidationErrors.Add("Server says no.");

        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(
            p => p.Add(f => f.ViewModel, vm));

        cut.Markup.Should().Contain("Server says no.");
    }

    [Fact]
    public void IsLoading_True_DisablesSubmitButton()
    {
        StoryPropertiesViewModel vm = MakeValidViewModel();
        vm.IsLoading = true;

        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(
            p => p.Add(f => f.ViewModel, vm));

        cut.Find("button[type='submit']").HasAttribute("disabled").Should().BeTrue();
    }

    [Fact]
    public void AllFields_HaveAccessibleNames()
    {
        // WU-A11y (Structure), 2026-07-31 — the densest orphan-label file in the pre-fix survey
        // (8 of 43). See AccessibleNameAssertions for what this catches beyond check-a11y.ps1's
        // static gates.
        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(
            p => p.Add(f => f.ViewModel, MakeValidViewModel()));

        AccessibleNameAssertions.AllFieldsHaveAccessibleNames(cut);
    }

    // ── A tag or a character taken off: what belongs to it goes with it, and to no other ──────

    private static TagChipDto MakeChip(int id, string name, TagTypeEnum type) =>
        new() { TagId = id, TagName = name, TagTypeId = type, AllowCustomName = true };

    [Theory]
    [InlineData(TagTypeEnum.Setting)]
    [InlineData(TagTypeEnum.Genre)]
    [InlineData(TagTypeEnum.ContentWarning)]
    [InlineData(TagTypeEnum.CrossoverFandom)]
    public void ATagTakenOff_TakesItsOpenDetailsWithIt(TagTypeEnum type)
    {
        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(p =>
        {
            p.Add(f => f.ViewModel, MakeValidViewModel());
            p.Add(f => f.InitialTagsByType, new Dictionary<TagTypeEnum, IReadOnlyList<TagChipDto>>
            {
                [type] = [MakeChip(1, "First", type), MakeChip(2, "Second", type), MakeChip(3, "Third", type)],
            });
        });
        cut.FindComponents<FlatTagOverlayEntry>()[0].FindButton("+ add details").Click();
        cut.FindComponents<FlatTagOverlayEntry>()[2].FindButton("+ add details").Click();

        cut.FindAll("button[aria-label='Remove tag']")[0].Click();

        cut.FindComponents<FlatTagOverlayEntry>()
            .Select(e => (e.Instance.Chip.TagName, IsOpen: e.FindAll("textarea").Count > 0))
            .Should().Equal(("Second", false), ("Third", true));
    }

    /// <summary>A form with one Bulbasaur for each name, all on one chip, as the server's read answers a repeated
    /// species.</summary>
    private IRenderedComponent<StoryPropertiesForm> RenderBulbasaurs(StoryPropertiesViewModel vm, params string?[] names)
    {
        TagChipDto bulbasaur = MakeChip(21, "Bulbasaur", TagTypeEnum.Character);
        return Render<StoryPropertiesForm>(p =>
        {
            p.Add(f => f.ViewModel, vm);
            p.Add(f => f.InitialCharacterChips, [.. names.Select(_ => bulbasaur)]);
            p.Add(f => f.InitialCharacters,
                [.. names.Select(n => new StoryCharacterDto { CharacterTagId = 21, IsOc = n is not null, CustomName = n, Nuance = n })]);
            p.Add(f => f.InitialPairings, names.Length < 3 ? null : [new StoryCharacterPairingDto { MemberIndexes = [1, 2] }]);
            p.Add(f => f.OfficialNameLookup, name => Task.FromResult(
                name == "Barry" ? null : MakeChip(name == "Lucas" ? 2 : 21, name, TagTypeEnum.Character)));
        });
    }

    private static void TakeOff(IRenderedComponent<StoryPropertiesForm> cut, int row, bool byItsChip)
    {
        if (byItsChip) cut.FindComponent<TagSelector>().FindAll("button[aria-label='Remove tag']")[row].Click();
        else cut.FindComponents<CharacterEntry>()[row].FindButton("Remove").Click();
    }

    private static IEnumerable<string> Picked(IRenderedComponent<StoryPropertiesForm> cut) =>
        cut.FindComponent<PairingBuilder>().FindAll("button[aria-pressed='true']").Select(b => b.TextContent.Trim());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACharacterTakenOff_TakesItsHintAndItsPick_AndLeavesTheOthersTheirs(bool byItsChip)
    {
        StoryPropertiesViewModel vm = MakeValidViewModel();
        IRenderedComponent<StoryPropertiesForm> cut = RenderBulbasaurs(vm, "Lucas", "Nina", "Barry");
        cut.FindComponents<CharacterEntry>()[0].Find("input[type='text']").Change("Lucas");
        cut.FindComponents<CharacterEntry>()[0].Markup.Should().Contain("Use it instead");
        cut.FindComponent<PairingBuilder>().FindButton("Lucas").Click();
        cut.FindComponent<PairingBuilder>().FindButton("Nina").Click();
        Picked(cut).Should().Equal("Lucas", "Nina");

        TakeOff(cut, 0, byItsChip);

        cut.Markup.Should().NotContain("Use it instead", "Nina's name is no official tag");
        Picked(cut).Should().Equal("Nina");
        vm.SelectedCharacters.Select(c => (c.CustomName, c.Nuance)).Should().Equal(("Nina", "Nina"), ("Barry", "Barry"));
        vm.SelectedPairings.Should().ContainSingle().Which.MemberIndexes.Should().Equal(0, 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACharacterTakenOff_TakesItsOpenNoteWithIt(bool byItsChip)
    {
        IRenderedComponent<StoryPropertiesForm> cut = RenderBulbasaurs(MakeValidViewModel(), null, null);
        cut.FindComponents<CharacterEntry>()[0].FindButton("+ add a note").Click();

        TakeOff(cut, 0, byItsChip);

        cut.FindComponents<CharacterEntry>().Should().ContainSingle().Which.FindAll("textarea").Should().BeEmpty();
    }

    [Fact]
    public async Task APickedCharacter_StaysPicked_WhileThereIsNoneToPairItWith()
    {
        IRenderedComponent<StoryPropertiesForm> cut = RenderBulbasaurs(MakeValidViewModel(), "Lucas", "Nina");
        cut.FindComponent<PairingBuilder>().FindButton("Lucas").Click();

        TakeOff(cut, 1, byItsChip: false);
        IRenderedComponent<CanalaveTypeahead<TagChipDto>> search = cut.FindComponent<CanalaveTypeahead<TagChipDto>>();
        await search.InvokeAsync(() => search.Instance.OnSelected.InvokeAsync(MakeChip(1, "Cynthia", TagTypeEnum.Character)));

        Picked(cut).Should().Equal("Lucas");
    }

    /// <summary>The official tag may be the row's own, so the selector's chips read as before.</summary>
    [Fact]
    public void ACharacterMadeOfficial_KeepsItsRow_WhenAnotherIsTakenOff()
    {
        StoryPropertiesViewModel vm = MakeValidViewModel();
        IRenderedComponent<StoryPropertiesForm> cut = RenderBulbasaurs(vm, "Bulbasaur", "Nina");
        cut.FindComponent<PairingBuilder>().FindButton("Bulbasaur").Click();
        cut.FindComponents<CharacterEntry>()[0].Find("input[type='text']").Change("Bulbasaur");
        cut.FindButton("Use it instead").Click();
        Picked(cut).Should().Equal("Bulbasaur");

        TakeOff(cut, 1, byItsChip: true);

        vm.SelectedCharacters.Should().ContainSingle().Which.Nuance.Should().Be("Bulbasaur");
    }

    // ── A pick leaves the search box as it is: made anew, it lost the keyboard's focus ────────

    private static Task PickAsync(IRenderedComponent<TagSelector> selector, TagChipDto tag) => selector.InvokeAsync(
        () => selector.FindComponent<CanalaveTypeahead<TagChipDto>>().Instance.OnSelected.InvokeAsync(tag));

    [Theory]
    [InlineData(TagTypeEnum.Character)]
    [InlineData(TagTypeEnum.Setting)]
    [InlineData(TagTypeEnum.Genre)]
    [InlineData(TagTypeEnum.ContentWarning)]
    [InlineData(TagTypeEnum.CrossoverFandom)]
    public async Task ATagPicked_LeavesTheSearchBoxItWasPickedIn(TagTypeEnum type)
    {
        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(p => p.Add(f => f.ViewModel, MakeValidViewModel()));
        IRenderedComponent<TagSelector> selector = cut.FindComponents<TagSelector>().Single(s => s.Instance.TagType == type);
        CanalaveTypeahead<TagChipDto> box = selector.FindComponent<CanalaveTypeahead<TagChipDto>>().Instance;

        await PickAsync(selector, MakeChip(1, "First", type));
        await PickAsync(selector, MakeChip(2, "Second", type));

        selector = cut.FindComponents<TagSelector>().Single(s => s.Instance.TagType == type);
        selector.FindComponent<CanalaveTypeahead<TagChipDto>>().Instance.Should().BeSameAs(box);
        selector.FindComponents<TagChip>().Select(c => c.Instance.Tag.TagName).Should().Equal("First", "Second");
    }

    /// <summary>One result picked twice, as by a press made before the browser had the answer to the first.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACharacterPickedTwice_IsTwoRows_EachTakenOffByItself_AndTheChipsFollow(bool byItsChip)
    {
        StoryPropertiesViewModel vm = MakeValidViewModel();
        IRenderedComponent<StoryPropertiesForm> cut = RenderBulbasaurs(vm, "Lucas");
        TagChipDto result = MakeChip(21, "Bulbasaur", TagTypeEnum.Character);
        await PickAsync(cut.FindComponent<TagSelector>(), result);
        await PickAsync(cut.FindComponent<TagSelector>(), result);
        cut.FindComponents<CharacterEntry>()[1].Find("input[type='checkbox']").Change(true);
        vm.SelectedCharacters.Select(c => (c.CustomName, c.IsOc)).Should().Equal(("Lucas", true), (null, true), (null, false));

        TakeOff(cut, 1, byItsChip);

        vm.SelectedCharacters.Select(c => (c.CustomName, c.IsOc)).Should().Equal(("Lucas", true), (null, false));
        cut.FindComponent<TagSelector>().FindComponents<TagChip>().Should().HaveCount(2);
        TakeOff(cut, 0, byItsChip);
        vm.SelectedCharacters.Should().ContainSingle().Which.CustomName.Should().BeNull();
        cut.FindComponent<TagSelector>().FindComponents<TagChip>().Should().ContainSingle();
    }

    // ── "Also posted on" per-link verification (WU39) ────────────────

    private static readonly ExternalPlatformDto Ao3Platform = new(1, "Archive of Our Own", "archiveofourown.org", true);
    private static readonly ExternalPlatformDto OtherPlatform = new(7, "Other", null, false);

    private IRenderedComponent<StoryPropertiesForm> RenderWithSavedLink(
        VerificationStatusEnum status, bool requested, IReadOnlySet<short>? verifiedPlatformIds = null, short platformId = 1)
    {
        StoryPropertiesViewModel vm = MakeValidViewModel();
        vm.ExternalLinks =
        [
            new StoryExternalLinkEditDto
            {
                StoryExternalLinkId = 42,
                ExternalPlatformId = platformId,
                Url = "https://archiveofourown.org/works/123",
                VerificationStatus = status,
                VerificationRequested = requested
            }
        ];

        return Render<StoryPropertiesForm>(p =>
        {
            p.Add(f => f.ViewModel, vm);
            p.Add(f => f.ExternalPlatforms, (IReadOnlyList<ExternalPlatformDto>)[Ao3Platform, OtherPlatform]);
            p.Add(f => f.VerifiedPlatformIds, verifiedPlatformIds ?? new HashSet<short>());
        });
    }

    // /settings offers no account of Other to verify, so its link was sent there for one, and said to await a request, for good.
    [Fact]
    public void SavedLink_OnAPlatformWithoutVerification_ShowsNoStatus_NoRequest_AndNoHint()
    {
        IRenderedComponent<StoryPropertiesForm> cut = RenderWithSavedLink(
            VerificationStatusEnum.Unverified, requested: false, platformId: OtherPlatform.ExternalPlatformId);

        cut.FindAll("button[aria-label='Request verification']").Should().BeEmpty();
        cut.Markup.Should().NotContain("account in Settings first").And.NotContain("Not yet requested");
    }

    [Fact]
    public void SavedLink_UnverifiedPlatform_RequestButtonDisabled_WithHint()
    {
        IRenderedComponent<StoryPropertiesForm> cut = RenderWithSavedLink(
            VerificationStatusEnum.Unverified, requested: false, verifiedPlatformIds: new HashSet<short>());

        cut.Find("button[aria-label='Request verification']").HasAttribute("disabled").Should().BeTrue();
        cut.Markup.Should().Contain("verify your Archive of Our Own account");
        cut.Markup.Should().Contain("Not yet requested");
    }

    [Fact]
    public void SavedLink_VerifiedPlatform_RequestButtonEnabled()
    {
        IRenderedComponent<StoryPropertiesForm> cut = RenderWithSavedLink(
            VerificationStatusEnum.Unverified, requested: false, verifiedPlatformIds: new HashSet<short> { 1 });

        cut.Find("button[aria-label='Request verification']").HasAttribute("disabled").Should().BeFalse();
    }

    [Fact]
    public async Task SavedLink_ClickRequestVerification_RaisesCallback_WithLinkId()
    {
        (int, string?)? raised = null;
        StoryPropertiesViewModel vm = MakeValidViewModel();
        vm.ExternalLinks =
        [
            new StoryExternalLinkEditDto
            {
                StoryExternalLinkId = 42,
                ExternalPlatformId = 1,
                Url = "https://archiveofourown.org/works/123",
                VerificationStatus = VerificationStatusEnum.Rejected,
                RejectionReason = "Another author's."
            }
        ];

        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(p =>
        {
            p.Add(f => f.ViewModel, vm);
            p.Add(f => f.ExternalPlatforms, (IReadOnlyList<ExternalPlatformDto>)[Ao3Platform]);
            p.Add(f => f.VerifiedPlatformIds, (IReadOnlySet<short>)new HashSet<short> { 1 });
            p.Add(f => f.OnRequestLinkVerification, EventCallback.Factory.Create<(int, string?)>(this, press => raised = press));
        });

        await cut.Find("button[aria-label='Request verification']").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        raised.Should().Be((42, "Another author's."));
    }

    [Fact]
    public void SavedLink_PendingReview_ShowsPendingLabel_NoRequestButtonDisabledState()
    {
        IRenderedComponent<StoryPropertiesForm> cut = RenderWithSavedLink(
            VerificationStatusEnum.Unverified, requested: true, verifiedPlatformIds: new HashSet<short> { 1 });

        cut.Markup.Should().Contain("Pending moderator review");
    }

    [Fact]
    public void SavedLink_Confirmed_ShowsConfirmedLabel_NoRequestButton()
    {
        IRenderedComponent<StoryPropertiesForm> cut = RenderWithSavedLink(
            VerificationStatusEnum.Verified, requested: true, verifiedPlatformIds: new HashSet<short> { 1 });

        cut.Markup.Should().Contain("Confirmed");
        cut.FindAll("button[aria-label='Request verification']").Should().BeEmpty(
            "a confirmed link has nothing left to request");
    }

    [Fact]
    public void UnsavedLink_NoStatusLabelOrRequestButton()
    {
        // StoryExternalLinkId == 0 (unsaved) — verification status is meaningless until saved.
        StoryPropertiesViewModel vm = MakeValidViewModel();
        vm.ExternalLinks = [new StoryExternalLinkEditDto { ExternalPlatformId = 1, Url = "https://archiveofourown.org/works/123" }];

        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(p =>
        {
            p.Add(f => f.ViewModel, vm);
            p.Add(f => f.ExternalPlatforms, (IReadOnlyList<ExternalPlatformDto>)[Ao3Platform]);
        });

        cut.FindAll("button[aria-label='Request verification']").Should().BeEmpty();
    }

    [Theory]
    [InlineData("input[placeholder='https://…']", "https://archiveofourown.org/works/456", "https://archiveofourown.org/works/123 ")]
    [InlineData("select[aria-label='Platform']", "2", "1")]
    public void AChangedLink_ShowsNoStatusAndOffersNoRequest_UntilItIsAsSavedAgain(string control, string changed, string back)
    {
        IRenderedComponent<StoryPropertiesForm> cut = RenderWithSavedLink(
            VerificationStatusEnum.Unverified, requested: true, verifiedPlatformIds: new HashSet<short> { 1 });

        cut.Find(control).Change(changed);

        cut.Markup.Should().NotContain("Pending moderator review");
        cut.FindAll("button[aria-label='Request verification']").Should().BeEmpty();

        cut.Find(control).Change(back);

        cut.Markup.Should().Contain("Pending moderator review", "the save keeps the link");
        cut.FindAll("button[aria-label='Request verification']").Should().ContainSingle();
    }

    [Theory]
    [InlineData("https://www.archiveofourown.org/works/123", 1)]
    [InlineData("https://archiveofourown.org.example.com/works/123", 7)] // the save refuses it as Archive of Our Own's
    public void ATypedAddress_PicksThePlatformWhoseSiteItIsOn(string url, short platformId)
    {
        StoryPropertiesViewModel vm = MakeValidViewModel();
        vm.ExternalLinks = [new StoryExternalLinkEditDto { ExternalPlatformId = 2 }];
        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(p =>
        {
            p.Add(f => f.ViewModel, vm);
            p.Add(f => f.ExternalPlatforms, (IReadOnlyList<ExternalPlatformDto>)[Ao3Platform, OtherPlatform]);
        });

        cut.Find("input[placeholder='https://…']").Change(url);

        vm.ExternalLinks.Single().ExternalPlatformId.Should().Be(platformId);
    }

    [Fact]
    public void TypingAnAddressTheFrameworksParseThrowsOn_KeepsTheFormAndTheText()
    {
        StoryPropertiesViewModel vm = MakeValidViewModel();
        vm.ExternalLinks = [new StoryExternalLinkEditDto { ExternalPlatformId = 1 }];
        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(p =>
        {
            p.Add(f => f.ViewModel, vm);
            p.Add(f => f.ExternalPlatforms, (IReadOnlyList<ExternalPlatformDto>)[Ao3Platform]);
        });

        cut.Find("input[placeholder='https://…']").Change("\\\\\u202E");

        vm.ExternalLinks.Single().Url.Should().Be("\\\\\u202E", "the save is what refuses it, with a message");
    }

    // ── ErrorAlert adoption (the WU-ErrorHandling2 follow-up, WU-TrackerFixes) ────────────

    [Fact]
    public void ServerError_FromAnExpiredSession_OffersSignIn_AndALaterRefusalReplacesIt()
    {
        StoryPropertiesViewModel vm = MakeValidViewModel();
        vm.ShowServerError(new SessionExpiredException());

        IRenderedComponent<StoryPropertiesForm> cut = Render<StoryPropertiesForm>(p => p.Add(f => f.ViewModel, vm));
        cut.Markup.Should().Contain("session has expired");
        cut.SignInLinks().Should().Be(1, "an expired session offers the inline Sign in link");

        // The next handler's refusal replaces the list and the flag together — never a stale Sign in.
        vm.ShowServerError(new StoryValidationException(["Your story must have at least one Setting tag selected."]));
        cut.Render(p => p.Add(f => f.ViewModel, vm));
        cut.Markup.Should().NotContain("session has expired", "a failure replaces the previous one's messages");
        cut.Markup.Should().Contain("at least one Setting tag");
        cut.SignInLinks().Should().Be(0);

        vm.ClearServerErrors();
        cut.Render(p => p.Add(f => f.ViewModel, vm));
        cut.Markup.Should().NotContain("at least one Setting tag");
    }
}
