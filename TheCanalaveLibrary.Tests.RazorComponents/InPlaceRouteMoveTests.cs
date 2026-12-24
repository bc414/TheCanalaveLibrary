using System.Security.Claims;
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
/// A page one component serves at several routes, moved by the router from one of them to another: the
/// router reuses the instance without re-running <c>OnInitializedAsync</c>, so each page shows the new
/// route with nothing carried over from the one before. The Quill-hosting editors reload the document,
/// which starts every field of theirs fresh, and show Loading… until it unloads (<see cref="StoryEditorPage"/>'s
/// own test is in <see cref="StoryEditorPageTests"/>); the others reload in place. Tier: RazorComponents (bUnit).
/// </summary>
public class InPlaceRouteMoveTests : BunitContext
{
    private const int UserId = 3;

    private readonly Dictionary<int, GroupDetailDto> _groups = new()
    {
        [5] = Group(5, "Alpha group", GroupAudienceType.Mature),
        [6] = Group(6, "Beta group", GroupAudienceType.SfwOnly),
    };

    private readonly Dictionary<int, TagAdoptionPageDto> _offers = new()
    {
        [47] = Offer(47, "Tag Forty-Seven", storyId: 31, "Story Thirty-One"),
        [48] = Offer(48, "Tag Forty-Eight", storyId: 32, "Story Thirty-Two"),
    };

    private readonly List<string> _writes = [];

    // A load held here answers only when the test completes it, so a later move's load can overtake it.
    private readonly Dictionary<int, TaskCompletionSource<GroupDetailDto?>> _heldGroupLoads = [];
    private readonly Dictionary<int, TaskCompletionSource<TagAdoptionPageDto?>> _heldOfferLoads = [];
    private readonly Dictionary<TagTypeEnum, TaskCompletionSource<IReadOnlyList<FanonGroupDto>>> _heldAxisLoads = []; // the axis' next load only
    private readonly TaskCompletionSource<FanonGroupStoriesDto> _heldStories = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public InPlaceRouteMoveTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddScoped<DeviceStore>();
        Services.AddSingleton<IToastService>(new ToastService());
        Services.AddSingleton<IStoryReadService>(new FakeStoryReadService());
        Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService("/sprites/themes"));

        IBlogPostWriteService posts = ScriptedProxy.Create<IBlogPostWriteService>(out ScriptedProxy postScript);
        postScript
            .On(nameof(IBlogPostWriteService.GetForEditAsync), _ => Task.FromResult<BlogPostEditDto?>(
                new BlogPostEditDto(9, UserId, "A post", "<p>Body.</p>", Rating.E, HasSpoilers: false,
                    StoryId: null, IsPublished: true)))
            .On(nameof(IBlogPostWriteService.CreateProfileBlogPostAsync), _ =>
                Task.FromException<int>(new UnauthorizedAccessException("You can only link your own stories.")))
            .On(nameof(IBlogPostWriteService.GetSiteAnnouncementForEditAsync), _ => Task.FromResult<SiteAnnouncementEditDto?>(
                new SiteAnnouncementEditDto(9, UserId, "An announcement", "<p>Body.</p>", IsPublished: true, NotifyAllUsers: false)));
        Services.AddSingleton(posts);

        IPollWriteService polls = ScriptedProxy.Create<IPollWriteService>(out ScriptedProxy pollScript);
        pollScript.On(nameof(IPollWriteService.GetPollsForBlogPostAsync), _ => Task.FromResult(Array.Empty<PollDto>()));
        Services.AddSingleton(polls);

        IGroupWriteService groups = ScriptedProxy.Create<IGroupWriteService>(out ScriptedProxy groupScript);
        groupScript
            .On(nameof(IGroupWriteService.GetByIdAsync), a => _heldGroupLoads.TryGetValue((int)a[0]!, out var held)
                ? held.Task
                : Task.FromResult<GroupDetailDto?>(_groups.GetValueOrDefault((int)a[0]!)))
            .On(nameof(IGroupWriteService.GetCurrentUserRoleAsync), _ => Task.FromResult<GroupRole?>(GroupRole.Admin))
            .On(nameof(IGroupWriteService.UpdateGroupAsync), _ =>
                Task.FromException(new GroupValidationException(["That group name is taken."])));
        Services.AddSingleton(groups);

        IFanonReadService fanonReads = ScriptedProxy.Create<IFanonReadService>(out ScriptedProxy fanonReadScript);
        fanonReadScript
            .On(nameof(IFanonReadService.GetMyAdoptionPageAsync), a => _heldOfferLoads.TryGetValue((int)a[0]!, out var held)
                ? held.Task
                : Task.FromResult<TagAdoptionPageDto?>(_offers.GetValueOrDefault((int)a[0]!)))
            .On(nameof(IFanonReadService.GetGroupsAsync), a => _heldAxisLoads.Remove((TagTypeEnum)a[0]!, out var held)
                ? held.Task
                : Task.FromResult<IReadOnlyList<FanonGroupDto>>([FanonGroup((TagTypeEnum)a[0]!, (string?)a[1])]))
            .On(nameof(IFanonReadService.GetGroupCountAsync), _ => Task.FromResult(1))
            .On(nameof(IFanonReadService.GetGroupStoriesAsync), _ => _heldStories.Task);
        Services.AddSingleton(fanonReads);
        Services.AddSingleton<ITagReadService>(new FakeTagReadService());

        IFanonWriteService fanonWrites = ScriptedProxy.Create<IFanonWriteService>(out ScriptedProxy fanonWriteScript);
        fanonWriteScript
            .On(nameof(IFanonWriteService.AdoptAsync), a =>
            {
                _writes.Add($"Adopt:{a[0]}:{a[1]}");
                return Task.FromResult(new AdoptResultDto(Adopted: 1, SkippedCollisions: 0));
            })
            .On(nameof(IFanonWriteService.SetDismissedAsync), _ =>
                Task.FromException(new TagValidationException("This offer just changed.")));
        Services.AddSingleton(fanonWrites);

        this.AddAuthorization().SetAuthorized("member").SetRoles("Moderator")
            .SetClaims(new Claim(ClaimTypes.NameIdentifier, UserId.ToString()));
    }

    private BunitNavigationManager Nav => Services.GetRequiredService<BunitNavigationManager>();

    // ── The Quill-hosting editors reload the document ───────────────────────────────

    [Theory]
    [InlineData(null, "/blog/new")]
    [InlineData(10, "/blog/10/edit")]
    public void BlogPostEditor_AMoveToAnotherOfItsRoutes_ReloadsTheDocument_AndLeavesNoFormToSave(int? newId, string newRoute)
    {
        IRenderedComponent<BlogPostEditorPage> cut = Render<BlogPostEditorPage>(p => p.Add(c => c.BlogPostId, 9));
        cut.Render(p => p.Add(c => c.BlogPostId, 9));
        Nav.History.Should().BeEmpty("neither the first load nor a parameter set for the same route reloads");
        cut.FindAll("form").Should().NotBeEmpty();

        Nav.NavigateTo(newRoute);
        cut.Render(p => p.Add(c => c.BlogPostId, newId));

        Nav.History.First().Options.ForceLoad.Should().BeTrue("the move reloads the document");
        Nav.Uri.Should().EndWith(newRoute);
        cut.Markup.Should().Contain("Loading…");
        cut.FindAll("form").Should().BeEmpty();
    }

    // No move: the address of "New Blog Post" is the page's own, so a message in place of the form stayed when it was followed.
    [Fact]
    public async Task BlogPostEditor_ANewPostWhoseLinkedStoryIsRefused_IsToldInItsForm_WithWhatIsTyped()
    {
        IRenderedComponent<BlogPostEditorPage> cut = Render<BlogPostEditorPage>();
        await cut.Find("#blogpost-title").ChangeAsync(new() { Value = "A new post" });

        await cut.Find("form").SubmitAsync();

        cut.Find("form [role='alert']").TextContent.Should().Contain(ExceptionPresenter.PermissionMessage);
        cut.Find("#blogpost-title").GetAttribute("value").Should().Be("A new post");
        cut.Find("form button[type='submit']").HasAttribute("disabled").Should().BeFalse("it can be sent again without the story");
    }

    [Theory]
    [InlineData(null, "/news/new")]
    [InlineData(10, "/news/10/edit")]
    public void SiteAnnouncementEditor_AMoveToAnotherOfItsRoutes_ReloadsTheDocument_AndLeavesNoFormToSave(int? newId, string newRoute)
    {
        IRenderedComponent<SiteAnnouncementEditorPage> cut = Render<SiteAnnouncementEditorPage>(p => p.Add(c => c.BlogPostId, 9));
        cut.Render(p => p.Add(c => c.BlogPostId, 9));
        Nav.History.Should().BeEmpty("neither the first load nor a parameter set for the same route reloads");
        cut.FindAll("form").Should().NotBeEmpty();

        Nav.NavigateTo(newRoute);
        cut.Render(p => p.Add(c => c.BlogPostId, newId));

        Nav.History.First().Options.ForceLoad.Should().BeTrue("the move reloads the document");
        Nav.Uri.Should().EndWith(newRoute);
        cut.Markup.Should().Contain("Loading…");
        cut.FindAll("form").Should().BeEmpty();
    }

    [Fact]
    public void GroupBlogPostEditor_AMoveToAnotherGroupsRoute_ReloadsTheDocument_AndLeavesNoFormToSave()
    {
        IRenderedComponent<GroupBlogPostEditorPage> cut = Render<GroupBlogPostEditorPage>(p => p.Add(c => c.GroupId, 5));
        cut.Render(p => p.Add(c => c.GroupId, 5));
        Nav.History.Should().BeEmpty("neither the first load nor a parameter set for the same route reloads");
        cut.Markup.Should().Contain("Alpha group");
        cut.FindAll("form").Should().NotBeEmpty();

        Nav.NavigateTo("/group/6/blog/new");
        cut.Render(p => p.Add(c => c.GroupId, 6));

        Nav.History.First().Options.ForceLoad.Should().BeTrue("the move reloads the document");
        Nav.Uri.Should().EndWith("/group/6/blog/new");
        cut.Markup.Should().Contain("Loading…").And.NotContain("Alpha group");
        cut.FindAll("form").Should().BeEmpty();
    }

    // ── The group editor, the tag adoption page and the fanon axis page reload in place ─────

    [Fact]
    public async Task FanonAxis_AMoveToTheOtherAxis_ShowsThatAxisFromAClearSearch()
    {
        IRenderedComponent<FanonAxisPage> cut = Render<FanonAxisPage>(p => p.Add(c => c.AxisSlug, "characters"));
        await cut.Find("input[type=search]").ChangeAsync(new() { Value = "zap" });
        cut.Markup.Should().Contain("Character name zap");

        cut.Render(p => p.Add(c => c.AxisSlug, "settings"));

        cut.Find("h1").TextContent.Should().Contain("Original settings");
        cut.Markup.Should().Contain("Setting name").And.NotContain("Character name");
        cut.Find("input[type=search]").GetAttribute("value").Should().BeEmpty("the last axis' search goes with it");
        Nav.History.Should().BeEmpty("no document reload: this page hosts no Quill");
    }

    [Fact]
    public void FanonAxis_AnAxisLoadAMoveOvertook_NeverShowsUnderTheOtherAxis()
    {
        IRenderedComponent<FanonAxisPage> cut = Render<FanonAxisPage>(p => p.Add(c => c.AxisSlug, "settings"));
        TaskCompletionSource<IReadOnlyList<FanonGroupDto>> held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _heldAxisLoads[TagTypeEnum.Character] = held;
        cut.Render(p => p.Add(c => c.AxisSlug, "characters"));
        cut.Render(p => p.Add(c => c.AxisSlug, "settings"));
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Setting name"));

        held.SetResult([FanonGroup(TagTypeEnum.Character, null)]);
        cut.Render(p => p.Add(c => c.AxisSlug, "settings")); // runs after the stale load's continuation

        cut.Markup.Should().Contain("Setting name").And.NotContain("Character name");
    }

    [Fact]
    public void FanonAxis_AnExpandAndASearchFromBeforeAMoveAwayAndBack_NeverShowOnTheReturn()
    {
        IRenderedComponent<FanonAxisPage> cut = Render<FanonAxisPage>(p => p.Add(c => c.AxisSlug, "characters"));
        cut.FindButton("Character name").Click(); // its stories answer only when _heldStories does
        TaskCompletionSource<IReadOnlyList<FanonGroupDto>> heldSearch = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _heldAxisLoads[TagTypeEnum.Character] = heldSearch;
        cut.Find("input[type=search]").Change(new ChangeEventArgs { Value = "zap" });
        cut.Render(p => p.Add(c => c.AxisSlug, "settings"));
        cut.Render(p => p.Add(c => c.AxisSlug, "characters"));
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Character name"));

        heldSearch.SetResult([FanonGroup(TagTypeEnum.Character, "zap")]);
        cut.Render(p => p.Add(c => c.AxisSlug, "characters")); // runs after the stale search's continuation
        _heldStories.SetResult(new([new FanonGroupStoryDto(31, "A stale story", AuthorId: 1, "author", Rating.E)], TotalCount: 1));
        cut.Render(p => p.Add(c => c.AxisSlug, "characters")); // runs after the stale expand's continuation

        cut.Markup.Should().Contain("Character name").And.NotContain("Character name zap").And.NotContain("A stale story");
        cut.Find("input[type=search]").GetAttribute("value").Should().BeEmpty();
    }

    [Fact]
    public async Task GroupEditor_EachMoveShowsTheNewRoutesForm_WithNothingCarriedOver()
    {
        IRenderedComponent<GroupCreateEditPage> cut = Render<GroupCreateEditPage>(p => p.Add(c => c.GroupId, 5));
        await cut.Find("#group-name").ChangeAsync(new() { Value = "An unsaved name" });
        await cut.FindButton("Save Changes").ClickAsync(new MouseEventArgs());
        cut.Markup.Should().Contain("That group name is taken.");

        cut.Render(p => p.Add(c => c.GroupId, (int?)null));
        ShownGroupForm(cut).Should().Be(("Create a New Group", "", GroupAudienceType.Standard, "Create Group"));
        cut.Markup.Should().NotContain("That group name is taken.", "the last route's error goes with it");

        cut.Render(p => p.Add(c => c.GroupId, 6));
        ShownGroupForm(cut).Should().Be(("Edit Group", "Beta group", GroupAudienceType.SfwOnly, "Save Changes"));

        cut.Render(p => p.Add(c => c.GroupId, 5));
        ShownGroupForm(cut).Should().Be(("Edit Group", "Alpha group", GroupAudienceType.Mature, "Save Changes"),
            "a return to a route already visited reloads it too");
        Nav.History.Should().BeEmpty("no document reload: this page hosts no Quill");
    }

    [Fact]
    public async Task TagAdoption_AMoveToAnotherTag_ShowsThatTagsOffer_ClearsTheLastResultAndError_AndActsOnTheNewTag()
    {
        IRenderedComponent<TagAdoptionDetailPage> cut = Render<TagAdoptionDetailPage>(p => p.Add(c => c.TagId, 47));
        await cut.FindButton("Adopt").ClickAsync(new MouseEventArgs());
        await cut.FindButton("Not my character/setting — dismiss (reversible)").ClickAsync(new MouseEventArgs());
        cut.Markup.Should().Contain("Adopted on 1 row").And.Contain("This offer just changed.");

        cut.Render(p => p.Add(c => c.TagId, 48));

        cut.Find("h1").TextContent.Should().Contain("Tag Forty-Eight");
        cut.Markup.Should().Contain("Story Thirty-Two").And.NotContain("Story Thirty-One");
        cut.Markup.Should().NotContain("Adopted on").And.NotContain("This offer just changed.");
        await cut.FindButton("Adopt").ClickAsync(new MouseEventArgs());
        _writes.Should().Equal(["Adopt:47:31", "Adopt:48:32"]);

        cut.Render(p => p.Add(c => c.TagId, 99));

        cut.Markup.Should().Contain("This tag has no adoption offer for you.");
        cut.FindAll("button").Should().BeEmpty();
    }

    [Fact]
    public void GroupEditor_AnEditLoadAMoveOvertook_LeavesTheNewRoutesFormAlone()
    {
        _heldGroupLoads[6] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IRenderedComponent<GroupCreateEditPage> cut = Render<GroupCreateEditPage>(p => p.Add(c => c.GroupId, 5));
        cut.Render(p => p.Add(c => c.GroupId, 6));
        cut.Render(p => p.Add(c => c.GroupId, (int?)null));

        _heldGroupLoads[6].SetResult(_groups[6]);
        cut.Render(p => p.Add(c => c.GroupId, (int?)null)); // runs after the stale load's continuation

        Renderer.UnhandledException.IsCompleted.Should().BeFalse("the stale load read the new route's null id and threw");
        ShownGroupForm(cut).Should().Be(("Create a New Group", "", GroupAudienceType.Standard, "Create Group"));
    }

    [Fact]
    public void TagAdoption_AnEarlierTagsLoadAnsweringLast_NeverShowsUnderTheLaterTag()
    {
        _heldOfferLoads[48] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IRenderedComponent<TagAdoptionDetailPage> cut = Render<TagAdoptionDetailPage>(p => p.Add(c => c.TagId, 47));
        cut.Render(p => p.Add(c => c.TagId, 48));
        cut.Render(p => p.Add(c => c.TagId, 99));
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("This tag has no adoption offer for you."));

        _heldOfferLoads[48].SetResult(_offers[48]);
        cut.Render(p => p.Add(c => c.TagId, 99)); // runs after the stale load's continuation

        cut.Markup.Should().Contain("This tag has no adoption offer for you.").And.NotContain("Tag Forty-Eight");
    }

    private static (string Heading, string Name, GroupAudienceType Audience, string Submit) ShownGroupForm(
        IRenderedComponent<GroupCreateEditPage> cut) =>
        (cut.Find("h1").TextContent.Trim(),
         cut.Find("#group-name").GetAttribute("value") ?? "",
         Enum.GetValues<GroupAudienceType>().Single(t => cut.Find($"#audience-{t}").HasAttribute("checked")),
         cut.Find("button[type=button]").TextContent.Trim());

    private static GroupDetailDto Group(int id, string name, GroupAudienceType audience) =>
        new(id, name, Description: null, audience, Rating.M, CreatorId: UserId, CreatorDisplayName: "member",
            MemberCount: 1, DateCreated: DateTime.UtcNow, FolderTree: [], Stories: [], AdminCount: 1);

    private static FanonGroupDto FanonGroup(TagTypeEnum axis, string? search) =>
        new($"{axis} name {search}".Trim(), new TagChipDto { TagId = 1, TagName = "Base", TagTypeId = axis },
            StoryCount: 3, AuthorCount: 3, LinkedTargetTag: null, NotifiedAuthorCount: 0, UnnotifiedAuthorCount: 0);

    private static TagAdoptionPageDto Offer(int tagId, string tagName, int storyId, string storyTitle) =>
        new(new TagChipDto { TagId = tagId, TagName = tagName, TagTypeId = TagTypeEnum.Character },
            IsDismissed: false,
            [new TagAdoptionRowDto(storyId, storyTitle, "Pikachu", tagName, Nuance: null, Collides: false)]);
}
