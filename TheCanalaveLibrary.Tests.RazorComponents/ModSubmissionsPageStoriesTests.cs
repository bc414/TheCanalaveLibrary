using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="ModSubmissionsPage"/>'s Stories tab after WU-StoryLifecycle (owner rulings):
/// the "submitted" date is the nullable <c>SubmittedDate</c>, and a guard refusal from approve or
/// reject (<see cref="ModerationValidationException"/> — e.g. another moderator or an author
/// withdraw got there first) shows its message AND reloads the queue so a handled row disappears —
/// and a reload that itself fails stays inside the handler (message kept, never stuck on
/// "Loading…"), because it runs from a catch block. The guards themselves are Integration-covered
/// (<c>ModerationServiceTests</c>).
/// Tier: RazorComponents (bUnit).
/// </summary>
public class ModSubmissionsPageStoriesTests : BunitContext
{
    private readonly ScriptedModerationWriteService _moderation = new();

    public ModSubmissionsPageStoriesTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose; // SaveHold calls the browser
        Services.AddSingleton<IModerationWriteService>(_moderation);
        Services.AddSingleton<IExternalVerificationWriteService>(new EmptyExternalVerificationWriteService());
    }

    private static StorySubmissionQueueItemDto Row(int storyId, DateTime? submitted) =>
        new(storyId, $"Pending {storyId}", "SomeAuthor", Rating.E, submitted, StoryStatusEnum.InProgress, false);

    [Fact]
    public void SubmittedDate_RendersTheDate_OrADashWhenNull()
    {
        _moderation.Queue = [Row(1, new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc)), Row(2, null)];

        IRenderedComponent<ModSubmissionsPage> cut = Render<ModSubmissionsPage>();

        cut.Markup.Should().Contain("submitted 2026-09-01");
        cut.Markup.Should().Contain("submitted —");
    }

    [Fact]
    public async Task Approve_AlreadyHandled_ShowsMessage_AndReloadsTheQueue()
    {
        _moderation.Queue = [Row(1, DateTime.UtcNow)];
        _moderation.ApproveBehavior = () =>
        {
            _moderation.Queue = []; // another moderator approved it meanwhile
            throw new ModerationValidationException(["This submission was already handled."]);
        };

        IRenderedComponent<ModSubmissionsPage> cut = Render<ModSubmissionsPage>();
        await cut.FindButton("Approve").ClickAsync(new());

        cut.Markup.Should().Contain("This submission was already handled.");
        cut.Markup.Should().Contain("No pending submissions.", "the queue reloads, so the handled row is gone");
    }

    [Fact]
    public async Task Approve_LiveAuthorRefusal_ShowsMessage_RowStays()
    {
        _moderation.Queue = [Row(1, DateTime.UtcNow)];
        _moderation.ApproveBehavior = () => throw new ModerationValidationException(
            ["This story's author is banned or suspended, so it can't be approved — reject it instead."]);

        IRenderedComponent<ModSubmissionsPage> cut = Render<ModSubmissionsPage>();
        await cut.FindButton("Approve").ClickAsync(new());

        cut.Markup.Should().Contain("reject it instead");
        cut.Markup.Should().Contain("Pending 1", "the row is still pending — the moderator can reject it");
    }

    [Fact]
    public async Task Reject_AlreadyHandled_ShowsMessage_AndReloadsTheQueue()
    {
        _moderation.Queue = [Row(1, DateTime.UtcNow)];
        _moderation.RejectBehavior = () =>
        {
            _moderation.Queue = [];
            throw new ModerationValidationException(["This submission was already handled."]);
        };

        IRenderedComponent<ModSubmissionsPage> cut = Render<ModSubmissionsPage>();
        await cut.FindButton("Reject").ClickAsync(new());
        cut.Find("textarea").Change("Spam.");
        await cut.FindButton("Confirm reject").ClickAsync(new());

        cut.Markup.Should().Contain("This submission was already handled.");
        cut.Markup.Should().Contain("No pending submissions.");
    }

    private static readonly DateTime First = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Second = new(2026, 9, 2, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASubmissionMadeAnewSince_IsRefused_AndShownAsItIsNow_ForTheNextDecision(bool reject)
    {
        async Task DecideAsync(IRenderedComponent<ModSubmissionsPage> page)
        {
            await page.FindButton(reject ? "Reject" : "Approve").ClickAsync(new());
            if (!reject) return;
            page.Find("textarea").Change("Spam.");
            await page.FindButton("Confirm reject").ClickAsync(new());
        }
        _moderation.Queue = [Row(1, First)];
        IRenderedComponent<ModSubmissionsPage> cut = Render<ModSubmissionsPage>();
        _moderation.ApproveBehavior = _moderation.RejectBehavior = () =>
        {
            _moderation.Queue = [Row(1, Second)];
            throw new ModerationValidationException(["Submitted again."]);
        };

        await DecideAsync(cut);

        cut.Markup.Should().Contain("Submitted again.").And.Contain("submitted 2026-09-02");
        cut.FindAll("#reject-reason-1").Should().BeEmpty("the reason was typed about the earlier submission");
        if (reject) cut.Markup.Should().Contain("Spam.", "it is given back");

        _moderation.ApproveBehavior = _moderation.RejectBehavior = () => { };
        await DecideAsync(cut);

        _moderation.Decided.Should().Equal(First, Second);
    }

    [Theory]
    [InlineData(true)]  // by the refused approval of its own row
    [InlineData(false)] // by the approval of another
    public async Task AReasonTypedAboutASubmissionSinceMadeAnew_IsGivenBack(bool ownRow)
    {
        _moderation.Queue = [Row(1, First), Row(2, First)];
        IRenderedComponent<ModSubmissionsPage> cut = Render<ModSubmissionsPage>();
        await cut.FindButton("Reject").ClickAsync(new());
        cut.Find("textarea").Change("Spam.");
        _moderation.Queue = [Row(1, Second), Row(2, First)];
        if (ownRow) _moderation.ApproveBehavior = () => throw new ModerationValidationException(["Submitted again."]);

        await cut.FindAll("button").Where(b => b.TextContent.Trim() == "Approve").ElementAt(ownRow ? 0 : 1).ClickAsync(new());

        cut.FindAll("#reject-reason-1").Should().BeEmpty("the reason was typed about the earlier submission, so confirmed there it could only be refused");
        cut.Markup.Should().Contain("\"Pending 1\" is no longer waiting here, or has changed.").And.Contain("Spam.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASubmissionItsAuthorDeleted_ShowsTheMessage_AndLeavesTheQueue(bool reject)
    {
        _moderation.Queue = [Row(1, DateTime.UtcNow)];
        IRenderedComponent<ModSubmissionsPage> cut = Render<ModSubmissionsPage>();
        _moderation.Queue = [];
        _moderation.ApproveBehavior = _moderation.RejectBehavior = () => throw new KeyNotFoundException();

        await cut.FindButton(reject ? "Reject" : "Approve").ClickAsync(new());
        if (reject)
        {
            cut.Find("textarea").Change("Spam.");
            await cut.FindButton("Confirm reject").ClickAsync(new());
        }

        cut.Markup.Should().Contain(ExceptionPresenter.NotFoundMessage).And.Contain("No pending submissions.");
    }

    [Fact]
    public async Task Approve_Refusal_ThenTheReloadFails_KeepsTheMessage_AndTheQueue()
    {
        _moderation.Queue = [Row(1, DateTime.UtcNow)];
        IRenderedComponent<ModSubmissionsPage> cut = Render<ModSubmissionsPage>();
        _moderation.ApproveBehavior = () => throw new ModerationValidationException(["This submission was already handled."]);
        _moderation.LoadBehavior = () => throw new HttpRequestException("Network down.");

        // Before the fix this reload ran unguarded inside the catch: the exception escaped the event
        // handler (this await would throw) and the queue was stranded on "Loading…".
        await cut.FindButton("Approve").ClickAsync(new());

        cut.Markup.Should().Contain("This submission was already handled.");
        cut.Markup.Should().NotContain("Loading", "a failed reload must reset the loading state");
        cut.Markup.Should().Contain("Pending 1", "the stale queue stays on screen");
    }

    [Fact]
    public async Task Reject_Refusal_ThenTheReloadFails_KeepsTheMessage_AndTheQueue()
    {
        _moderation.Queue = [Row(1, DateTime.UtcNow)];
        IRenderedComponent<ModSubmissionsPage> cut = Render<ModSubmissionsPage>();
        _moderation.RejectBehavior = () => throw new ModerationValidationException(["This submission was already handled."]);
        _moderation.LoadBehavior = () => throw new HttpRequestException("Network down.");

        await cut.FindButton("Reject").ClickAsync(new());
        cut.Find("textarea").Change("Spam.");
        await cut.FindButton("Confirm reject").ClickAsync(new());

        cut.Markup.Should().Contain("This submission was already handled.");
        cut.Markup.Should().NotContain("Loading");
        cut.Markup.Should().Contain("Pending 1");
    }

    [Fact]
    public async Task Reject_AnExpiredSession_ThenAnEmptyReason_OffersNoStaleSignIn()
    {
        // The flag travels with the message (the WU-ErrorHandling2 follow-up, WU-TrackerFixes).
        _moderation.Queue = [Row(1, DateTime.UtcNow)];
        _moderation.RejectBehavior = () => throw new SessionExpiredException();

        IRenderedComponent<ModSubmissionsPage> cut = Render<ModSubmissionsPage>();
        await cut.FindButton("Reject").ClickAsync(new());
        cut.Find("textarea").Change("Spam.");
        await cut.FindButton("Confirm reject").ClickAsync(new());
        cut.SignInLinks().Should().Be(1);

        cut.Find("textarea").Change("");
        await cut.FindButton("Confirm reject").ClickAsync(new());

        cut.Markup.Should().Contain("A rejection reason is required.");
        cut.SignInLinks().Should().Be(0);
    }

    [Fact]
    public async Task OpeningAnotherRowsReject_ClearsTheEarlierRefusal()
    {
        _moderation.Queue = [Row(1, DateTime.UtcNow), Row(2, DateTime.UtcNow)];
        _moderation.ApproveBehavior = () =>
        {
            _moderation.Queue = [Row(2, DateTime.UtcNow)];
            throw new ModerationValidationException(["This submission was already handled."]);
        };

        IRenderedComponent<ModSubmissionsPage> cut = Render<ModSubmissionsPage>();
        await cut.FindButton("Approve").ClickAsync(new());
        cut.Markup.Should().Contain("This submission was already handled.");

        await cut.FindButton("Reject").ClickAsync(new());

        cut.FindAll("textarea").Should().ContainSingle("row 2's reject panel is open");
        cut.Markup.Should().NotContain("already handled", "beside row 2's panel it would read as if row 2 was handled");
    }

    [Fact]
    public async Task ApprovingAnotherRow_LeavesNoEarlierRefusalInTheOpenRejectPanel()
    {
        _moderation.Queue = [Row(1, DateTime.UtcNow), Row(2, DateTime.UtcNow)];
        _moderation.RejectBehavior = () => throw new SessionExpiredException();
        IRenderedComponent<ModSubmissionsPage> cut = Render<ModSubmissionsPage>();
        await cut.FindButton("Reject").ClickAsync(new());
        cut.Find("textarea").Change("Spam.");
        await cut.FindButton("Confirm reject").ClickAsync(new());
        cut.FindAll("[role=alert]").Should().ContainSingle();

        await cut.FindAll("button").Last(b => b.TextContent.Trim() == "Approve").ClickAsync(new());

        cut.FindAll("[role=alert]").Should().BeEmpty();
        cut.Find("textarea").GetAttribute("value").Should().Be("Spam.", "the panel stays open on its own row");
    }

    [Fact]
    public async Task Reject_Cancel_ClosesThePanel_AndItReopensEmpty()
    {
        _moderation.Queue = [Row(1, DateTime.UtcNow)];

        IRenderedComponent<ModSubmissionsPage> cut = Render<ModSubmissionsPage>();
        await cut.FindButton("Reject").ClickAsync(new());
        await cut.FindButton("Confirm reject").ClickAsync(new());
        cut.Find("textarea").Change("Spam.");
        await cut.FindButton("Cancel").ClickAsync(new());

        cut.FindAll("textarea").Should().BeEmpty("Cancel closes the panel");

        await cut.FindButton("Reject").ClickAsync(new());

        cut.Markup.Should().NotContain("Spam.", "the reopened panel starts with no reason");
        cut.Markup.Should().NotContain("A rejection reason is required.", "nor the earlier error");
    }

    [Fact]
    public async Task TheRejectReason_IsBoundedByItsColumn()
    {
        // A refusal closes the panel, so a reason the server would refuse for its length must not be typeable.
        _moderation.Queue = [Row(1, DateTime.UtcNow)];
        IRenderedComponent<ModSubmissionsPage> cut = Render<ModSubmissionsPage>();

        await cut.FindButton("Reject").ClickAsync(new());

        cut.Find("textarea").GetAttribute("maxlength").Should().Be($"{ModerationConstants.MaxReasonLength}");
    }

    // ── Fakes ─────────────────────────────────────────────────────────────────────

    private sealed class ScriptedModerationWriteService : IModerationWriteService
    {
        public StorySubmissionQueueItemDto[] Queue { get; set; } = [];
        public Action ApproveBehavior { get; set; } = () => { };
        public Action RejectBehavior { get; set; } = () => { };
        public Action LoadBehavior { get; set; } = () => { };

        public Task<StorySubmissionQueueItemDto[]> GetPendingSubmissionsAsync()
        {
            LoadBehavior();
            return Task.FromResult(Queue);
        }

        public List<DateTime?> Decided { get; } = [];

        public Task ApproveStoryAsync(int storyId, DateTime? submittedShown)
        {
            Decided.Add(submittedShown);
            ApproveBehavior();
            return Task.CompletedTask;
        }

        public Task RejectStoryAsync(int storyId, string reason, DateTime? submittedShown)
        {
            Decided.Add(submittedShown);
            RejectBehavior();
            return Task.CompletedTask;
        }

        public Task<ReportQueueItemDto[]> GetReportQueueAsync(bool includeResolved = false) => throw new NotImplementedException();
        public Task<UserModerationHistoryDto?> GetUserModerationHistoryAsync(int userId) => throw new NotImplementedException();
        public Task ClaimReportAsync(long reportId) => throw new NotImplementedException();
        public Task ResolveNoActionAsync(long reportId, string? actionNotes) => throw new NotImplementedException();
        public Task ResolveWithRemovalAsync(long reportId, string removalReason, bool hardDelete = false) => throw new NotImplementedException();
        public Task ApplyAccountActionAsync(long reportId, ModeratorActionType action, string reason, AccountStatusDto shown, DateTime? suspendedUntilUtc = null) => throw new NotImplementedException();
        public Task ApplyAccountActionToUserAsync(int targetUserId, short reasonId, ModeratorActionType action, string reason, AccountStatusDto shown, DateTime? suspendedUntilUtc = null) => throw new NotImplementedException();
        public Task SetCanAutoApproveAsync(int targetUserId, bool canAutoApprove, short reasonId, string reason) => throw new NotImplementedException();
        public Task ReinstateUserAsync(int targetUserId, string reason, AccountStatusDto shown) => throw new NotImplementedException();
        public Task AssignGroupAdminAsync(int groupId, int targetUserId, string notes) => throw new NotImplementedException();
    }
}
