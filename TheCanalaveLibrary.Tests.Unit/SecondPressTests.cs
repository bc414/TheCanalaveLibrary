using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A SharedUI handler that sends a write takes no second press for the same thing while the first is on its way: the
/// second one's save left the first one's refusal on screen over what it had saved, and made a second list, version or
/// copy. That was fixed for the likes, then for comments, recommendations and claiming a report, while seventeen more
/// components still did it (2026-12-22). The scan reads text: it sees a method that writes, itself or through a method it
/// hands the write to, and asks that it return above the write on something it sets there. It does not see whether that is
/// told apart rightly for each thing written, whether it is reset, nor a second control that saves the same thing. The
/// RazorComponents tier's <c>SecondPressTests</c> presses twice. Tier: Unit.
/// </summary>
public class SecondPressTests
{
    // Still to be given the check: `disabled` reaches a circuit's browser a round trip after the press. A handler that
    // gets it leaves the list, and none joins it.
    private static readonly string[] StoppedByADisabledButtonAtMost =
    [
        "GroupAdminRescuePanel.razor AssignAsync",
        "ModSubmissionsPage.razor ApproveAsync",
        "ModSubmissionsPage.razor ConfirmRejectAsync",
        "ModSubmissionsPage.razor ApproveAccountAsync",
        "ModSubmissionsPage.razor ConfirmRejectAccountAsync",
        "ModSubmissionsPage.razor ApproveLinkAsync",
        "ModSubmissionsPage.razor ConfirmRejectLinkAsync",
        "SettingsPage.razor HandleRemoveRevealAsync",
        "SettingsPage.razor HandleSaveProfileAsync",
        "SettingsPage.razor HandlePictureSelectedAsync",
        "SettingsPage.razor HandleSaveReaderAsync",
        "SettingsPage.razor HandleSavePrivacyAsync",
        "SettingsPage.razor HandleSaveAuthorAsync",
        "SettingsPage.razor HandleSaveAppearanceAsync",
        "SettingsPage.razor HandleSaveBadgesAsync",
        "SettingsPage.razor HandleSubmitExternalAccountAsync",
        "SettingsPage.razor HandleToggleDiscoveryFilterAsync",
        "MyAcknowledgmentsPage.razor HandleRequestAsync",
        "MyAcknowledgmentsPage.razor HandleAcceptAsync",
        "MyAcknowledgmentsPage.razor HandleDeclineAsync",
        "MyAcknowledgmentsPage.razor HandleRevokeAsync",
        "MyStoryLineagesPage.razor HandleRequestAsync",
        "MyStoryLineagesPage.razor HandleApproveAsync",
        "MyStoryLineagesPage.razor HandleRejectAsync",
        "MyStoryLineagesPage.razor HandleRemoveAsync",
    ];

    private static readonly Dictionary<string, string> NeedingNoCheck = new()
    {
        ["ChapterReadingPage.razor OnScrollProgress"] = "no press: the page's script reports how far it was read",
        ["StoryPage.razor OnViewPing"] = "no press: the page's script reports a view",
        ["UserActivityTracker.razor RecordIfAuthenticated"] = "no press: a visit's own signal",
        ["SettingsPage.razor OnInitializedAsync"] = "no press: the page's own load",
        ["MessagesPage.razor LoadThreadAsync"] = "no press: opening a conversation marks it read on the way",
        ["ChapterFileImport.razor HandleFileSelected"] = "stores nothing: it reads the picked file",
        ["StoryChapterImport.razor HandleFilesSelected"] = "stores nothing: it reads the picked files",
        ["StoryChapterImport.razor HandleDocumentSelected"] = "stores nothing: it reads the picked file",
        ["StoryChapterImport.razor HandleEpubSelected"] = "stores nothing: it reads the picked file",
        ["StoryChapterImport.razor HandleStrategyChanged"] = "stores nothing: it splits the read text again",
        ["StoryEditorPage.razor UploadCoverAsync"] = "both of its callers return while another write of the page runs",
        ["StoryEditorPage.razor HandleRemoveCoverAsync"] = "it returns while another write of the page runs, which RunCoverChangeAsync marks",
        ["NotificationSettingsPage.razor HandleToggleAsync"] = "it queues each change, and an accepted one takes its box's refusal away",
        ["UserStoryInteractionPanel.razor FlushAsync"] = "one flush at a time, and an accepted one takes the refusal away",
    };

    [Fact]
    public void EveryHandlerThatWritesTakesNoSecondPress() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => HandlersTakingASecondPress(f.Text).Select(handler => $"{f.Name} {handler}"))
            .Should().BeEquivalentTo([.. StoppedByADisabledButtonAtMost, .. NeedingNoCheck.Keys],
                "a press is answered before the same one is taken again");

    [Theory]
    [InlineData("await Things.LikeAsync(1);", true)]
    [InlineData("_busy = true; await Things.LikeAsync(1); _busy = false;", true)]
    [InlineData("if (_busy) return; await Things.LikeAsync(1);", true)]
    [InlineData("if (_thing is null) return; _busy = true; await Things.LikeAsync(1);", true)]
    [InlineData("await Things.LikeAsync(1); if (_busy) return; _busy = true;", true)]
    [InlineData("if (_reason is null) { _error = \"A reason is required.\"; return; } await Things.LikeAsync(1);", true)]
    [InlineData("if (_busy) return; _busy = true; await Things.LikeAsync(1);", false)]
    [InlineData("if (_thing is not { } thing || _busy) { _dragged = null; return; } _busy  = true; await Things.LikeAsync(1);", false)]
    [InlineData("if (Blocked) return; _busy = true; await Things.LikeAsync(1);", false)]
    [InlineData("if (_viewModel.IsLoading) return; _viewModel.IsLoading = true; await Things.LikeAsync(1);", false)]
    [InlineData("if (_viewModel.IsNew) return; _viewModel.IsLoading = true; await Things.LikeAsync(1);", true)]
    [InlineData("if (!_inFlight.Add(1)) return; await Things.LikeAsync(1);", false)]
    [InlineData("if (_new) { if (!_inFlight.Add(1)) return; await Things.LikeAsync(1); }", false)]
    [InlineData("if (_inFlight.Count > 0) return; _inFlight.Add(1); await Things.LikeAsync(1);", false)]
    [InlineData("if (_thing is not { } thing) return; _thing = null; await Things.LikeAsync(1);", false)]
    [InlineData("await RunAsync(\"Liking\", async () => { await Things.LikeAsync(1); });", false)]
    [InlineData("await RunAsync(\"Liking\", Task.Yield); await Things.LikeAsync(1);", true)]
    [InlineData("await Things.GetAllAsync();", false)]
    public void TheScanSeesASecondPressTaken(string body, bool found) =>
        HandlersTakingASecondPress($$"""
            @inject IThings Things
            <button @onclick="Handle">Go</button>
            @code {
                private bool Blocked => _busy || _thing is null;

                private async Task Handle()
                {
                    {{body}}
                }

                private async Task RunAsync(string operation, Func<Task> action)
                {
                    if (_busy) return;
                    _busy = true;
                    await action();
                }
            }
            """).Any().Should().Be(found);

    [Theory]
    [InlineData("<ConfirmDialog IsOpen=\"_open\" IsOpenChanged=\"open => _open = open\" OnConfirm=\"Handle\" />", false)]
    [InlineData("<ConfirmDialog IsOpen=\"_open\" OnConfirm=\"Other\" /> <AccountActionPanel OnConfirm=\"Handle\" />", true)]
    [InlineData("<button @onclick=\"Handle\">Go</button> <ConfirmDialog IsOpen=\"_open\" OnConfirm=\"Handle\" />", true)]
    public void TheScanLeavesAPressToAConfirmDialog(string markup, bool found) =>
        HandlersTakingASecondPress($$"""
            @inject IThings Things
            {{markup}}
            @code {
                private async Task Handle() => await Things.DeleteAsync(1);
            }
            """).Any().Should().Be(found);

    /// <summary>The methods of a component that write with nothing above the write that they return on and set, nor in a
    /// method they hand the write to. A <c>ConfirmDialog</c> takes one press for its host, as its own tests hold, so a method
    /// that nothing but the dialog names is left out.</summary>
    private static IEnumerable<string> HandlersTakingASecondPress(string source)
    {
        (string markup, string services, List<(string Name, string Body)> methods) = UncaughtRefusalTests.Component(source);
        Regex write = new($@"\b(?:{services})\.(?!Get|Search|Find|Invoke)\w+Async\(");
        List<string> checking = [.. methods.Where(m => ReturnsOnWhatItSets(m.Body)).Select(m => m.Name)];

        foreach ((string name, string body) in methods)
            if (write.Match(body) is { Success: true } call && body[..call.Index] is var above
                && !ReturnsOnWhatItSets(above) && !checking.Any(m => m != name && Regex.IsMatch(above, $@"\b{m}\([^;]*$"))
                && !(Regex.IsMatch(markup, $@"(?s)<ConfirmDialog\b(?:(?!/>).)*?\bOnConfirm=""{name}""") && Regex.Count(source, $@"\b{name}\b") == 2))
                yield return name;

        // A field its own condition reads, or a property there does.
        bool ReturnsOnWhatItSets(string text) => Regex.Matches(text, @"\bif \(([^;]*?)\)\s*(?:\{(?:(?!\bif\b)[^{}])*)?return;")
            .Select(returns => returns.Groups[1].Value)
            .Select(condition => condition + string.Concat(methods.Where(m => Regex.IsMatch(condition, $@"\b{m.Name}\b")).Select(m => m.Body)))
            .SelectMany(condition => Regex.Matches(condition, @"\b_\w+(?:\.IsLoading)?"))
            .Any(field => Regex.IsMatch(text, $@"\b{Regex.Escape(field.Value)}(?:\s*= |\.Add\()"));
    }
}
