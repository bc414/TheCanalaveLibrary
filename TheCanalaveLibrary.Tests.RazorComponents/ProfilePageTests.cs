using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.LateAnswerTests;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Soundness tests for <see cref="ProfilePage"/> (WU-ComponentSoundness).
///
/// Verifies that in-place tab navigation (router-intercepted <c>&lt;a href&gt;</c>) correctly reloads
/// the tab payload on the same component instance. Pre-fix, the load was in <c>OnInitializedAsync</c>
/// only and did not re-fire on param change; post-fix it runs in <c>OnParametersSetAsync</c> with a
/// changed-tab guard.
///
/// The test observable: the bio text that <c>GetProfileTextAsync</c> returns for the Profile tab must
/// appear in the markup on Profile tab and be absent on Blog tab, and vice versa — if the lifecycle
/// fix did not fire on tab switch, the old tab's markup would linger or the new tab's content would
/// be missing.
///
/// <b>Services under test:</b> The lifecycle reload path in <see cref="ProfilePage"/> — specifically
/// that <c>OnParametersSetAsync</c> calls <c>ReadBannerAsync</c> + <c>LoadTabPayloadAsync</c> when
/// the Tab route parameter changes.
///
/// <b>Not tested here:</b>  ChapterReadingPage (JS-interop + multi-service; covered by manual
/// boot gate), Tailwind layout (human sign-off), what FollowButton and VouchButton do by themselves
/// (see FollowButtonTests / VouchButtonTests).
///
/// <b>Tier:</b> RazorComponents (bUnit, no host or DB).
/// </summary>
public class ProfilePageTests : BunitContext
{
    private const int TestUserId = 1;
    private const string BioText = "This is the test bio.";
    private const string BlogPostTitle = "Blog Post Alpha";

    private readonly FakeUserProfileReadService _profileService;
    private readonly FakeBlogPostReadService _blogService;
    private readonly FakeStoryReadService _storyReadService = new();
    private readonly FakeUserSettingsService _settingsService = new();
    private readonly FakeInteractionReadService _interactionReadService = new();
    private readonly FakeReportSubmissionService _reports = new() { Reasons = [new ReportReasonDto(1, "Spam", null)] };

    // The viewer: anonymous unless a test calls SignInAs before rendering. AddAuthorization (not a
    // bare cascading value) because the story tabs' TagFilter renders an AuthorizeView.
    private readonly BunitAuthorizationContext _auth;

    public ProfilePageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;

        // Minimal public profile header. AllowProfileComments=Nobody keeps CommentSection
        // off the DOM for the Profile tab, so ICommentWriteService is not required here.
        var header = new ProfileHeaderDto(
            UserId: TestUserId,
            Username: "TestUser",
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

        _profileService = new FakeUserProfileReadService(header) { BioHtml = BioText };
        _blogService = new FakeBlogPostReadService
        {
            AuthorResult = (
                [new BlogPostListingDto(1, BlogPostTitle, "Snippet", DateTime.UtcNow, Rating.T, false)],
                TotalCount: 1)
        };

        Services.AddScoped<IUserProfileReadService>(_ => _profileService);
        Services.AddScoped<IFollowingReadService>(_ => new FakeFollowingWriteService());
        Services.AddScoped<IFollowingWriteService>(_ => new FakeFollowingWriteService());
        Services.AddScoped<IStoryReadService>(_ => _storyReadService);
        Services.AddScoped<IUserStoryInteractionReadService>(_ => _interactionReadService);
        // A listed story's card nests UserStoryInteractionPanel (write service) and, for a signed-in
        // viewer, AddToCustomListMenu's inner half (the story-tab Report tests).
        Services.AddScoped<IUserStoryInteractionWriteService>(_ => new FakeUserStoryInteractionWriteService());
        Services.AddScoped<ICustomListWriteService>(_ => new FakeCustomListWriteService());
        Services.AddScoped<IRecommendationReadService>(_ => new FakeRecommendationReadService());
        Services.AddScoped<IBlogPostReadService>(_ => _blogService);
        Services.AddScoped<ISeriesReadService>(_ => new FakeSeriesReadService());
        Services.AddScoped<ISavedTagSelectionReadService>(_ => new FakeSavedTagSelectionReadService());
        Services.AddScoped<ISavedTagSelectionWriteService>(_ => new FakeSavedTagSelectionWriteService());
        // WU-CustomLists — ProfilePage now loads the Lists tab via ICustomListReadService.
        Services.AddScoped<ICustomListReadService>(_ => new FakeCustomListWriteService());
        Services.AddScoped<IToastService>(_ => new ToastService());
        // WU-UserModeration — the page's single ReportDialog moved out of the Stories tab to page
        // level (the banner's "Report user" control is on every tab), so it now renders always.
        Services.AddScoped<IReportSubmissionService>(_ => _reports);
        // WU-Seo — ProfilePage now renders <SocialMetaTags>, which needs IPublicUrlProvider.
        // PublicUrlProvider is a pure Core class (no host dependency); a fixed test base is fine.
        Services.AddScoped<IPublicUrlProvider>(_ => new PublicUrlProvider("https://test.local"));

        // The story tabs size their page from the viewer's DefaultPaginationSize.
        Services.AddScoped<IUserSettingsService>(_ => _settingsService);
        // The story tabs' ResultsFilterPanel: TagSelector/ShipFilter inject ITagReadService, TagChip
        // ISpriteReadService.
        Services.AddScoped<ITagReadService>(_ => new FakeTagReadService());
        Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService("/sprites/themes"));

        // AuthenticationState cascade: anonymous by default (see SignInAs).
        _auth = this.AddAuthorization();
    }

    // ── Lifecycle-reload test ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Verifies that switching the Tab route parameter on the same ProfilePage instance triggers a
    /// reload of the tab payload via OnParametersSetAsync (the soundness fix).
    ///
    /// Pre-fix: load ran only in OnInitializedAsync; switching tabs via the router-intercepted
    /// &lt;a href&gt; strips did not re-run that method, so the profile-tab bio text would linger on
    /// the blog tab (stale content).
    ///
    /// Post-fix: OnParametersSetAsync detects a tab change, calls LoadTabPayloadAsync for the new
    /// tab, and the markup reflects the new tab's data.
    /// </summary>
    [Fact]
    public void TabSwitch_OnSameInstance_ReloadsTabPayload()
    {
        // Start on the Profile tab — bio text should be visible.
        IRenderedComponent<ProfilePage> cut = Render<ProfilePage>(p => p
            .Add(c => c.UserId, TestUserId)
            .Add(c => c.Tab, "profile"));

        cut.Markup.Should().Contain(BioText,
            "Profile tab bio text must appear on initial render");
        cut.Markup.Should().NotContain(BlogPostTitle,
            "Blog tab content must not appear on the Profile tab");

        // Simulate same-component tab navigation (router reuses the instance and calls
        // SetParametersAsync — which triggers OnParametersSetAsync with the new Tab value).
        cut.Render(p => p
            .Add(c => c.UserId, TestUserId)
            .Add(c => c.Tab, "blog"));

        // Post-fix: OnParametersSetAsync detects Tab changed → calls LoadBlogAsync → blog post appears.
        cut.Markup.Should().Contain(BlogPostTitle,
            "Blog tab title must appear after tab switch — OnParametersSetAsync reloaded the payload");
        cut.Markup.Should().NotContain(BioText,
            "Profile tab bio text must not appear on the Blog tab after reload");
    }

    // A vouch-list link navigates in place to another profile: the head outlet renders the old title
    // fragment after the reload has started, so the page keeps a header the title can read.
    [Fact]
    public void MovingToAnotherProfile_TitlesTheNewProfile_WithoutThrowing()
    {
        var host = Render<InPlaceNavigationHost>(p => p.Add(h => h.Page, ProfileOf(TestUserId)));
        host.WaitForAssertion(() => host.Find("title").TextContent.Should().Be("TestUser — Profile"));

        _profileService.Header = _profileService.Header! with { UserId = 2, Username = "OtherUser" };
        _profileService.HeaderYields = true;
        host.Render(p => p.Add(h => h.Page, ProfileOf(2)));

        host.WaitForAssertion(() => host.Find("title").TextContent.Should().Be("OtherUser — Profile"));
    }

    private static RenderFragment ProfileOf(int userId) => builder =>
    {
        builder.OpenComponent<ProfilePage>(0);
        builder.AddComponentParameter(1, nameof(ProfilePage.UserId), userId);
        builder.CloseComponent();
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyingASelectionItsOwnerDeleted_ShowsTheRefusal_AndDropsItsCard(bool reloadFails)
    {
        const string refused = "The saved selection you're copying no longer exists.";
        List<SavedTagSelectionDetailDto> selections = [new(5, "Fluff", null, true, TestUserId, [], [])];
        Exception? reloadFailure = null;
        Services.AddSingleton(ScriptedProxy.Create<ISavedTagSelectionReadService>(out ScriptedProxy reads));
        reads.On(nameof(ISavedTagSelectionReadService.GetPublicSelectionsByUserAsync),
            _ => reloadFailure is null ? Task.FromResult(selections) : Task.FromException<List<SavedTagSelectionDetailDto>>(reloadFailure));
        Services.AddSingleton(ScriptedProxy.Create<ISavedTagSelectionWriteService>(out ScriptedProxy writes));
        writes.On(nameof(ISavedTagSelectionWriteService.CopyPublicSelectionAsync),
            _ => Task.FromException<int>(new SavedTagSelectionValidationException([refused])));
        _auth.SignInAs(99);
        IRenderedComponent<ProfilePage> cut = Render<ProfilePage>(p => p
            .Add(c => c.UserId, TestUserId)
            .Add(c => c.Tab, ProfileTabSlug.For(ProfileTab.TagSelections)));
        selections = [];
        if (reloadFails) reloadFailure = new SessionExpiredException();

        await cut.FindButton("Add to my filters").ClickAsync(new());

        cut.FindAll("[role=alert]").Should().ContainSingle().Which.TextContent.Should().Contain(refused);
        cut.SignInLinks().Should().Be(reloadFails ? 1 : 0);
        cut.FindAll("button").Count(b => b.TextContent.Trim() == "Add to my filters").Should().Be(reloadFails ? 1 : 0);
    }

    // ── Follow and Vouch, which the page holds for a banner that each tab draws anew ───────────

    private static readonly UserRelationshipStateDto Followed = new(true, true, false, 4), Vouched = new(true, true, true, 5);
    private const string AtTheLimit = "Vouch, at the limit";

    private static Route Profile(string tab, int userId = 7) => new() { ["UserId"] = userId, ["Tab"] = tab };

    /// <summary>The banner's Follow, bell and Vouch, by what each says.</summary>
    private static string[] Controls(IRenderedComponent<DynamicComponent> cut) =>
        [.. cut.FindAll("h1 ~ div button").Where(b => b.Closest("[role=dialog]") is null).Select(b => b.HasAttribute("title") && b.TextContent.Trim() == "Vouch"
            ? AtTheLimit : b.GetAttribute("aria-label") ?? b.TextContent.Trim())];

    public sealed record Change(string Name, UserRelationshipStateDto Opened, string Write, Exception? Refusal, string[] Shown,
        params Action<IRenderedComponent<DynamicComponent>>[] Act)
    {
        public override string ToString() => Name;
    }

    public static TheoryData<Change> Changes()
    {
        Action<IRenderedComponent<DynamicComponent>> bell = cut => cut.Find("[aria-label='Disable alerts']").Click();
        return
        [
            new("follow", new(false, false, false, 4), "FollowAsync", null, ["Following", "Disable alerts", "Vouch"], Press("Follow")),
            new("unfollow", Followed, "UnfollowAsync", null, ["Follow"], Press("Following")),
            new("alerts off", Followed, "SetReceiveAlertsAsync", null, ["Following", "Enable alerts", "Vouch"], bell),
            new("alerts refused, the follow gone", Followed, "SetReceiveAlertsAsync", new FollowingValidationException(["Gone."]), ["Follow"], bell),
            new("vouch", Followed, "VouchAsync", null, ["Following", "Disable alerts", "✓ Vouched"], Press("Vouch"), Press("Submit vouch")),
            new("vouch refused at the limit", Followed, "VouchAsync", new VouchLimitException(), ["Following", "Disable alerts", AtTheLimit],
                Press("Vouch"), Press("Submit vouch")),
            new("vouch removed at the limit", Vouched, "RemoveVouchAsync", null, ["Following", "Disable alerts", "Vouch"], Press("✓ Vouched")),
        ];
    }

    [Theory]
    [MemberData(nameof(Changes), DisableDiscoveryEnumeration = true)]
    public async Task WhatAPressMadeOfTheRelationship_IsShownOnEveryTab_ThoughItCannotBeReadAgain(Change change)
    {
        await using AnswerDesk desk = new();
        desk.Answers[nameof(IFollowingReadService.GetRelationshipStateAsync)] = change.Opened;
        desk.Answers[nameof(IFollowingWriteService.FollowAsync)] = desk.Answers[nameof(IFollowingWriteService.VouchAsync)] = true;
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ProfilePage), Profile("lists"));
        await desk.SettleAsync();
        desk.HoldNext(change.Write, change.Refusal);
        foreach (Action<IRenderedComponent<DynamicComponent>> step in change.Act) step(cut);
        desk.RefuseNext(nameof(IFollowingReadService.GetRelationshipStateAsync), new InvalidOperationException("A fault."));

        await desk.ReleaseAsync();

        Controls(cut).Should().Equal(change.Shown);
        string alerts = string.Join(' ', cut.FindAll("[role=alert]").Select(a => a.TextContent));
        alerts.Should().Contain("What is shown above the tabs is out of date.");
        if (change.Refusal is not null) alerts.Should().Contain(change.Refusal.Message);

        AnswerDesk.Move(cut, Profile("blog"));
        await desk.SettleAsync();
        Controls(cut).Should().Equal(change.Shown);
    }

    // The last vouch was given in another tab, and other members followed, since the page was opened.
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // after a full load, whose snapshot the framework supplies again on the first change of tab
    public async Task AfterAFollow_EveryTabShowsWhatIsStored_TheFollowersIncluded(bool restored)
    {
        ProfileHeaderDto header(int followers) => _profileService.Header! with { UserId = 7, Stats = new(0, 0, followers, 0, 0, 0, 0, 0, 0, 0, 0) };
        await using AnswerDesk desk = new(services => services.AddSupplyValueFromPersistentComponentStateProvider());
        desk.Answers[nameof(IUserProfileReadService.GetProfileHeaderAsync)] = header(5);
        desk.Answers[nameof(IFollowingReadService.GetRelationshipStateAsync)] = new UserRelationshipStateDto(false, false, false, 4);
        if (restored) await desk.RestoreDeclarativeStateAsync(new ProfilePage { Header = header(5) });
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ProfilePage), Profile("lists"));
        await desk.SettleAsync();
        cut.Find("h1").Closest("div.px-4")!.TextContent.Should().Contain("5 followers");

        desk.Answers[nameof(IUserProfileReadService.GetProfileHeaderAsync)] = header(8);
        desk.Answers[nameof(IFollowingReadService.GetRelationshipStateAsync)] = Followed with { OutgoingVouchCount = 5 };
        Press("Follow")(cut);
        await desk.SettleAsync();

        foreach (string tab in new[] { "lists", "blog", "series" })
        {
            AnswerDesk.Move(cut, Profile(tab));
            await desk.SettleAsync();
            Controls(cut).Should().Equal("Following", "Disable alerts", AtTheLimit);
            cut.Find("h1").Closest("div.px-4")!.TextContent.Should().Contain("8 followers");
        }
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    [Fact]
    public async Task AVouchPressedAtTheLimit_OpensItsDialog_OnceAnotherTabHasRemovedOne()
    {
        await using AnswerDesk desk = new();
        desk.Answers[nameof(IFollowingReadService.GetRelationshipStateAsync)] = Followed with { OutgoingVouchCount = 5 };
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ProfilePage), Profile("lists"));
        await desk.SettleAsync();

        Press("Vouch")(cut);
        await desk.SettleAsync();
        cut.Find("[role=alert]").TextContent.Should().Contain(new VouchLimitException().Message);
        cut.FindAll("[role=dialog]").Should().BeEmpty();

        desk.Answers[nameof(IFollowingReadService.GetRelationshipStateAsync)] = Followed;
        Press("Vouch")(cut);
        await desk.SettleAsync();
        cut.Find("[role=dialog]").TextContent.Should().Contain("You have 1 vouch slot remaining");
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    // As the refusal asks, one was removed in another tab, where this member may have been given its place.
    [Theory]
    [InlineData(false, "Disable alerts")]
    [InlineData(true, "Disable alerts")]
    [InlineData(true, "Vouch")]
    public async Task TheLimitsRefusal_GoesOnceItIsReadThatItIsNoLongerSo(bool vouchedThere, string pressed)
    {
        await using AnswerDesk desk = new();
        desk.Answers[nameof(IFollowingReadService.GetRelationshipStateAsync)] = Followed with { OutgoingVouchCount = 5 };
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ProfilePage), Profile("lists"));
        await desk.SettleAsync();
        Press("Vouch")(cut);
        await desk.SettleAsync();
        cut.Find("[role=alert]").TextContent.Should().Contain(new VouchLimitException().Message);

        desk.Answers[nameof(IFollowingReadService.GetRelationshipStateAsync)] = vouchedThere ? Vouched : Followed;
        cut.FindAll("h1 ~ div button").First(b => (b.GetAttribute("aria-label") ?? b.TextContent.Trim()) == pressed).Click();
        await desk.SettleAsync();

        Controls(cut).Should().Equal("Following", "Disable alerts", vouchedThere ? "✓ Vouched" : "Vouch");
        cut.FindAll("[role=alert], [role=dialog]").Should().BeEmpty();
    }

    // A WASM tab whose session ended since it was opened: the relationship's read answers 401.
    [Fact]
    public async Task AVouchPressedAtTheLimit_OnceTheSessionHasEnded_KeepsTheControls_AndOffersSignIn()
    {
        await using AnswerDesk desk = new();
        desk.Answers[nameof(IFollowingReadService.GetRelationshipStateAsync)] = Followed with { OutgoingVouchCount = 5 };
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ProfilePage), Profile("lists"));
        await desk.SettleAsync();
        desk.RefuseNext(nameof(IFollowingReadService.GetRelationshipStateAsync), new SessionExpiredException());

        Press("Vouch")(cut);
        await desk.SettleAsync();

        Controls(cut).Should().Equal("Following", "Disable alerts", AtTheLimit);
        string.Join(' ', cut.FindAll("[role=alert]").Select(a => a.TextContent)).Should()
            .Contain("What is shown above the tabs is out of date.").And.Contain(new SessionExpiredException().Message);
        cut.SignInLinks().Should().Be(1);
    }

    [Fact]
    public async Task AProfileOpened_OnceTheSessionHasEnded_IsShown()
    {
        await using AnswerDesk desk = new();
        desk.RefuseNext(nameof(IFollowingReadService.GetRelationshipStateAsync), new SessionExpiredException());

        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ProfilePage), Profile("lists"));
        await desk.SettleAsync();

        Controls(cut).Should().Equal("Follow");
    }

    public static TheoryData<Change> LastWords()
    {
        Action<IRenderedComponent<DynamicComponent>> bell = cut => cut.Find("[aria-label='Disable alerts']").Click();
        const string wentThrough = "Your action went through";
        return
        [
            new("unfollow", Followed, "UnfollowAsync", null, [wentThrough], Press("Following")),
            new("alerts refused, the follow gone", Followed, "SetReceiveAlertsAsync", new FollowingValidationException(["Gone."]), ["Gone."], bell),
            new("vouch removed", Vouched, "RemoveVouchAsync", null, [wentThrough], Press("✓ Vouched")),
            new("vouch at the limit", Followed with { OutgoingVouchCount = 5 }, "GetProfileAccessStateAsync", null, ["No vouch was given."], Press("Vouch")),
            new("the owner's vouch removed", Followed, "RemoveVouchAsync", null, [wentThrough],
                cut => cut.FindComponent<ProfileBanner>().Instance.OnRemoveVouch.InvokeAsync(9)),
        ];
    }

    /// <summary>The profile went Private since it was opened, so the read after the press takes the banner away.</summary>
    [Theory]
    [MemberData(nameof(LastWords), DisableDiscoveryEnumeration = true)]
    public async Task WhatAPressCameTo_IsSaid_WhereTheProfileIsFoundGone(Change press)
    {
        int userId = press.Name.StartsWith("the owner's") ? AnswerDesk.Viewer : 7;
        await using AnswerDesk desk = new();
        desk.Answers[nameof(IFollowingReadService.GetRelationshipStateAsync)] = press.Opened;
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ProfilePage), Profile("lists", userId));
        await desk.SettleAsync();
        desk.Answers[nameof(IUserProfileReadService.GetProfileHeaderAsync)] = null;
        desk.Answers[nameof(IUserProfileReadService.GetProfileAccessStateAsync)] = ProfileAccessState.Private;
        desk.HoldNext(press.Write, press.Refusal);

        await cut.InvokeAsync(() => press.Act[0](cut));
        await desk.SettleAsync();
        await desk.ReleaseAsync();

        cut.FindAll("[role=alert]").Should().ContainSingle().Which.TextContent.Should().Contain(press.Shown[0]);
        cut.Markup.Should().Contain("This profile is private.");
        desk.NotFounds.Should().Be(0);

        desk.Answers.Clear();
        AnswerDesk.Move(cut, Profile("lists", 8));
        await desk.SettleAsync();
        cut.Find("h1").Should().NotBeNull();
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    [Fact]
    public async Task TheOwnersVouchWithANote_AsksWhoseItIs_BeforeItGoes()
    {
        const string remove = nameof(IFollowingWriteService.RemoveVouchAsync);
        await using AnswerDesk desk = new();
        desk.Answers[remove] = false;
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ProfilePage), Profile("lists", AnswerDesk.Viewer));
        await desk.SettleAsync();
        UserCardDto vouched = cut.FindComponent<ProfileBanner>().Instance.Header.OutgoingVouches[1].User;
        AngleSharp.Dom.IElement removeButton() => cut.Find($"[aria-label='Remove vouch for {vouched.Username}']");
        IEnumerable<string> removals() => desk.Calls.Where(c => c.StartsWith(remove));

        removeButton().Click();
        await desk.SettleAsync();
        cut.Find("[role=dialog]").TextContent.Should().Contain(vouched.Username).And.Contain("deletes the note for good");
        Press("Cancel")(cut);
        cut.FindAll("[role=dialog]").Should().BeEmpty();
        removals().Should().Equal($"{remove}({vouched.UserId}, False)");

        removeButton().Click();
        await desk.SettleAsync();
        AnswerDesk.Move(cut, Profile("lists", 8));
        await desk.SettleAsync();
        cut.FindAll("[role=dialog]").Should().BeEmpty("it asked about a vouch of the profile that was left");
        AnswerDesk.Move(cut, Profile("lists", AnswerDesk.Viewer));
        await desk.SettleAsync();

        removeButton().Click();
        await desk.SettleAsync();
        desk.Answers[remove] = true;
        Press("Remove vouch")(cut);
        await desk.SettleAsync();
        cut.FindAll("[role=dialog], [role=alert]").Should().BeEmpty();
        removals().Last().Should().Be($"{remove}({vouched.UserId}, True)");
    }

    [Theory]
    [InlineData(7, new[] { "Following", "Disable alerts", "Vouch" })]
    [InlineData(8, new[] { "Follow" })]
    public async Task AFollow_AnsweredOnAnotherTabOrProfile_ChangesItsOwnProfilesControlsAlone(int movedTo, string[] shown)
    {
        await using AnswerDesk desk = new();
        desk.Answers[nameof(IFollowingReadService.GetRelationshipStateAsync)] = new UserRelationshipStateDto(false, false, false, 4);
        desk.Answers[nameof(IFollowingWriteService.FollowAsync)] = true;
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ProfilePage), Profile("lists"));
        await desk.SettleAsync();
        desk.HoldNext(nameof(IFollowingWriteService.FollowAsync));
        Press("Follow")(cut);
        AnswerDesk.Move(cut, Profile("blog", movedTo));
        await desk.SettleAsync();
        Controls(cut).Should().Equal("Follow");

        if (movedTo == 7) desk.Answers[nameof(IFollowingReadService.GetRelationshipStateAsync)] = Followed;
        await desk.ReleaseAsync();

        Controls(cut).Should().Equal(shown);
    }

    // ── Story-tab page size ──────────────────────────────────────────────────────────────────

    [Fact]
    public void SignedInViewer_StoryTabs_AreSizedByTheViewersDefaultPaginationSize()
    {
        _auth.SignInAs(99); // a visitor, not the profile's owner: the size is the VIEWER's preference
        _settingsService.DefaultPaginationSize = 50;

        Render<ProfilePage>(p => p
            .Add(c => c.UserId, TestUserId)
            .Add(c => c.Tab, ProfileTabSlug.For(ProfileTab.Favorites)));

        _storyReadService.LastListingsFilter!.PageSize.Should().Be(50);
    }

    [Fact]
    public void SignedInViewer_WhoseSettingsReadFails_StillGetsTheProfile_AtTwenty()
    {
        // A WASM tab whose cookie expired after prerender: the auth state still says signed in, the
        // settings read answers 401. Every other read on this public page degrades, so this one must
        // too (WU-TrackerFixes review fixes) — before, the exception reached the page's error boundary.
        _auth.SignInAs(99);
        _settingsService.GetMySettingsException = new SessionExpiredException();

        IRenderedComponent<ProfilePage> cut = Render<ProfilePage>(p => p
            .Add(c => c.UserId, TestUserId)
            .Add(c => c.Tab, ProfileTabSlug.For(ProfileTab.Favorites)));

        cut.Markup.Should().Contain("TestUser", "the profile renders");
        _storyReadService.LastListingsFilter!.PageSize.Should().Be(20, "a failed preference read keeps the default");
    }

    [Fact]
    public void AnonymousViewer_StoryTabs_KeepTwenty_WithoutReadingSettings()
    {
        _settingsService.DefaultPaginationSize = 50;

        Render<ProfilePage>(p => p
            .Add(c => c.UserId, TestUserId)
            .Add(c => c.Tab, ProfileTabSlug.For(ProfileTab.Favorites)));

        _storyReadService.LastListingsFilter!.PageSize.Should().Be(20);
        _settingsService.GetMySettingsCalls.Should().Be(0,
            "an anonymous viewer has no settings, and the WASM settings read requires auth");
    }

    // ── Story-tab plane ──────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(TestUserId, ProfileTab.Authored, true)]
    [InlineData(99, ProfileTab.Authored, false)]
    [InlineData(TestUserId, ProfileTab.Recommendations, false)]
    public void StoryTabs_HydratePersonalPlane_ForTheOwnersOwnStories(int viewerId, ProfileTab tab, bool personalScope)
    {
        _auth.SignInAs(viewerId);

        Render<ProfilePage>(p => p
            .Add(c => c.UserId, TestUserId)
            .Add(c => c.Tab, ProfileTabSlug.For(tab)));

        _storyReadService.LastListingsPersonalScope.Should().Be(personalScope);
    }

    // ── Blog-tab Report ──────────────────────────────────────────────────────────────────────

    private IRenderedComponent<ProfilePage> RenderBlogTab() =>
        Render<ProfilePage>(p => p
            .Add(c => c.UserId, TestUserId)
            .Add(c => c.Tab, ProfileTabSlug.For(ProfileTab.Blog)));

    private static bool IsReportButton(AngleSharp.Dom.IElement b) => b.TextContent.Trim() == "Report";

    [Fact]
    public async Task BlogTab_SignedInVisitor_CanReportAPost_ThroughThePagesDialog()
    {
        _auth.SignInAs(99);

        IRenderedComponent<ProfilePage> cut = RenderBlogTab();
        cut.FindAll("button").Where(IsReportButton).Should().ContainSingle(
            "a signed-in visitor sees Report on each post card");

        cut.FindAll("button").First(IsReportButton).Click();

        cut.Find("[role='dialog']").GetAttribute("aria-label").Should().Be("Report Content",
            "the card's Report opens the page's single ReportDialog");

        // The page's dialog also serves the banner's "Report user": the card must file a BlogPost report.
        await ReportDialogDriver.SubmitAsync(cut);
        _reports.Submitted.Should().ContainSingle().Which
            .Should().Match<SubmitReportRequest>(r => r.EntityType == ReportedEntityType.BlogPost && r.EntityId == 1);
    }

    [Theory]
    [InlineData(false)] // anonymous: the report endpoint requires auth
    [InlineData(true)]  // the owner: never offered on their own posts
    public void BlogTab_NoReport_ForAnonymousViewers_OrTheOwner(bool signedInAsOwner)
    {
        if (signedInAsOwner) _auth.SignInAs(TestUserId);

        IRenderedComponent<ProfilePage> cut = RenderBlogTab();

        cut.Markup.Should().Contain(BlogPostTitle, "the post card itself still renders");
        cut.FindAll("button").Where(IsReportButton).Should().BeEmpty();
    }

    // ── The comment wall and its owner's setting ────────────────────────────────────────────────

    [Theory]
    [InlineData(true, SocialInteractionPermission.Nobody, true, true)]
    [InlineData(true, SocialInteractionPermission.Public, true, false)]
    [InlineData(false, SocialInteractionPermission.Nobody, false, false)]
    [InlineData(false, SocialInteractionPermission.Public, true, false)]
    public void CommentWall_ThatIsOff_ShowsToItsOwnerAlone_WhoIsToldSo(
        bool owner, SocialInteractionPermission setting, bool showsWall, bool saysOff)
    {
        Services.AddScoped<ICommentWriteService>(_ => new FakeCommentWriteService());
        _profileService.Header = _profileService.Header! with { AllowProfileComments = setting };
        _auth.SignInAs(owner ? TestUserId : 99);

        IRenderedComponent<ProfilePage> cut = Render<ProfilePage>(p => p.Add(c => c.UserId, TestUserId));

        cut.HasComponent<CommentSection>().Should().Be(showsWall);
        cut.Markup.Contains("Your comment wall is off: nobody else sees it").Should().Be(saysOff);
    }

    // ── Story tabs: Report and the interaction marks (WU-TrackerFixes browser pass, 2026-10-13) ────

    private IRenderedComponent<ProfilePage> RenderAuthoredTabWithOneStory()
    {
        _storyReadService.ListingsResult = ([new StoryListingDto(
            42, "Listed Story", "A description.", null, AuthorId: TestUserId, AuthorName: "TestUser",
            WordCount: 1000, StoryStatusId: StoryStatusEnum.InProgress, Rating: Rating.T,
            LastUpdatedDate: DateTime.UtcNow, Tags: [])], 1);
        return Render<ProfilePage>(p => p
            .Add(c => c.UserId, TestUserId)
            .Add(c => c.Tab, ProfileTabSlug.For(ProfileTab.Authored)));
    }

    [Theory]
    [InlineData(false, 0)] // anonymous: the report endpoint requires auth (layer2-services.md "Report entry points")
    [InlineData(true, 1)]  // a signed-in visitor
    public void StoryTab_CardReport_IsOfferedToSignedInViewersOnly(bool signedIn, int expected)
    {
        // Wired for everyone, an anonymous Report crashed the page on WASM (the reasons read 401'd) and
        // filed an anonymous report on the circuit.
        if (signedIn) _auth.SignInAs(99);

        IRenderedComponent<ProfilePage> cut = RenderAuthoredTabWithOneStory();
        cut.Find("button[aria-label='Story options']").Click();

        cut.FindAll("button").Count(IsReportButton).Should().Be(expected);
    }

    [Fact]
    public void StoryTab_InteractionMarksReadFails_TheStoriesStillRender()
    {
        // A WASM tab whose cookie expired after prerender: the marks read answers 401. It took the story
        // tab down through the page's error boundary; the cards now render unmarked.
        _auth.SignInAs(99);
        _interactionReadService.StatesException = new SessionExpiredException();

        IRenderedComponent<ProfilePage> cut = RenderAuthoredTabWithOneStory();

        cut.Markup.Should().Contain("Listed Story");
    }
}
