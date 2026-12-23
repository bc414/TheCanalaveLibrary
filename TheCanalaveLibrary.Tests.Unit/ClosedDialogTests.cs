using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A SharedUI dialog that saves has somewhere to say a refusal that comes once it is closed: a <c>NoticeDialog</c> beside
/// it, or, where its host saves and passes it a <c>Busy</c>, no way to be closed while that is set. The saved tag
/// selections, the tag editor, the report dialog and the compose dialog each put such a refusal in the closed dialog or in
/// the log alone, after the report queue had been corrected (2026-12-23). The scan reads text: it sees a component that
/// draws a <c>Modal</c>. It does not see a panel drawn in the page, a dialog whose host saves without passing it a
/// <c>Busy</c>, nor whether the notice is shown, which the RazorComponents tier's <c>ClosedDialogTests</c> holds for each.
/// Tier: Unit.
/// </summary>
public class ClosedDialogTests
{
    [Fact]
    public void EveryDialogThatSavesCanSayARefusalOnceItIsClosed() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .Where(f => LosesALateRefusal(f.Text)).Select(f => f.Name)
            .Should().BeEmpty("what was not saved is told, whatever was closed meanwhile");

    [Theory]
    [InlineData("<Modal IsOpen=\"_open\"></Modal>", "await Things.CreateAsync(1);", true)]
    [InlineData("<Modal IsOpen=\"_open\"></Modal> @* no <NoticeDialog /> yet *@", "await Things.CreateAsync(1);", true)]
    [InlineData("<Modal IsOpen=\"_open\"></Modal> <NoticeDialog @ref=\"_notice\" />", "await Things.CreateAsync(1);", false)]
    [InlineData("<Modal IsOpen=\"_open\"></Modal>", "await Things.GetAllAsync();", false)]
    [InlineData("<ConfirmDialog IsOpen=\"_open\" />", "await Things.DeleteAsync(1);", false)]
    [InlineData("<Modal IsOpen=\"IsOpen\"></Modal>", "await OnCancel.InvokeAsync(); } [Parameter] public bool Busy { get; set;", true)]
    [InlineData("<Modal IsOpen=\"IsOpen\"></Modal>", "if (!Busy) await OnCancel.InvokeAsync(); } [Parameter] public bool Busy { get; set;", false)]
    public void TheScanSeesADialogThatLosesARefusal(string markup, string body, bool found) =>
        LosesALateRefusal($$"""
            @inject IThings Things
            {{markup}}
            @code {
                private async Task Handle()
                {
                    {{body}}
                }
            }
            """).Should().Be(found);

    private static bool LosesALateRefusal(string source)
    {
        // A dialog its host saves for injects nothing, and Component reads the methods of none that does not.
        (string markup, string services, List<(string Name, string Body)> methods) = UncaughtRefusalTests.Component("@inject INothing Nothing\n" + source);
        markup = Regex.Replace(markup, @"(?s)@\*.*?\*@", "");
        if (!markup.Contains("<Modal ") || markup.Contains("<NoticeDialog ")) return false;

        Match busy = Regex.Match(source, @"\[Parameter\] public bool (\w*Busy)\b");
        return methods.Any(m => Regex.IsMatch(m.Body, $@"\b(?:{services})\.(?!Get|Search|Find|Invoke)\w+Async\("))
            || busy.Success && methods.Any(m => Regex.Match(m.Body, @"\bOnCancel\.InvokeAsync\(") is { Success: true } cancel
                && !Regex.IsMatch(m.Body[..cancel.Index], $@"\b{busy.Groups[1].Value}\b"));
    }
}
