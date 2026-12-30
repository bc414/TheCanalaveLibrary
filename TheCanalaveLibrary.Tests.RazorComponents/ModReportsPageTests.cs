using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="ModReportsPage"/>'s action panel (WU-ModerationIntegrity, 2026-09-30): a <c>User</c>-typed
/// report is resolved with an account action, never a removal — the service refuses
/// <c>ResolveWithRemovalAsync</c> for it (an owner ruling forbids bulk-closing a user's reports, and
/// removal must be unreachable for a target it cannot act on) — so "Hide content"
/// is not offered for one. The service refusal itself is Integration-covered
/// (<c>ModerationIntegrityTests.RemovalOfAUserReport_IsRefused_AndTheReportStaysOpen</c>).
/// Tier: RazorComponents (bUnit).
/// </summary>
public class ModReportsPageTests : BunitContext
{
    public ModReportsPageTests() => JSInterop.Mode = JSRuntimeMode.Loose; // SaveHold calls the browser

    private static ReportQueueItemDto Claimed(long reportId, ReportedEntityType type, string label) => new(
        ReportId: reportId,
        EntityType: type,
        EntityId: 42,
        TargetLabel: label,
        TargetUrl: null,
        ReasonName: "Harassment",
        Notes: null,
        Status: ReportStatusEnum.UnderReview,
        ReporterUserName: "Reporter",
        ModeratorUserId: 1,
        ActionTaken: null,
        DateReported: DateTime.UtcNow,
        DateResolved: null,
        TargetActiveReportCount: 1);

    private IRenderedComponent<ModReportsPage> RenderWithQueue(params ReportQueueItemDto[] queue) =>
        RenderWithQueue(removalFailure: null, queue);

    private IRenderedComponent<ModReportsPage> RenderWithQueue(Exception? removalFailure, params ReportQueueItemDto[] queue) =>
        RenderWithQueue(removalFailure, claimFailure: null, queue);

    private IRenderedComponent<ModReportsPage> RenderWithQueue(
        Exception? removalFailure, Exception? claimFailure, params ReportQueueItemDto[] queue)
    {
        Services.AddSingleton<IModerationWriteService>(new QueueOnlyModerationWriteService(queue, removalFailure, claimFailure));
        return Render<ModReportsPage>();
    }

    [Fact]
    public void UserReport_OffersNoHideContent_ButKeepsTheAccountActions()
    {
        IRenderedComponent<ModReportsPage> cut = RenderWithQueue(Claimed(1, ReportedEntityType.User, "SomeUser"));

        cut.FindButton("Act").Click();

        ButtonTexts(cut).Should().NotContain("Hide content",
            "a User report cannot be resolved by removal — the service refuses it");
        ButtonTexts(cut).Should().Contain(["No action", "Warn user", "Suspend user", "Ban user"]);
    }

    [Fact]
    public void AReportOnAnAdministratorsStory_OffersAModeratorNoAccountAction()
    {
        IRenderedComponent<ModReportsPage> cut = RenderWithQueue(
            Claimed(2, ReportedEntityType.Story, "A Story") with { AccountOnlyForAdmins = true });

        cut.FindButton("Act").Click();

        ButtonTexts(cut).Should().Contain(["No action", "Hide content"])
            .And.NotContain(["Warn user", "Suspend user", "Ban user"]);
        cut.Markup.Should().Contain("is an administrator's");
    }

    [Fact]
    public void AReportOnABannedAdministrator_IsAnsweredByTheStandingBan()
    {
        IRenderedComponent<ModReportsPage> cut = RenderWithQueue(Claimed(2, ReportedEntityType.User, "An Admin") with
        {
            AccountOnlyForAdmins = true, AccountStanding = new(AccountStatusEnum.Banned, null)
        });

        cut.FindButton("Act").Click();

        ButtonTexts(cut).Should().Contain("Ban user", "\"No action\" alone would tell the reporter something false")
            .And.NotContain(["Warn user", "Suspend user"]);
        cut.Markup.Should().Contain("It is banned already");
    }

    [Fact]
    public void StoryReport_OffersHideContent()
    {
        IRenderedComponent<ModReportsPage> cut = RenderWithQueue(Claimed(2, ReportedEntityType.Story, "A Story"));

        cut.FindButton("Act").Click();

        ButtonTexts(cut).Should().Contain("Hide content");
    }

    [Fact]
    public async Task HideContent_AnExpiredSession_ThenAnEmptyReason_OffersNoStaleSignIn()
    {
        // The flag travels with the message (the WU-ErrorHandling2 follow-up, WU-TrackerFixes): the
        // early-return "A removal reason is required." used to inherit the previous failure's Sign in.
        IRenderedComponent<ModReportsPage> cut = RenderWithQueue(
            new SessionExpiredException(), Claimed(3, ReportedEntityType.Story, "A Story"));
        cut.FindButton("Act").Click();

        cut.Find("#action-notes").Change("Spam.");
        await cut.FindButton("Hide content").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        cut.SignInLinks().Should().Be(1, "the removal failed on an expired session");

        cut.Find("#action-notes").Change("");
        await cut.FindButton("Hide content").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        cut.Markup.Should().Contain("A removal reason is required.");
        cut.SignInLinks().Should().Be(0, "a validation message never carries the last failure's Sign in");
    }

    [Fact]
    public async Task Claim_AnExpiredSession_WithNoPanelOpen_ShowsTheMessageAndSignIn()
    {
        IRenderedComponent<ModReportsPage> cut = RenderWithQueue(
            removalFailure: null, new SessionExpiredException(), Claimed(4, ReportedEntityType.Story, "A Story") with { Status = ReportStatusEnum.Open });

        await cut.FindButton("Claim").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        cut.FindAll("#action-notes").Should().BeEmpty("no action panel is open");
        cut.Markup.Should().Contain(new SessionExpiredException().Message);
        cut.SignInLinks().Should().Be(1, "the claim failed on an expired session");
    }

    [Fact]
    public async Task Claim_Failing_WithAnotherReportsPanelOpen_ShowsTheMessageOutsideThatPanel()
    {
        IRenderedComponent<ModReportsPage> cut = RenderWithQueue(
            removalFailure: null, new SessionExpiredException(),
            Claimed(5, ReportedEntityType.Story, "Claimed Story"),
            Claimed(6, ReportedEntityType.Story, "Open Story") with { Status = ReportStatusEnum.Open });
        cut.FindButton("Act").Click();

        await cut.FindButton("Claim").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        cut.Find("#action-notes").ParentElement!.ParentElement!.TextContent
            .Should().NotContain(new SessionExpiredException().Message, "the panel belongs to another report");
        cut.Markup.Should().Contain(new SessionExpiredException().Message);
    }

    [Fact]
    public async Task Claim_Failing_ThenALaterAction_ClearsTheMessage()
    {
        IRenderedComponent<ModReportsPage> cut = RenderWithQueue(
            removalFailure: null, new SessionExpiredException(),
            Claimed(7, ReportedEntityType.Story, "Claimed Story"),
            Claimed(8, ReportedEntityType.Story, "Open Story") with { Status = ReportStatusEnum.Open });
        string message = new SessionExpiredException().Message;

        await cut.FindButton("Claim").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        cut.Markup.Should().Contain(message);
        cut.FindButton("Act").Click();
        cut.Markup.Should().NotContain(message, "opening a panel is a later action");
        cut.SignInLinks().Should().Be(0);

        await cut.FindButton("Claim").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        cut.Markup.Should().Contain(message);
        cut.Find("input[type=checkbox]").Change(true);
        cut.Markup.Should().NotContain(message, "the Show resolved reload is a later action");
    }

    [Fact]
    public void ShowResolved_Refused_KeepsTheQueue_AndTheCheckboxThatDescribesIt()
    {
        QueueOnlyModerationWriteService service = new([Claimed(9, ReportedEntityType.Story, "A Story")]);
        Services.AddSingleton<IModerationWriteService>(service);
        IRenderedComponent<ModReportsPage> cut = Render<ModReportsPage>();
        service.QueueFailure = new SessionExpiredException();

        cut.Find("input[type=checkbox]").Change(true);

        cut.Markup.Should().Contain("A Story").And.Contain(new SessionExpiredException().Message);
        cut.SignInLinks().Should().Be(1);
        cut.Find("input[type=checkbox]").HasAttribute("checked").Should().BeFalse("the queue shown has no resolved reports");

        service.QueueFailure = null;
        cut.Find("input[type=checkbox]").Change(true);

        cut.Find("input[type=checkbox]").HasAttribute("checked").Should().BeTrue();
        cut.SignInLinks().Should().Be(0);
    }

    [Fact]
    public void AnAcceptedAction_WhoseReloadFails_SaysBoth_OverTheQueue()
    {
        QueueOnlyModerationWriteService service = new([Claimed(10, ReportedEntityType.Story, "A Story")]) { AcceptsNoAction = true };
        Services.AddSingleton<IModerationWriteService>(service);
        IRenderedComponent<ModReportsPage> cut = Render<ModReportsPage>();
        cut.FindButton("Act").Click();
        service.QueueFailure = new SessionExpiredException();

        cut.FindButton("No action").Click();

        cut.FindAll("#action-notes").Should().BeEmpty("the accepted action closed its panel");
        cut.Find("[role='alert']").TextContent.Should().Contain("Your action went through").And.Contain(new SessionExpiredException().Message);
        cut.SignInLinks().Should().Be(1);
        cut.Markup.Should().Contain("A Story").And.NotContain("Loading");
    }

    private static IEnumerable<string> ButtonTexts(IRenderedComponent<ModReportsPage> cut) =>
        cut.FindAll("button").Select(b => b.TextContent.Trim()).ToList();

    /// <summary>Serves a fixed queue; every action throws, the given failure or NotImplementedException, unless
    /// <see cref="AcceptsNoAction"/> is set.</summary>
    private sealed class QueueOnlyModerationWriteService(
        ReportQueueItemDto[] queue, Exception? removalFailure = null, Exception? claimFailure = null)
        : IModerationWriteService
    {
        public Exception? QueueFailure { get; set; }
        public bool AcceptsNoAction { get; init; }

        public Task<ReportQueueItemDto[]> GetReportQueueAsync(bool includeResolved = false) =>
            QueueFailure is null ? Task.FromResult(queue) : Task.FromException<ReportQueueItemDto[]>(QueueFailure);
        public Task<StorySubmissionQueueItemDto[]> GetPendingSubmissionsAsync() => throw new NotImplementedException();
        public Task<UserModerationHistoryDto?> GetUserModerationHistoryAsync(int userId) => throw new NotImplementedException();
        public Task ClaimReportAsync(long reportId) => throw claimFailure ?? new NotImplementedException();
        public Task ResolveNoActionAsync(long reportId, string? actionNotes) =>
            AcceptsNoAction ? Task.CompletedTask : throw new NotImplementedException();
        public Task ResolveWithRemovalAsync(long reportId, string removalReason, bool hardDelete = false) =>
            throw removalFailure ?? new NotImplementedException();
        public Task ApplyAccountActionAsync(long reportId, ModeratorActionType action, string reason, AccountStatusDto shown, DateTime? suspendedUntilUtc = null) => throw new NotImplementedException();
        public Task ApplyAccountActionToUserAsync(int targetUserId, short reasonId, ModeratorActionType action, string reason, AccountStatusDto shown, DateTime? suspendedUntilUtc = null) => throw new NotImplementedException();
        public Task ReinstateUserAsync(int targetUserId, string reason, AccountStatusDto shown) => throw new NotImplementedException();
        public Task AssignGroupAdminAsync(int groupId, int targetUserId, string notes) => throw new NotImplementedException();
        public Task ApproveStoryAsync(int storyId, DateTime? submittedShown) => throw new NotImplementedException();
        public Task RejectStoryAsync(int storyId, string reason, DateTime? submittedShown) => throw new NotImplementedException();
        public Task SetCanAutoApproveAsync(int targetUserId, bool canAutoApprove, short reasonId, string reason) => throw new NotImplementedException();
    }
}
