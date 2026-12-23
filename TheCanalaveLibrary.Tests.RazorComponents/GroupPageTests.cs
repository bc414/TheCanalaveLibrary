using System.Security.Claims;
using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for the story↔folder membership behavior added to <see cref="GroupPage"/>
/// (WU-GroupsL5b, 2026-07-24). Scoped to this new behavior, not a
/// full GroupPage regression suite: folder contents are visible to every viewer (never gated —
/// only the admin write actions are, per the settled WU32 <c>RequireAdminAsync</c> decision); the
/// per-story assign/remove overlay and the per-folder unassign control render admin-only and
/// dispatch the correct <c>GroupStoryId</c>/<c>GroupFolderId</c> pairs; removing a story from the
/// group is two-step-confirmed. Tier: RazorComponents (bUnit, no host or DB).
/// </summary>
public class GroupPageTests : BunitContext
{
    private const int TestGroupId = 10;
    private const int UnfiledGroupStoryId = 51;
    private const int UnfiledStoryId = 1;
    private const int FiledGroupStoryId = 50;
    private const int FiledStoryId = 2;
    private const int FolderXId = 100;
    private const int FolderYId = 101;

    private readonly FakeGroupWriteService _groupService = new();
    private readonly FakeRelatedStoriesStoryReadService _storyService = new();
    private readonly FakeModerationWriteService _moderationService = new();
    private readonly FakeBlogPostReadService _blogService = new();
    private readonly FakeReportSubmissionService _reports = new() { Reasons = [new ReportReasonDto(1, "Spam", null)] };

    public GroupPageTests()
    {
        _storyService.StoriesById = new Dictionary<int, StoryListingDto>
        {
            [UnfiledStoryId] = NewStory(UnfiledStoryId, "Story A"),
            [FiledStoryId]   = NewStory(FiledStoryId, "Story B")
        };

        Services.AddScoped<IGroupWriteService>(_ => _groupService);
        // The admin-less rescue panel (owner ruling) reads members and writes through the moderation service.
        Services.AddScoped<IGroupReadService>(_ => _groupService);
        Services.AddScoped<IModerationWriteService>(_ => _moderationService);
        Services.AddScoped<IStoryReadService>(_ => _storyService);
        Services.AddScoped<IUserStoryInteractionReadService>(_ => new FakeInteractionReadService());
        Services.AddScoped<IBlogPostReadService>(_ => _blogService);
        Services.AddScoped<ICommentWriteService>(_ => new FakeCommentWriteService());
        Services.AddScoped<IReportSubmissionService>(_ => _reports);
        Services.AddScoped<IToastService>(_ => new FakeToastService());
        // SocialMetaTags (inside the page) injects IPublicUrlProvider — pure Core class, no host dependency.
        Services.AddScoped<IPublicUrlProvider>(_ => new PublicUrlProvider("https://test.local"));
        // StoryDeck nests StoryCard, which nests UserStoryInteractionPanel (write service),
        // TagChip (sprite lookup), and AddToCustomListMenu (write service + its own AuthorizeView) —
        // same registration set StoryCardTests uses.
        Services.AddScoped<IUserStoryInteractionWriteService>(_ => new FakeUserStoryInteractionWriteService());
        Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService("/sprites/themes"));
        Services.AddScoped<ICustomListWriteService>(_ => new FakeCustomListWriteService());

        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    // Another member's story: the signed-in viewer is user 1, and a card offers no Report on the viewer's own.
    private static StoryListingDto NewStory(int id, string title) => new(
        id, title, "A description.", null, AuthorId: 2, AuthorName: "Author",
        WordCount: 1000, StoryStatusId: StoryStatusEnum.InProgress, Rating: Rating.T,
        LastUpdatedDate: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), Tags: []);

    /// <summary>Root folder X containing the filed story; the unfiled story sits in neither folder.</summary>
    private static GroupFolderDto NewFolderX() => new(
        FolderXId, TestGroupId, ParentFolderId: null, "Folder X", Rating.M, SortOrder: 0,
        Stories: [new GroupStoryDto(FiledGroupStoryId, FiledStoryId)], Children: []);

    private static GroupFolderDto NewFolderY() => new(
        FolderYId, TestGroupId, ParentFolderId: null, "Folder Y", Rating.M, SortOrder: 1,
        Stories: [], Children: []);

    private GroupDetailDto NewGroupDetail(IReadOnlyList<GroupFolderDto> folderTree, int adminCount = 1) => new(
        TestGroupId, "Test Group", "A description.", GroupAudienceType.Standard, Rating.M,
        CreatorId: 1, CreatorDisplayName: "Creator", MemberCount: 3,
        DateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        FolderTree: folderTree,
        Stories: [new GroupStoryDto(UnfiledGroupStoryId, UnfiledStoryId), new GroupStoryDto(FiledGroupStoryId, FiledStoryId)],
        AdminCount: adminCount);

    private IRenderedComponent<GroupPage> RenderGroup(GroupRole? role, int adminCount = 1, bool asModerator = false,
        bool signedInNonMember = false)
    {
        _groupService.Role = role;
        _groupService.GroupDetail = NewGroupDetail([NewFolderX(), NewFolderY()], adminCount);

        // GroupPage resolves _currentUserId from a plain [CascadingParameter] Task<AuthenticationState>
        // (not <AuthorizeView>), but StoryCard's nested AddToCustomListMenu DOES use AuthorizeView —
        // bUnit's authorization double satisfies both simultaneously (same pattern as StoryCardTests).
        var auth = this.AddAuthorization();
        if (role is not null || asModerator || signedInNonMember)
            auth.SetAuthorized("test-user").SetClaims(new Claim(ClaimTypes.NameIdentifier, "1"));
        if (asModerator)
            auth.SetRoles("Moderator");

        IRenderedComponent<GroupPage> cut = Render<GroupPage>(p => p.Add(c => c.GroupId, TestGroupId));
        cut.WaitForState(() => cut.Markup.Contains("Test Group"), TimeSpan.FromSeconds(2));
        return cut;
    }

    // ── Folder contents — visible to every viewer, never gated ─────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData(GroupRole.Member)]
    [InlineData(GroupRole.Admin)]
    public void FolderTree_ShowsStoryTitlesAsLinks_ForEveryViewer(GroupRole? role)
    {
        IRenderedComponent<GroupPage> cut = RenderGroup(role);

        cut.Markup.Should().Contain("Folder X");
        IElement link = cut.Find("a[href='/story/2']");
        link.TextContent.Trim().Should().Be("Story B", "the folder's Stories collection resolves to the loaded story's title");
    }

    [Fact]
    public void CreatorName_LinksToTheCreatorsProfileRoute()
    {
        // The creator link pointed at /profile/{id}, a route that does not exist (404) — found in the
        // WU-AccessGateSweep2 browser pass. Profiles live at /user/{id}.
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Member);

        cut.FindAll("a").Single(a => a.TextContent.Trim() == "Creator")
            .GetAttribute("href").Should().Be("/user/1");
    }

    // ── Admin-only overlay gating ────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData(GroupRole.Member)]
    public void NonAdmin_SeesNoAssignOverlayOrUnassignControls(GroupRole? role)
    {
        IRenderedComponent<GroupPage> cut = RenderGroup(role);

        // Markup-text checks (not compound CSS selectors — testing.md "AngleSharp compound-selector
        // fragility") for both admin-only surfaces, gated by the same _currentUserRole == Admin check.
        cut.Markup.Should().NotContain("Move Story A to folder", "the assign overlay is admin-only");
        cut.Markup.Should().NotContain("Remove Story B from Folder X", "the per-folder unassign control is admin-only");
        cut.Markup.Should().NotContain("Remove from group");
    }

    [Fact]
    public void Admin_SeesAssignOverlayAndPerFolderUnassign()
    {
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Admin);

        cut.Find("select[aria-label='Move Story A to folder']").Should().NotBeNull();
        cut.Find("[aria-label='Remove Story B from Folder X']").Should().NotBeNull();
        cut.Markup.Should().Contain("Remove from group");
    }

    // ── Assign / reassign dispatch ───────────────────────────────────────────────

    [Fact]
    public async Task Admin_AssignsUnfiledStoryToFolder_DispatchesAssignOnly()
    {
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Admin);

        cut.Find("select[aria-label='Move Story A to folder']").Change(FolderXId.ToString());

        cut.WaitForState(() => _groupService.AssignStoryToFolderCalls.Count > 0, TimeSpan.FromSeconds(2));

        _groupService.AssignStoryToFolderCalls.Should().ContainSingle().Which
            .Should().Be((UnfiledGroupStoryId, FolderXId));
        _groupService.UnassignStoryFromFolderCalls.Should().BeEmpty(
            "an unfiled story has nothing to unassign from first");
    }

    [Fact]
    public async Task Admin_ReassignsFiledStory_AssignsNewThenUnassignsOld()
    {
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Admin);

        cut.Find("select[aria-label='Move Story B to folder']").Change(FolderYId.ToString());

        cut.WaitForState(() => _groupService.UnassignStoryFromFolderCalls.Count > 0, TimeSpan.FromSeconds(2));

        _groupService.UnassignStoryFromFolderCalls.Should().ContainSingle().Which
            .Should().Be((FiledGroupStoryId, FolderXId));
        _groupService.AssignStoryToFolderCalls.Should().ContainSingle().Which
            .Should().Be((FiledGroupStoryId, FolderYId));
    }

    [Fact]
    public async Task Admin_UnfilesStory_ChoosingUnfiledOption_DispatchesUnassignOnly()
    {
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Admin);

        cut.Find("select[aria-label='Move Story B to folder']").Change("");

        cut.WaitForState(() => _groupService.UnassignStoryFromFolderCalls.Count > 0, TimeSpan.FromSeconds(2));

        _groupService.UnassignStoryFromFolderCalls.Should().ContainSingle().Which
            .Should().Be((FiledGroupStoryId, FolderXId));
        _groupService.AssignStoryToFolderCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Admin_ClicksPerFolderUnassignButton_DispatchesUnassignForThatFolder()
    {
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Admin);

        cut.Find("[aria-label='Remove Story B from Folder X']").Click();

        cut.WaitForState(() => _groupService.UnassignStoryFromFolderCalls.Count > 0, TimeSpan.FromSeconds(2));

        _groupService.UnassignStoryFromFolderCalls.Should().ContainSingle().Which
            .Should().Be((FiledGroupStoryId, FolderXId));
    }

    // ── Remove from group — two-step confirm ────────────────────────────────────

    [Fact]
    public void RemoveTrigger_OpensConfirmDialog_WithoutCallingService()
    {
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Admin);

        cut.FindButton("Remove from group").Click();

        _groupService.RemoveStoryCalls.Should().BeEmpty(
            "the trigger must only open the confirm dialog, never remove directly");
        cut.Markup.Should().Contain("Remove story?");
    }

    [Fact]
    public async Task RemoveConfirmed_CallsRemoveStoryAsync()
    {
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Admin);

        // Two "Story A" overlays exist (unfiled) plus "Story B" (filed) — trigger the first
        // "Remove from group" button found; StoryDeck orders by the Stories array, Story A first.
        cut.FindButton("Remove from group").Click();
        cut.FindButton("Remove").Click();

        cut.WaitForState(() => _groupService.RemoveStoryCalls.Count > 0, TimeSpan.FromSeconds(2));

        _groupService.RemoveStoryCalls.Should().ContainSingle().Which.Should().Be(UnfiledGroupStoryId);
    }

    // ── The admin-less group (owner ruling, WU-UserDeletion) ──────────────────────

    private const string RescueHeading = "This group has no admin";

    [Fact]
    public void RescuePanel_RendersForAModerator_WhenTheGroupHasNoAdmin()
    {
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Member, adminCount: 0, asModerator: true);

        cut.Markup.Should().Contain(RescueHeading);
        _groupService.GetMembersCalls.Should().Be(1, "the panel loads the members to choose from");
    }

    [Theory]
    [InlineData(GroupRole.Member, 0, false)]  // an ordinary member of an admin-less group
    [InlineData(null, 0, false)]              // anonymous
    [InlineData(GroupRole.Member, 1, true)]   // a moderator, but the group has an admin
    [InlineData(null, 2, true)]
    public void RescuePanel_IsAbsent_UnlessAModeratorViewsAnAdminlessGroup(GroupRole? role, int adminCount, bool asModerator)
    {
        IRenderedComponent<GroupPage> cut = RenderGroup(role, adminCount, asModerator);

        cut.Markup.Should().NotContain(RescueHeading);
        _groupService.GetMembersCalls.Should().Be(0);
    }

    [Fact]
    public void RescuePanel_RefusedBecauseAnotherModeratorAssignedFirst_ReloadsTheGroup_HidesThePanel_KeepsTheMessage()
    {
        // error-handling.md's child-panel case (WU-UserDeletion review fixes): the panel's own member reload
        // left Group.AdminCount at 0, so it kept offering "Assign as admin" and every retry was refused.
        const string refusal = "This group still has an admin. A moderator can only assign an admin to a group that has none.";
        _groupService.Members =
        [
            new GroupMemberDto(21, "Ash", null, GroupRole.Member, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
        ];
        _moderationService.AssignGroupAdminCalls = [];
        _moderationService.AssignGroupAdminException = new ModerationValidationException([refusal]);
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Member, adminCount: 0, asModerator: true);
        int loadsBefore = _groupService.GetByIdCalls;

        // Another moderator's assignment lands server-side while this page still shows the panel.
        _groupService.GroupDetail = NewGroupDetail([NewFolderX(), NewFolderY()], adminCount: 1);
        cut.Find("select").Change("21");
        cut.Find("textarea").Input("Requested by the members");
        cut.FindButton("Assign as admin").Click();

        cut.WaitForState(() => !cut.Markup.Contains(RescueHeading), TimeSpan.FromSeconds(2));
        _groupService.GetByIdCalls.Should().BeGreaterThan(loadsBefore, "the refusal reloads the group itself");
        cut.Markup.Should().Contain("This group still has an admin", "the refusal survives the panel it came from");
        cut.FindAll("button").Should().NotContain(b => b.TextContent.Trim() == "Assign as admin");
    }

    [Fact]
    public void SoleAdmin_Leave_OpensTheWarning_AndLeavesOnlyOnConfirm()
    {
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Admin, adminCount: 1);

        cut.FindButton("Leave").Click();

        cut.Markup.Should().Contain("Leave as the only admin?");
        cut.Markup.Should().Contain("until a site moderator");
        _groupService.LeaveCalls.Should().Be(0, "the sole admin is warned before LeaveAsync runs");

        cut.FindButton("Leave group").Click();

        cut.WaitForState(() => _groupService.LeaveCalls > 0, TimeSpan.FromSeconds(2));
        _groupService.LeaveCalls.Should().Be(1);
    }

    [Fact]
    public void SoleAdmin_Leave_Cancelled_DoesNotLeave()
    {
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Admin, adminCount: 1);

        cut.FindButton("Leave").Click();
        cut.FindButton("Stay").Click();

        _groupService.LeaveCalls.Should().Be(0);
        cut.Markup.Should().NotContain("Leave as the only admin?");
    }

    [Theory]
    [InlineData(GroupRole.Admin, 2)]   // another admin remains
    [InlineData(GroupRole.Member, 1)]  // a member never sees the warning
    public void Leave_WithAnotherAdminLeft_LeavesDirectly(GroupRole role, int adminCount)
    {
        IRenderedComponent<GroupPage> cut = RenderGroup(role, adminCount);

        cut.FindButton("Leave").Click();

        cut.WaitForState(() => _groupService.LeaveCalls > 0, TimeSpan.FromSeconds(2));
        cut.Markup.Should().NotContain("Leave as the only admin?");
    }

    // ── Blog-post Report ───────────────────────────────────────────────────────────

    [Fact]
    public void BlogPosts_ReportShowsOnOthersPosts_NotOnTheViewersOwn()
    {
        // The viewer is user 1 (RenderGroup's signed-in claim).
        _blogService.GroupResult = (
        [
            new BlogPostListingDto(11, "My own post", "Snippet", DateTime.UtcNow, Rating.T, false, AuthorId: 1),
            new BlogPostListingDto(12, "Someone else's post", "Snippet", DateTime.UtcNow, Rating.T, false, AuthorId: 2),
        ], 2);

        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Member);

        // BlogPostCard: root div > title row > title link, so the card is the link's grandparent.
        IElement Card(string title) =>
            cut.FindAll("a[href^='/blog/']").Single(a => a.TextContent.Trim() == title).ParentElement!.ParentElement!;
        string[] ReportsOnCard(string title) =>
            [.. Card(title).QuerySelectorAll("button").Select(b => b.TextContent.Trim()).Where(t => t == "Report")];

        ReportsOnCard("Someone else's post").Should().ContainSingle();
        ReportsOnCard("My own post").Should().BeEmpty("the listing's AuthorId marks the viewer's own post");

        // The footer row exists only for a control it holds: the viewer's own card (no EditHref here,
        // and Report hidden) has none, not an empty bordered row (WU-TrackerFixes review fixes).
        Card("Someone else's post").QuerySelectorAll("div.border-t").Should().ContainSingle();
        Card("My own post").QuerySelectorAll("div.border-t").Should().BeEmpty();
    }

    [Fact]
    public async Task BlogPosts_Report_FilesABlogPostReport_NotAStoryReport()
    {
        // The page's single ReportDialog also serves the StoryDeck (ReportedEntityType.Story); the blog
        // card's wiring must send BlogPost with the post's id.
        _blogService.GroupResult = (
            [new BlogPostListingDto(12, "Someone else's post", "Snippet", DateTime.UtcNow, Rating.T, false, AuthorId: 2)], 1);
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Member);

        cut.FindAll("a[href^='/blog/']").Single(a => a.TextContent.Trim() == "Someone else's post")
            .ParentElement!.ParentElement!.QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Report")
            .Click();
        await ReportDialogDriver.SubmitAsync(cut);

        _reports.Submitted.Should().ContainSingle().Which
            .Should().Match<SubmitReportRequest>(r => r.EntityType == ReportedEntityType.BlogPost && r.EntityId == 12);
    }

    [Fact]
    public void BlogPosts_Anonymous_NoReport()
    {
        _blogService.GroupResult = (
            [new BlogPostListingDto(12, "Someone else's post", "Snippet", DateTime.UtcNow, Rating.T, false, AuthorId: 2)], 1);

        IRenderedComponent<GroupPage> cut = RenderGroup(role: null);

        cut.Markup.Should().Contain("Someone else's post");
        cut.FindAll("button").Where(b => b.TextContent.Trim() == "Report").Should().BeEmpty(
            "the report endpoint requires auth");
    }

    [Theory]
    [InlineData(null, 0)]              // anonymous: the report endpoint requires auth
    [InlineData(GroupRole.Member, 1)]
    public void StoryCards_Report_IsOfferedToSignedInViewersOnly(GroupRole? role, int expected)
    {
        // Wired for everyone, an anonymous Report crashed the page on WASM (the reasons read 401'd) and
        // filed an anonymous report on the circuit (WU-TrackerFixes browser pass, 2026-10-13).
        IRenderedComponent<GroupPage> cut = RenderGroup(role);

        cut.FindAll("button[aria-label='Story options']").First().Click();

        cut.FindAll("button").Count(b => b.TextContent.Trim() == "Report").Should().Be(expected);
    }

    // ── Inline refusals, never toasts (the WU-ErrorHandling2 follow-up, WU-TrackerFixes) ───────

    [Fact]
    public async Task Join_Refused_ShowsTheRefusalInline_WithSignInForAnExpiredSession()
    {
        _groupService.JoinException = new SessionExpiredException();
        IRenderedComponent<GroupPage> cut = RenderGroup(role: null, signedInNonMember: true);

        await cut.FindButton("Join Group").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        cut.Find("[role='alert']").TextContent.Should().Contain("session has expired",
            "the refusal shows beside the membership controls, not in a toast");
        cut.SignInLinks().Should().Be(1);
    }

    [Fact]
    public async Task RemoveStory_Refused_ShowsTheRefusalInline_AndAFreshAttemptClearsIt()
    {
        _groupService.RemoveStoryException = new GroupValidationException(["That story is no longer in this group."]);
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Admin);

        cut.FindButton("Remove from group").Click();
        await cut.FindButton("Remove").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        cut.Markup.Should().Contain("That story is no longer in this group.");
        cut.SignInLinks().Should().Be(0, "a validation refusal offers no Sign in");

        _groupService.RemoveStoryException = null;
        cut.FindButton("Remove from group").Click();
        await cut.FindButton("Remove").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        cut.Markup.Should().NotContain("That story is no longer in this group.");
    }

    [Fact]
    public void FileStory_Refused_ShowsTheRefusalAboveTheStories()
    {
        // ContentRatingExceededException (the folder's rating cap) is user-facing (WU-TrackerFixes review
        // fixes: the file surface had no test).
        _groupService.AssignStoryException = new ContentRatingExceededException("Story A is rated above the folder cap.");
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Admin);

        cut.Find("select[aria-label='Move Story A to folder']").Change(FolderXId.ToString());

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Story A is rated above the folder cap."));
        cut.FindAll("aside [role='alert']").Should().BeEmpty("a filing refusal shows above the stories, not in the tree");
        cut.SignInLinks().Should().Be(0);
    }

    [Fact]
    public void FolderTreeUnassign_Refused_ShowsTheRefusalInsideTheTree_WithSignInForAnExpiredSession()
    {
        _groupService.UnassignStoryException = new SessionExpiredException();
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Admin);
        int loadsBefore = _groupService.GetByIdCalls;

        cut.Find("[aria-label='Remove Story B from Folder X']").Click();

        cut.WaitForAssertion(() => cut.Find("aside [role='alert']").TextContent.Should().Contain("session has expired"));
        cut.SignInLinks().Should().Be(1);
        _groupService.GetByIdCalls.Should().Be(loadsBefore, "a reload would show the page as a signed-out visitor sees it");
    }

    [Theory]
    [InlineData("file")]
    [InlineData("unfile")]
    [InlineData("remove")]
    public async Task AStoryAnotherAdminRemoved_KeepsTheRefusal_AndLeavesThePage(string action)
    {
        _groupService.AssignStoryException = _groupService.UnassignStoryException = _groupService.RemoveStoryException =
            new KeyNotFoundException();
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Admin);
        // Another admin removed Story B, the filed one.
        _groupService.GroupDetail = NewGroupDetail([NewFolderX() with { Stories = [] }, NewFolderY()]) with
        {
            Stories = [new GroupStoryDto(UnfiledGroupStoryId, UnfiledStoryId)],
        };
        _storyService.StoriesById = new Dictionary<int, StoryListingDto> { [UnfiledStoryId] = NewStory(UnfiledStoryId, "Story A") };

        switch (action)
        {
            case "file":
                await cut.Find("select[aria-label='Move Story B to folder']").ChangeAsync(new() { Value = $"{FolderYId}" });
                break;
            case "unfile":
                await cut.Find("[aria-label='Remove Story B from Folder X']").ClickAsync(new());
                break;
            default:
                await cut.FindAll("button").Last(b => b.TextContent.Trim() == "Remove from group").ClickAsync(new());
                await cut.FindButton("Remove").ClickAsync(new());
                break;
        }

        cut.Find("[role='alert']").TextContent.Should().Contain(ExceptionPresenter.NotFoundMessage);
        cut.Markup.Should().NotContain("Story B").And.Contain("Story A");
    }

    [Fact]
    public async Task AnAddRefusedBecauseTheMembershipEnded_KeepsTheRefusal_AndOffersJoin()
    {
        _groupService.AddStoryException = new UnauthorizedAccessException();
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Member);
        _groupService.Role = null; // left in another tab

        await AddStoryAsync(cut);

        cut.Find("[role='alert']").TextContent.Should().Contain(ExceptionPresenter.GetUserMessage(_groupService.AddStoryException));
        cut.FindAll("button").Select(b => b.TextContent.Trim())
            .Should().Contain("Join Group").And.NotContain(["Leave", "+ Add Story"]);
        cut.HasComponent<StoryTitlePicker>().Should().BeFalse("its form offers what was just refused");

        _groupService.Role = GroupRole.Member;
        await cut.FindButton("Join Group").ClickAsync(new());
        cut.FindAll("[role='alert']").Should().BeEmpty("a member again may add a story");
    }

    [Fact]
    public async Task AnAddRefusedForThePickedStory_LeavesThePageAsItWas()
    {
        _groupService.AddStoryException = new ContentRatingExceededException("A story is rated above the group cap.");
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Member);
        int loadsBefore = _groupService.GetByIdCalls;

        await AddStoryAsync(cut);

        cut.Find("[role='alert']").TextContent.Should().Contain("A story is rated above the group cap.");
        _groupService.GetByIdCalls.Should().Be(loadsBefore, "the refusal says nothing about the group");
    }

    private static async Task AddStoryAsync(IRenderedComponent<GroupPage> cut)
    {
        await cut.FindButton("+ Add Story").ClickAsync(new());
        await cut.InvokeAsync(() => cut.FindComponent<StoryTitlePicker>().Instance.OnStorySelected
            .InvokeAsync(new StoryTitleSearchDto(9, "A story", "author")));
    }

    [Fact]
    public async Task AMoveTheNewFolderRefuses_LeavesTheStoryInItsFolder()
    {
        _groupService.AssignStoryException = new ContentRatingExceededException("Story B is rated above the folder cap.");
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Admin);

        await cut.Find("select[aria-label='Move Story B to folder']").ChangeAsync(new() { Value = $"{FolderYId}" });

        _groupService.UnassignStoryFromFolderCalls.Should().BeEmpty("the story leaves its folder only once the new one has taken it");
        cut.Markup.Should().Contain("Story B is rated above the folder cap.");
        cut.Find("select[aria-label='Move Story B to folder']").GetAttribute("value").Should().Be($"{FolderXId}");
    }

    [Fact]
    public async Task AMoveThatFailsAfterTheNewFolderTookTheStory_ShowsItInBothFolders()
    {
        _groupService.UnassignStoryException = new KeyNotFoundException();
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Admin);
        _groupService.GroupDetail = NewGroupDetail([NewFolderX(), NewFolderY() with { Stories = NewFolderX().Stories }]);

        await cut.Find("select[aria-label='Move Story B to folder']").ChangeAsync(new() { Value = $"{FolderYId}" });

        _groupService.AssignStoryToFolderCalls.Should().ContainSingle().Which.Should().Be((FiledGroupStoryId, FolderYId));
        cut.Find("[role='alert']").TextContent.Should().Contain(ExceptionPresenter.NotFoundMessage);
        cut.FindAll("[aria-label='Remove Story B from Folder X'], [aria-label='Remove Story B from Folder Y']").Should().HaveCount(2);
    }

    [Fact]
    public async Task ARefusalWhoseReloadAlsoFails_KeepsTheRefusal_AndTheGroup()
    {
        _groupService.UnassignStoryException = new KeyNotFoundException();
        IRenderedComponent<GroupPage> cut = RenderGroup(GroupRole.Admin);
        _groupService.GetByIdException = new SessionExpiredException();

        await cut.Find("[aria-label='Remove Story B from Folder X']").ClickAsync(new());

        cut.Find("aside [role='alert']").TextContent.Should()
            .Contain(ExceptionPresenter.NotFoundMessage).And.Contain("session has expired");
        cut.SignInLinks().Should().Be(1);
        cut.Markup.Should().Contain("Story B").And.NotContain("Loading…");
    }
}
