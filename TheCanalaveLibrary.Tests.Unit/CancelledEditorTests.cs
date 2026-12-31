using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A SharedUI editor's Cancel takes the message of its refused save away: left, the page goes on refusing a text that has
/// been given up. The poll editors, the moderators' panels and the compose dialog did so while the comments, the
/// recommendations, a chapter's import and four more kept it (2026-12-23). The scan reads text: it sees a component that
/// shows messages, and what a button named Cancel or a child's <c>OnCancel</c> runs in it, and asks for a clear of a
/// message there. It sees neither which message is cleared, which the RazorComponents tier's <c>CancelledEditorTests</c>
/// holds for each, nor an editor closed by another word. A <c>ConfirmDialog</c> is left out: it closes itself once what it
/// confirms has been answered, accepted or refused, so no Cancel is left for its refusal. One that its host keeps open with
/// the refusal, as for a note typed in it, the scan does not see. Tier: Unit.
/// </summary>
public class CancelledEditorTests
{
    // Each shows its message only inside what Cancel closes, and opens without it.
    private static readonly string[] InsideOnly =
        ["AccountActionPanel.razor", "FanonAxisPage.razor", "RejectReasonPanel.razor", "ReportDialog.razor", "SavedTagSelectionSaveDialogInner.razor"];

    [Fact]
    public void EveryCancelTakesItsEditorsMessageAway() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .Where(f => CancelsKeepingAMessage(f.Text).Any()).Select(f => f.Name)
            .Should().BeEquivalentTo(InsideOnly, "what was refused has been given up");

    [Theory]
    [InlineData("<button @onclick=\"() => _editing = false\">Cancel</button>", true)]
    [InlineData("<button @onclick=\"Close\">\n    Cancel\n</button>", true)]
    [InlineData("<button @onclick=\"Close\" class=\"a\">@(_editing ? \"Cancel\" : \"Add\")</button>", true)]
    [InlineData("<Editor OnCancel=\"Close\" />", true)]
    [InlineData("<Editor OnEditCancel=\"@Close\" />", true)]
    [InlineData("<button @onclick=\"CloseAndClear\">Cancel</button>", false)]
    [InlineData("<button @onclick=\"() => CloseAndClear()\">Cancel</button>", false)]
    [InlineData("<button @onclick=\"() => _error = null\">Cancel</button>", false)]
    [InlineData("<button @onclick=\"() => OnCancel.InvokeAsync()\">Cancel</button>", false)]
    [InlineData("<ConfirmDialog IsOpen=\"_editing\" OnConfirm=\"Save\"\n    OnCancel=\"Close\">", false)]
    [InlineData("<button @onclick=\"Close\">Close</button>", false)]
    public void TheScanSeesAMessageCancelKeeps(string markup, bool found) =>
        CancelsKeepingAMessage($$"""
            @inject IThings Things
            <ErrorAlert Message="@_error" />
            {{markup}}
            @code {
                private void Close()
                {
                    _editing = false;
                }

                private void CloseAndClear()
                {
                    Close();
                    ClearErrors();
                }

                private void ClearErrors() => (_error, _errorIsSessionExpired) = (null, false);
            }
            """).Any().Should().Be(found);

    /// <summary>What a component's Cancels run that clears no message.</summary>
    private static IEnumerable<string> CancelsKeepingAMessage(string source)
    {
        // A component that injects nothing has no methods to Component, and may still show what its host was refused.
        (_, _, List<(string Name, string Body)> methods) = UncaughtRefusalTests.Component("@inject INothing Nothing\n" + source);
        // The code block too: a tree's rows are drawn there.
        string markup = Regex.Replace(UncaughtRefusalTests.WithoutComments(source), @"(?s)@\*.*?\*@|<ConfirmDialog\b(?:[^>""]|""[^""]*"")*>", "");
        if (!markup.Contains("<ErrorAlert ") && !markup.Contains(".ShowServerError(")) return [];

        Regex clear = StaleRowRefusalTests.Reaching([.. methods.Where(m => m.Body.Contains($"{m.Name}("))],
            @"\b\w*(?:rror|essage)s?(?:\s*=\s*(?:null|\[\])|, \w+\)\s*=\s*\((?:null|\[\])|\.Clear\()|\bClearServerErrors\(");
        IEnumerable<string> buttons = Regex.Matches(markup, @"(?s)<button\b(?:[^>""]|""[^""]*"")*>(?:(?!</button>).)*\bCancel\b.*?</button>")
            .Select(b => Regex.Match(b.Value, @"@onclick=""([^""]*)""").Groups[1].Value);
        IEnumerable<string> children = Regex.Matches(markup, @"\bOn\w*Cancel=""@?([^""]*)""").Select(c => c.Groups[1].Value);
        return buttons.Concat(children)
            // One handed on is the host's to answer.
            .Where(run => !Regex.IsMatch(run, @"\bOn\w*Cancel\b") && !Regex.IsMatch(BodyOf(run), @"\bOn\w*Cancel\b"))
            .Where(run => !clear.IsMatch(run));

        string BodyOf(string run) => methods.FirstOrDefault(m => m.Name == run).Body ?? "";
    }
}
