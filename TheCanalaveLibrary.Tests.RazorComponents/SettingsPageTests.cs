using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// What <see cref="SettingsPage"/> does with a write the server refuses: a discovery-default toggle
/// kept its new state, and a revealed item's removal replaced the page. And with one it accepts: a mature-content change
/// loaded the page anew, over its message and what was typed in the other sections, and the pages opened next went on
/// showing the reader preferences and the sprites from before. The sub-forms have tests of their own.
/// Tier: RazorComponents (bUnit, no host or DB).
/// </summary>
public class SettingsPageTests : BunitContext
{
    private readonly FakeUserSettingsService _settings = new();
    private readonly ScriptedProxy _discovery;
    private readonly ScriptedProxy _reveals;

    public SettingsPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose; // the bio's Quill editor

        IActiveUserContext viewer = ScriptedProxy.Create<IActiveUserContext>(out ScriptedProxy viewerScript);
        viewerScript.On("get_UserId", _ => 1);
        IThemeReadService themes = ScriptedProxy.Create<IThemeReadService>(out ScriptedProxy themeScript);
        themeScript.On(nameof(IThemeReadService.GetThemesAsync), _ => Task.FromResult<IReadOnlyList<ThemeDto>>(
            [new(1, "Pokémon", "pokemon"), new(2, "Sinnoh", "sinnoh")]));
        IBadgeWriteService badges = ScriptedProxy.Create<IBadgeWriteService>(out ScriptedProxy badgeScript);
        badgeScript.On(nameof(IBadgeReadService.GetMyBadgesForCurationAsync), _ => Task.FromResult<IReadOnlyList<EarnedBadgeDto>>([]));
        IContentRevealService reveals = ScriptedProxy.Create<IContentRevealService>(out _reveals);
        _reveals.On(nameof(IContentRevealService.GetMyRevealsAsync), _ => Task.FromResult<IReadOnlyList<RevealDisplayDto>>([]));
        IExternalVerificationWriteService verification = ScriptedProxy.Create<IExternalVerificationWriteService>(out ScriptedProxy verificationScript);
        verificationScript.On(nameof(IExternalVerificationWriteService.EnsureMyVerificationCodeAsync), _ => Task.FromResult("code"));
        IDiscoveryFilterSettingsService discovery = ScriptedProxy.Create<IDiscoveryFilterSettingsService>(out _discovery);
        _discovery.On(nameof(IDiscoveryFilterSettingsService.GetMyMatrixAsync), _ => Task.FromResult<IReadOnlyList<DiscoveryFilterModeDto>>(
        [
            Mode(SiteSearchModes.SearchPage, "Search Page"),
            Mode(SiteSearchModes.AlsoFavorited, "Also Favorited"),
        ]));

        Services.AddSingleton<IUserSettingsService>(_settings);
        Services.AddSingleton<IUserProfileReadService>(new FakeUserProfileReadService());
        Services.AddSingleton<IStoryReadService>(new FakeStoryReadService());
        Services.AddSingleton<IExternalVerificationReadService>(new EmptyExternalVerificationWriteService());
        Services.AddSingleton(verification);
        Services.AddSingleton(viewer);
        Services.AddSingleton(themes);
        Services.AddSingleton(badges);
        Services.AddSingleton(reveals);
        Services.AddSingleton(discovery);
    }

    private static DiscoveryFilterModeDto Mode(string key, string name) => new(key, name,
    [
        new DiscoveryFilterRowDto(UserStoryInteractionFilters.Favorited, UserStoryInteractionTypeEnum.Favorite, false, false),
        new DiscoveryFilterRowDto(UserStoryInteractionFilters.Ignored, UserStoryInteractionTypeEnum.Ignore, true, true),
    ]);

    private static IReadOnlyList<IElement> Toggles(IRenderedComponent<SettingsPage> cut) =>
        cut.FindComponent<DiscoverySettingsForm>().FindAll("input[type='checkbox']");

    private static IEnumerable<bool> States(IRenderedComponent<SettingsPage> cut) =>
        Toggles(cut).Select(t => t.HasAttribute("checked"));

    [Fact]
    public void ARefusedDiscoveryToggle_GoesBackToItsValue_AndSaysWhyBesideItsRow()
    {
        TaskCompletionSource write = new();
        _discovery.On(nameof(IDiscoveryFilterSettingsService.SetOverrideAsync), _ => write.Task);
        IRenderedComponent<SettingsPage> cut = Render<SettingsPage>();

        Toggles(cut)[2].Change(true);
        States(cut).Should().Equal([false, true, true, true], "the toggle shows its new state while the write is in flight");

        write.SetException(new SessionExpiredException());

        cut.WaitForAssertion(() => States(cut).Should().Equal([false, true, false, true], "the write was refused, so the stored value stands"));
        IElement alert = cut.FindAll("[role='alert']").Should().ContainSingle("the banner at the page's top does not repeat it").Subject;
        alert.TextContent.Should().Contain("session has expired");
        cut.FindComponent<DiscoverySettingsForm>().FindAll("label, [role='alert']").Select(e => e.HasAttribute("role"))
            .Should().Equal([false, false, false, true, false], "the message is beside the refused row, the third");
        alert.ParentElement!.QuerySelectorAll("a").Should().ContainSingle(a => a.TextContent.Trim() == "Sign in");

        _discovery.On(nameof(IDiscoveryFilterSettingsService.SetOverrideAsync), _ => Task.CompletedTask);
        Toggles(cut)[2].Change(true);

        States(cut).Should().Equal(false, true, true, true);
        cut.Markup.Should().NotContain("session has expired", "an accepted toggle clears the refusal");
    }

    /// <summary>On a circuit the second click of a double click can be on its way before the first has
    /// disabled the checkbox, and reaches the page during the first write or just after it.</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task ASecondClick_IsSavedAfterTheFirst_AndSaysWhatBecameOfItself(
        bool firstIsSaved, bool secondArrivesAfterTheFirstWrite, bool secondIsSaved)
    {
        TaskCompletionSource first = new(), second = new();
        Queue<Task> writes = new([first.Task, second.Task]);
        _discovery.On(nameof(IDiscoveryFilterSettingsService.SetOverrideAsync), _ => writes.Dequeue());
        IRenderedComponent<SettingsPage> cut = Render<SettingsPage>();
        // The event itself: a rendered checkbox is disabled by now.
        Task click(bool isEnabled) => cut.InvokeAsync(() => cut.FindComponent<DiscoverySettingsForm>().Instance.OnToggle
            .InvokeAsync((SiteSearchModes.AlsoFavorited, UserStoryInteractionFilters.Favorited, isEnabled)));

        Task firstClick = click(true);
        Task? secondClick = secondArrivesAfterTheFirstWrite ? null : click(false);
        if (secondClick is not null) States(cut).Should().Equal([false, true, false, true], "the box shows the last click");
        writes.Should().ContainSingle("one write is sent at a time");
        if (firstIsSaved) first.SetResult(); else first.SetException(new SessionExpiredException());
        secondClick ??= click(false);
        if (secondIsSaved) second.SetResult(); else second.SetException(new SessionExpiredException());
        await Task.WhenAll(firstClick, secondClick);

        States(cut).Should().Equal(false, true, firstIsSaved && !secondIsSaved, true);
        cut.FindAll("[role='alert']").Should().ContainSingle()
            .Which.TextContent.Should().Contain(secondIsSaved ? "Discovery default saved." : "session has expired");
    }

    [Fact]
    public void AnotherSectionsRefusal_ShowsAtThePagesTop_NotBesideTheRefusedRow()
    {
        TaskCompletionSource privacyWrite = new();
        _settings.PrivacyWrite = privacyWrite.Task;
        _discovery.On(nameof(IDiscoveryFilterSettingsService.SetOverrideAsync), _ => Task.FromException(new SessionExpiredException()));
        IRenderedComponent<SettingsPage> cut = Render<SettingsPage>();

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save Privacy Settings").Click();
        Toggles(cut)[2].Change(true);
        cut.FindComponent<DiscoverySettingsForm>().FindAll("[role='alert']").Should().ContainSingle();

        privacyWrite.SetException(new UserSettingsValidationException(["Privacy refused."]));

        cut.WaitForAssertion(() => cut.FindAll("[role='alert']").Should().ContainSingle()
            .Which.TextContent.Should().Contain("Privacy refused."));
        cut.FindComponent<DiscoverySettingsForm>().FindAll("[role='alert']").Should().BeEmpty();
    }

    [Fact]
    public void ARefusedRevealRemoval_KeepsTheItem_AndSaysWhy_AndAnAcceptedOneDropsIt()
    {
        _reveals.On(nameof(IContentRevealService.GetMyRevealsAsync), _ => Task.FromResult<IReadOnlyList<RevealDisplayDto>>(
        [
            new(RevealedEntityType.Story, 5, "First Reveal", DateTime.UtcNow),
            new(RevealedEntityType.Group, 5, "Second Reveal", DateTime.UtcNow),
        ]));
        _reveals.On(nameof(IContentRevealService.RemoveAsync), _ => Task.FromException(new SessionExpiredException()));
        IRenderedComponent<SettingsPage> cut = Render<SettingsPage>();

        cut.FindButton("Remove").Click();

        Titles().Should().Equal("First Reveal", "Second Reveal");
        cut.Find("[role='alert']").TextContent.Should().Contain("session has expired");
        cut.SignInLinks().Should().Be(1);

        _reveals.On(nameof(IContentRevealService.RemoveAsync), _ => Task.CompletedTask);
        cut.FindButton("Remove").Click();

        Titles().Should().Equal("Second Reveal");
        cut.SignInLinks().Should().Be(0, "an accepted removal clears the refusal");

        IEnumerable<string> Titles() => cut.FindComponent<RevealManagementList>().FindAll("li a").Select(a => a.TextContent);
    }

    [Theory]
    [InlineData(false, "Privacy settings saved.")]
    [InlineData(true, "session has expired")]
    public void AMatureContentChange_SaysWhatBecameOfIt_AndKeepsWhatIsTypedInTheOtherSections(bool refused, string says)
    {
        if (refused) _settings.PrivacyWrite = Task.FromException(new SessionExpiredException());
        IRenderedComponent<SettingsPage> cut = Render<SettingsPage>();
        IRenderedComponent<PrivacySettingsForm> form = cut.FindComponent<PrivacySettingsForm>();
        cut.Find("#font-size").Change("31");

        form.FindAll("label").Single(l => l.TextContent.Contains("Show mature")).QuerySelector("input")!.Change(true);
        form.FindAll("button").Single(b => b.TextContent.Trim() == "Save Privacy Settings").Click();

        cut.FindAll("[role='alert']").Should().ContainSingle().Which.TextContent.Should().Contain(says);
        cut.Find("#font-size").GetAttribute("value").Should().Be("31");
        Services.GetRequiredService<BunitNavigationManager>().History.Should().BeEmpty("a page loaded anew loses both");
    }

    [Fact]
    public void WhatTheReaderAndAppearanceSectionsSave_IsWhatEveryPageShowsNext()
    {
        this.AddAuthorization().SetAuthorized("reader");
        this.AddPersistentComponentState();
        Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService("/sprites/themes"));
        IRenderedComponent<ThemeContextProvider> cut = Render<ThemeContextProvider>(sprites => sprites
            .AddChildContent<ReaderDisplayProvider>(reader => reader
                .AddChildContent<SettingsPage>()
                .AddChildContent<RichTextView>(p => p.Add(v => v.HtmlContent, "A chapter."))
                .AddChildContent<TagChip>(p => p.Add(c => c.Tag,
                    new TagChipDto { TagId = 1, TagName = "Pikachu", TagTypeId = TagTypeEnum.Character, SpriteIdentifier = "25" }))));
        string chapter() => cut.FindComponent<RichTextView>().Markup;
        string? sprite() => cut.FindComponent<TagChip>().Find("img").GetAttribute("src");
        chapter().Should().Contain("font-size: 16px");
        sprite().Should().Be("/sprites/themes/pokemon/animated/25.webp");

        cut.Find("#font-size").Change("31");
        chapter().Should().Contain("font-size: 16px", "it is not saved yet");
        cut.FindButton("Save Reader Preferences").Click();
        cut.Find("#theme-select").Change("2");
        cut.FindComponent<AppearanceSettingsForm>().Find("input[type='checkbox']").Change(false);
        cut.FindButton("Save Appearance").Click();

        chapter().Should().Contain("font-size: 31px");
        sprite().Should().Be("/sprites/themes/sinnoh/static/25.png");
    }

    [Fact]
    public void APictureOverTheLimit_IsRefusedWithTheLimit_NotAsAFaultOfTheSites()
    {
        IRenderedComponent<SettingsPage> cut = Render<SettingsPage>();

        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromBinary(
            new byte[5 * 1024 * 1024 + 1], "me.png", contentType: "image/png"));

        cut.WaitForAssertion(() => cut.Find("[role='alert']").TextContent.Should().Contain("Images can be at most 5 MB."));
    }

    [Fact]
    public void ThePicturesPicker_IsMarkedEmpty_SoALostPickEmptiesIt() =>
        Render<SettingsPage>().Find("#profile-picture").GetAttribute("data-stores-at-once")
            .Should().Be("", "lost-changes.js puts it back to this, and a file input's value can be set to nothing else");
}
