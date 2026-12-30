using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <c>/mod/users/{UserId:int?}</c> renders two different surfaces off one route: a lookup view with
/// no id, a per-user history + account-action view with one. The parameter was declared and never
/// read from WU34 until WU-UserModeration wired it, so these are the first tests
/// to drive either branch.
///
/// <para>The UTC-Kind regression test that used to live here moved to
/// <see cref="AccountActionPanelTests"/> along with the panel itself — the fix now has one
/// implementation shared by this page and <c>/mod/reports</c>.</para>
///
/// <para>Picking a user through <c>UserPicker</c> is deliberately not driven here: it needs
/// JS-level typeahead interaction bUnit doesn't drive reliably, the same documented limitation as
/// <c>StoryTitlePickerTests</c>/<c>ModSpotlightPageTests</c>. The search itself is covered at the
/// Integration tier (<c>UserProfileEndpointsTests</c>), and the action path by
/// <c>ModerationServiceTests</c>.</para>
///
/// Tier: RazorComponents (bUnit).
/// </summary>
public class ModUsersPageTests : BunitContext
{
    private static readonly ReportQueueItemDto UserReport = new(
        ReportId: 1,
        EntityType: ReportedEntityType.User,
        EntityId: 42,
        TargetLabel: "SomeUser",
        TargetUrl: "/user/42",
        ReasonName: "Harassment",
        Notes: null,
        Status: ReportStatusEnum.Open,
        ReporterUserName: "Reporter",
        ModeratorUserId: null,
        ActionTaken: null,
        DateReported: DateTime.UtcNow,
        DateResolved: null,
        TargetActiveReportCount: 1);

    private RecordingModerationWriteService Arrange(UserModerationHistoryDto? history = null, params ReportQueueItemDto[] queue)
    {
        // CanalaveTypeahead (inside UserPicker) touches typeahead.js on render.
        JSInterop.Mode = JSRuntimeMode.Loose;

        RecordingModerationWriteService writeService = new();
        Services.AddSingleton<IModerationReadService>(new StaticModerationReadService(history, queue is [] ? [UserReport] : queue));
        Services.AddSingleton<IModerationWriteService>(writeService);
        // The reason picker reads the member-facing submission service since the owner ruling's split.
        Services.AddSingleton<IReportSubmissionService>(new FakeReportSubmissionService
        {
            Reasons = [new ReportReasonDto(4, "Harassment", null)],
        });
        Services.AddSingleton<IUserProfileReadService>(new FakeUserProfileReadService());
        this.AddAuthorization().SetAuthorized("mod-user").SetRoles("Moderator");
        return writeService;
    }

    [Fact]
    public void NoUserId_RendersLookupPicker_AndReportedUsersTable()
    {
        Arrange();

        IRenderedComponent<ModUsersPage> cut = Render<ModUsersPage>();

        cut.WaitForAssertion(() =>
            cut.Find("input[type=text]").GetAttribute("placeholder").Should().Be("Type a username..."));

        cut.Markup.Should().Contain("Reported users");
        cut.Markup.Should().Contain("SomeUser", "the already-reported triage list stays on the lookup view");
        cut.Markup.Should().Contain("/mod/users/42", "each triage row links into that user's history");
    }

    [Fact]
    public void NoUserId_ListsEachReportedUserOnce_ByTheReportThatStillWaits_ElseTheNewest()
    {
        ReportQueueItemDto Report(long userId, string label, string reason, int daysAgo, bool resolved) => UserReport with
        {
            EntityId = userId, TargetLabel = label, ReasonName = reason, DateReported = DateTime.UtcNow.AddDays(-daysAgo),
            Status = resolved ? ReportStatusEnum.ResolvedActionTaken : ReportStatusEnum.Open,
            DateResolved = resolved ? DateTime.UtcNow : null,
        };
        Arrange(history: null,
            Report(42, "StillReported", "Spam", 9, resolved: false),
            Report(42, "StillReported", "Harassment", 8, resolved: false),
            Report(7, "Answered", "Plagiarism", 7, resolved: true),
            Report(7, "Answered", "Other", 6, resolved: true),
            Report(42, "StillReported", "Other", 5, resolved: true));

        IRenderedComponent<ModUsersPage> cut = Render<ModUsersPage>();
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("StillReported"));

        cut.FindAll("tbody tr").Select(row => (row.Children[0].TextContent.Trim(), row.Children[2].TextContent.Trim()))
            .Should().Equal(("StillReported", "Harassment"), ("Answered", "Other"));
    }

    [Theory]
    [InlineData(ModeratorActionType.WarnUser, "Warned")]
    [InlineData(ModeratorActionType.SuspendUser, "Suspended until 2027-01-31 12:00 UTC")]
    [InlineData(ModeratorActionType.BanUser, "Banned")]
    [InlineData(ModeratorActionType.ReinstateUser, "Reinstated")]
    [InlineData(ModeratorActionType.RemoveContent, "Content removed")]
    [InlineData(ModeratorActionType.RevokeAutoApprove, "Auto-approve revoked")]
    [InlineData(ModeratorActionType.RestoreAutoApprove, "Auto-approve restored")]
    [InlineData(ModeratorActionType.AssignGroupAdmin, "Group admin assigned")]
    [InlineData(null, null)]
    public void WithUserId_HistorySaysWhatWasDone_AboveTheModeratorsNote(ModeratorActionType? done, string? inWords)
    {
        Arrange(new UserModerationHistoryDto(
            UserId: 42, Username: "SomeUser", AvatarUrl: null, AccountStatus: AccountStatusEnum.Active,
            SuspendedUntilUtc: null, ActiveReportCount: 0, Reports:
            [
                UserReport with
                {
                    ModeratorAction = done, ActionTaken = "The note.",
                    SuspendedUntilUtc = done == ModeratorActionType.SuspendUser ? new DateTime(2027, 1, 31, 12, 0, 0, DateTimeKind.Utc) : null,
                },
            ]));

        IRenderedComponent<ModUsersPage> cut = Render<ModUsersPage>(p => p.Add(c => c.UserId, 42));
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Report history"));

        AngleSharp.Dom.IElement cell = cut.Find("[data-testid=history-action]");
        cell.QuerySelector("span")?.TextContent.Should().Be(inWords);
        cell.QuerySelectorAll("span").Should().HaveCount(inWords is null ? 0 : 1);
        cell.TextContent.Should().Contain("The note.");
    }

    [Fact]
    public void WithUserId_RendersAccountStandingAndHistory()
    {
        Arrange(new UserModerationHistoryDto(
            UserId: 42,
            Username: "SomeUser",
            AvatarUrl: null,
            AccountStatus: AccountStatusEnum.Suspended,
            SuspendedUntilUtc: new DateTime(2026, 8, 20, 0, 0, 0, DateTimeKind.Utc),
            ActiveReportCount: 3,
            Reports: [UserReport]));

        IRenderedComponent<ModUsersPage> cut = Render<ModUsersPage>(p => p.Add(c => c.UserId, 42));

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Report history"));

        cut.Markup.Should().Contain("SomeUser");
        cut.Markup.Should().Contain("Suspended", "the current account standing is the headline fact");
        cut.Markup.Should().Contain("2026-08-20", "a suspension's end date is what makes it not a ban");
        cut.Markup.Should().Contain("3 active report(s)");
        cut.Markup.Should().Contain("Harassment");

        // Owner ruling (WU-ModerationIntegrity): the history now reads ReportedUserId across every target
        // type, so the scope caveat it used to carry is deleted, not narrowed.
        cut.Markup.Should().NotContain("not listed here");

        // The profile route is /user/{UserId:int}; the username form 404'd (WU-TrackerFixes).
        cut.FindAll("a").Single(a => a.TextContent.Trim() == "View profile")
            .GetAttribute("href").Should().Be("/user/42");
    }

    [Fact]
    public void WithUserId_HistoryShowsATargetColumn_ForContentReports_AndDeletedTargets()
    {
        ReportQueueItemDto storyReport = UserReport with
        {
            ReportId = 2, EntityType = ReportedEntityType.Story, EntityId = 7,
            TargetLabel = "The Reported Story", TargetUrl = "/story/7/the-reported-story",
        };
        ReportQueueItemDto deletedComment = UserReport with
        {
            ReportId = 3, EntityType = ReportedEntityType.Comment, EntityId = 99,
            TargetLabel = "[deleted Comment]", TargetUrl = null,
        };
        Arrange(new UserModerationHistoryDto(
            UserId: 42, Username: "SomeUser", AvatarUrl: null, AccountStatus: AccountStatusEnum.Active,
            SuspendedUntilUtc: null, ActiveReportCount: 1, Reports: [storyReport, deletedComment, UserReport]));

        IRenderedComponent<ModUsersPage> cut = Render<ModUsersPage>(p => p.Add(c => c.UserId, 42));
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Report history"));

        var targets = cut.FindAll("[data-testid=history-target]");
        targets.Should().HaveCount(3);
        targets[0].TextContent.Should().Contain("Story").And.Contain("The Reported Story");
        targets[0].QuerySelector("a")!.GetAttribute("href").Should().Be("/story/7/the-reported-story",
            "a report about the user's content links to that content");
        targets[1].TextContent.Should().Contain("[deleted Comment]");
        targets[1].QuerySelector("a").Should().BeNull("a deleted target has nothing to link to");
        targets[2].TextContent.Should().Contain("User");
    }

    [Fact]
    public void WithUserId_Active_OffersNoReinstate()
    {
        Arrange(new UserModerationHistoryDto(
            UserId: 42, Username: "SomeUser", AvatarUrl: null, AccountStatus: AccountStatusEnum.Active,
            SuspendedUntilUtc: null, ActiveReportCount: 0, Reports: []));

        IRenderedComponent<ModUsersPage> cut = Render<ModUsersPage>(p => p.Add(c => c.UserId, 42));
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Account action"));

        cut.FindAll("button").Should().NotContain(b => b.TextContent.Trim() == "Reinstate",
            "an Active account has nothing to reinstate");
    }

    [Theory]
    [InlineData(true, false, new string[0])]
    [InlineData(false, true, new[] { "Reinstate", "Revoke auto-approve" })]
    public void OnesOwnAndAnAdministratorsAccount_OfferOnlyWhatIsTheViewersToDo(bool own, bool onlyForAdmins, string[] offered)
    {
        Arrange(new UserModerationHistoryDto(
            UserId: 42, Username: "SomeUser", AvatarUrl: null, AccountStatus: AccountStatusEnum.Warned,
            SuspendedUntilUtc: null, ActiveReportCount: 0, Reports: [], IsOwnAccount: own, OnlyForAdmins: onlyForAdmins));

        IRenderedComponent<ModUsersPage> cut = Render<ModUsersPage>(p => p.Add(c => c.UserId, 42));
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Account action"));

        string[] actions = ["Warn", "Suspend", "Ban", "Reinstate", "Revoke auto-approve"];
        cut.FindAll("button").Select(b => b.TextContent.Trim()).Intersect(actions).Should().Equal(offered);
        cut.Markup.Should().Contain(own ? "This is your own account" : "This account is an administrator's");
        cut.FindAll("#mod-action-reason-kind").Should().HaveCount(own ? 0 : 1, "a change of auto-approve asks for a category");
    }

    [Fact]
    public async Task WithUserId_Banned_ReinstateSubmitsReinstateUserAsync()
    {
        RecordingModerationWriteService writeService = Arrange(new UserModerationHistoryDto(
            UserId: 42, Username: "SomeUser", AvatarUrl: null, AccountStatus: AccountStatusEnum.Banned,
            SuspendedUntilUtc: null, ActiveReportCount: 0, Reports: []));

        IRenderedComponent<ModUsersPage> cut = Render<ModUsersPage>(p => p.Add(c => c.UserId, 42));
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Account action"));

        cut.FindButton("Reinstate").Click();
        cut.FindAll("input[type=datetime-local]").Should().BeEmpty("Reinstate has no end date");
        cut.Find("textarea").Change("Appeal upheld.");
        await cut.FindButton("Confirm").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        writeService.LastReinstate.Should().Be((42, "Appeal upheld.", new AccountStatusDto(AccountStatusEnum.Banned, null)),
            "Reinstate has its own method — the only path out of a ban (service §2.1.3)");
        writeService.LastUserAction.Should().BeNull("Reinstate never goes through the account-action overload");
    }

    [Fact]
    public void WithUnknownUserId_RendersNotFoundState()
    {
        Arrange(history: null);

        IRenderedComponent<ModUsersPage> cut = Render<ModUsersPage>(p => p.Add(c => c.UserId, 999));

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("No user with id 999 exists."));
        cut.Markup.Should().NotContain("Report history");
    }

    [Fact]
    public async Task WithUserId_BanSubmitsModeratorInitiatedAction()
    {
        RecordingModerationWriteService writeService = Arrange(new UserModerationHistoryDto(
            UserId: 42,
            Username: "SomeUser",
            AvatarUrl: null,
            AccountStatus: AccountStatusEnum.Active,
            SuspendedUntilUtc: null,
            ActiveReportCount: 0,
            Reports: []));

        IRenderedComponent<ModUsersPage> cut = Render<ModUsersPage>(p => p.Add(c => c.UserId, 42));
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Account action"));

        cut.FindButton("Ban").Click();
        cut.Find("textarea").Change("Ban evasion.");
        await cut.FindButton("Confirm").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        // The user-keyed overload, not the report-keyed one — this page has no report to act on.
        writeService.LastUserAction.Should().NotBeNull();
        writeService.LastUserAction!.Value.TargetUserId.Should().Be(42);
        writeService.LastUserAction.Value.Action.Should().Be(ModeratorActionType.BanUser);
        writeService.LastUserAction.Value.Reason.Should().Be("Ban evasion.");
        writeService.LastUserAction.Value.ReasonId.Should().Be(4, "the first seeded reason the fake offers");
    }

    // The page's first move put the list that the full load restored back over the one read since.
    [Fact]
    public async Task TheReportedUsers_ReadAgainAfterAnAction_AreNotPutBackByTheMoveToTheLookUp()
    {
        Arrange(new UserModerationHistoryDto(
            UserId: 42, Username: "SomeUser", AvatarUrl: null, AccountStatus: AccountStatusEnum.Active,
            SuspendedUntilUtc: null, ActiveReportCount: 0, Reports: []));
        await this.RestoreDeclarativeStateAsync<ModUsersPage>(
            (nameof(ModUsersPage.UserReports), new[] { UserReport with { TargetLabel = "Before" } }));
        IRenderedComponent<ModUsersPage> cut = Render<ModUsersPage>(p => p.Add(c => c.UserId, 42));
        cut.Instance.UserReports!.Single().TargetLabel.Should().Be("Before", "a restored list is not read again");

        cut.FindButton("Warn").Click();
        cut.Find("textarea").Change("Spam.");
        await cut.FindButton("Confirm").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        cut.Render(p => p.Add(c => c.UserId, (int?)null));

        cut.Find("tbody").TextContent.Should().Contain("SomeUser").And.NotContain("Before");
    }

    // ── Story-approval trust (WU-StoryLifecycle, owner ruling) ────────────────────

    [Fact]
    public void WithUserId_ShowsTrustLine()
    {
        Arrange(new UserModerationHistoryDto(
            UserId: 42, Username: "SomeUser", AvatarUrl: null, AccountStatus: AccountStatusEnum.Active,
            SuspendedUntilUtc: null, ActiveReportCount: 0, Reports: [],
            ApprovedStorySubmissions: 3, CanAutoApprove: false));

        IRenderedComponent<ModUsersPage> cut = Render<ModUsersPage>(p => p.Add(c => c.UserId, 42));
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Account action"));

        cut.Find("[data-testid=trust-line]").TextContent.Should()
            .Contain("3 approved submissions").And.Contain("auto-approve off");
        cut.FindButton("Restore auto-approve").Should().NotBeNull(
            "with the waiver revoked, the control offers the reverse move");
    }

    [Fact]
    public async Task WithUserId_RevokeAutoApprove_CallsServiceWithReasonAndFlippedFlag()
    {
        RecordingModerationWriteService writeService = Arrange(new UserModerationHistoryDto(
            UserId: 42, Username: "SomeUser", AvatarUrl: null, AccountStatus: AccountStatusEnum.Active,
            SuspendedUntilUtc: null, ActiveReportCount: 0, Reports: [],
            ApprovedStorySubmissions: 1, CanAutoApprove: true));

        IRenderedComponent<ModUsersPage> cut = Render<ModUsersPage>(p => p.Add(c => c.UserId, 42));
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Account action"));

        cut.FindButton("Revoke auto-approve").Click();
        cut.Find("#auto-approve-reason").Change("Spam after approval.");
        await cut.FindButton("Confirm").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        writeService.LastAutoApprove.Should().Be((42, false, (short)4, "Spam after approval."));
    }

    [Fact]
    public async Task WithUserId_RevokeAutoApprove_WithoutReason_DoesNotCallService()
    {
        RecordingModerationWriteService writeService = Arrange(new UserModerationHistoryDto(
            UserId: 42, Username: "SomeUser", AvatarUrl: null, AccountStatus: AccountStatusEnum.Active,
            SuspendedUntilUtc: null, ActiveReportCount: 0, Reports: []));

        IRenderedComponent<ModUsersPage> cut = Render<ModUsersPage>(p => p.Add(c => c.UserId, 42));
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Account action"));

        cut.FindButton("Revoke auto-approve").Click();
        await cut.FindButton("Confirm").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        writeService.LastAutoApprove.Should().BeNull();
        cut.Markup.Should().Contain("A reason is required.");
    }

    private sealed class StaticModerationReadService(
        UserModerationHistoryDto? history,
        params ReportQueueItemDto[] reports) : IModerationReadService
    {
        public Task<ReportQueueItemDto[]> GetReportQueueAsync(bool includeResolved = false) => Task.FromResult(reports);
        public Task<StorySubmissionQueueItemDto[]> GetPendingSubmissionsAsync() => Task.FromResult(Array.Empty<StorySubmissionQueueItemDto>());
        public Task<UserModerationHistoryDto?> GetUserModerationHistoryAsync(int userId) => Task.FromResult(history);
    }

    private sealed class RecordingModerationWriteService : IModerationWriteService
    {
        public (int TargetUserId, short ReasonId, ModeratorActionType Action, string Reason, DateTime? Until)? LastUserAction { get; private set; }
        public (int TargetUserId, bool CanAutoApprove, short ReasonId, string Reason)? LastAutoApprove { get; private set; }
        public (int TargetUserId, string Reason, AccountStatusDto Shown)? LastReinstate { get; private set; }

        public Task AssignGroupAdminAsync(int groupId, int targetUserId, string notes) => throw new NotImplementedException();

        public Task ReinstateUserAsync(int targetUserId, string reason, AccountStatusDto shown)
        {
            LastReinstate = (targetUserId, reason, shown);
            return Task.CompletedTask;
        }

        public Task SetCanAutoApproveAsync(int targetUserId, bool canAutoApprove, short reasonId, string reason)
        {
            LastAutoApprove = (targetUserId, canAutoApprove, reasonId, reason);
            return Task.CompletedTask;
        }

        public Task<ReportQueueItemDto[]> GetReportQueueAsync(bool includeResolved = false) => throw new NotImplementedException();
        public Task<StorySubmissionQueueItemDto[]> GetPendingSubmissionsAsync() => throw new NotImplementedException();
        public Task<UserModerationHistoryDto?> GetUserModerationHistoryAsync(int userId) => throw new NotImplementedException();

        public Task ClaimReportAsync(long reportId) => throw new NotImplementedException();
        public Task ResolveNoActionAsync(long reportId, string? actionNotes) => throw new NotImplementedException();
        public Task ResolveWithRemovalAsync(long reportId, string removalReason, bool hardDelete = false) => throw new NotImplementedException();
        public Task ApproveStoryAsync(int storyId, DateTime? submittedShown) => throw new NotImplementedException();
        public Task RejectStoryAsync(int storyId, string reason, DateTime? submittedShown) => throw new NotImplementedException();

        public Task ApplyAccountActionAsync(long reportId, ModeratorActionType action,
            string reason, AccountStatusDto shown, DateTime? suspendedUntilUtc = null) =>
            throw new NotImplementedException("/mod/users acts on a user, never on a report id.");

        public Task ApplyAccountActionToUserAsync(int targetUserId, short reasonId,
            ModeratorActionType action, string reason, AccountStatusDto shown, DateTime? suspendedUntilUtc = null)
        {
            LastUserAction = (targetUserId, reasonId, action, reason, suspendedUntilUtc);
            return Task.CompletedTask;
        }
    }
}
