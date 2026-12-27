using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="ReportDialog"/>'s refusal surface (the WU-ErrorHandling2 follow-up, built by
/// WU-TrackerFixes 2026-10-13): a refused submission renders through <see cref="ErrorAlert"/>, which
/// offers Sign in only when the session expired, and the flag never outlives its message.
/// Tier: RazorComponents (bUnit).
/// </summary>
public class ReportDialogTests : BunitContext
{
    private readonly FakeReportSubmissionService _reports = new()
    {
        Reasons = [new ReportReasonDto(1, "Spam", null)],
    };

    public ReportDialogTests()
    {
        Services.AddScoped<IReportSubmissionService>(_ => _reports);
        JSInterop.Mode = JSRuntimeMode.Loose; // SaveHold calls the browser
    }

    private async Task<IRenderedComponent<ReportDialog>> OpenAndSubmitAsync()
    {
        IRenderedComponent<ReportDialog> cut = Render<ReportDialog>();
        await cut.InvokeAsync(() => cut.Instance.OpenAsync(ReportedEntityType.Story, 5));
        cut.Find("#report-reason").Change("1");
        await SubmitAsync(cut);
        return cut;
    }

    private static Task SubmitAsync(IRenderedComponent<ReportDialog> cut) =>
        cut.FindButton("Submit Report").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

    [Fact]
    public async Task ExpiredSession_OffersSignIn_AndALaterRefusalDropsIt()
    {
        _reports.SubmitException = new SessionExpiredException();
        IRenderedComponent<ReportDialog> cut = await OpenAndSubmitAsync();

        cut.Find("[role='alert']").TextContent.Should().Contain("session has expired");
        cut.SignInLinks().Should().Be(1);

        _reports.SubmitException = new ModerationValidationException(
            ["You've already reported this — a moderator will review your open report."]);
        await SubmitAsync(cut);

        cut.Find("[role='alert']").TextContent.Should().Contain("already reported");
        cut.SignInLinks().Should().Be(0, "the flag travels with the message, so a validation refusal offers no Sign in");
    }

    [Fact]
    public async Task Reopening_ClearsTheRefusal_AndItsFlag()
    {
        _reports.SubmitException = new SessionExpiredException();
        IRenderedComponent<ReportDialog> cut = await OpenAndSubmitAsync();

        await cut.InvokeAsync(() => cut.Instance.OpenAsync(ReportedEntityType.Comment, 9));

        cut.FindAll("[role='alert']").Should().BeEmpty();
        cut.SignInLinks().Should().Be(0);
    }
    [Fact]
    public async Task AReasonsLoadRefusal_ShowsInTheDialog_AndTheNextOpenRetries()
    {
        // A WASM tab whose cookie expired before the first open: the reasons read answers 401. It used
        // to escape OpenAsync and take down the hosting page (WU-TrackerFixes browser pass, 2026-10-13).
        _reports.ReasonsException = new SessionExpiredException();
        IRenderedComponent<ReportDialog> cut = Render<ReportDialog>();

        await cut.InvokeAsync(() => cut.Instance.OpenAsync(ReportedEntityType.Story, 5));

        cut.Find("[role='alert']").TextContent.Should().Contain("session has expired");
        cut.SignInLinks().Should().Be(1);
        cut.FindAll("#report-reason").Should().BeEmpty("there are no reasons to choose from");
        cut.FindAll("button").Select(b => b.TextContent.Trim()).Should().Contain("Close")
            .And.NotContain("Submit Report");

        // Signed in again: the next open loads the reasons, and the refusal is gone.
        _reports.ReasonsException = null;
        await cut.InvokeAsync(() => cut.Instance.OpenAsync(ReportedEntityType.Story, 5));

        cut.FindAll("[role='alert']").Should().BeEmpty();
        cut.Find("#report-reason").QuerySelectorAll("option").Should().HaveCount(2, "the placeholder and Spam");
    }

    // The first opening's read fails once the dialog is closed, or open again for something else, whose own read may have
    // brought the reasons by then.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AReasonsLoadThatFails_IsSaidOnlyInTheOpeningThatAskedForIt(bool openedAnew, bool readByThen)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ReportDialog), new Dictionary<string, object?>());
        void open(long id) => LateAnswerTests.Raise<ReportDialog>(d => d.OpenAsync(ReportedEntityType.Story, id))(cut);
        const string read = nameof(IReportSubmissionService.GetReportReasonsAsync);
        desk.HoldNext(read, new SessionExpiredException());
        open(1);
        LateAnswerTests.Raise<Modal>(m => m.IsOpenChanged.InvokeAsync(false))(cut);
        if (openedAnew) open(2);
        if (readByThen) await desk.SettleAsync();

        await desk.ReleaseAsync();

        cut.FindAll("[role='alert']").Should().BeEmpty("it is not about what is open now");
        desk.Log.Entries.Should().ContainSingle(e => e.Exception is SessionExpiredException, "no one is shown it");
        cut.FindAll("#report-reason").Should().HaveCount(openedAnew ? 1 : 0);
    }
}
