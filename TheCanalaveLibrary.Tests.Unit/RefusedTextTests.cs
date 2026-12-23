using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A SharedUI editor stays as it was typed until its save has been accepted: one closed or emptied before the answer, or
/// after it whatever it was, throws the text away when the save is refused. That was fixed for the rename of a saved tag
/// selection while a vouch's note still went (2026-12-23). The scan reads text: it sees a method that closes what holds an
/// editor or a field, or empties a bound field, above its write or below a call to a method of the component that catches
/// the write's refusal and answers nothing. It does not see an editor in a <c>ConfirmDialog</c> left to close itself, one
/// its host closes, one filled again from its parameters, nor a text set back in the <c>catch</c>. Tier: Unit.
/// </summary>
public class RefusedTextTests
{
    // Methods the scan finds and accepts, each with why.
    private static readonly Dictionary<string, string> Accepted = new()
    {
        ["FanonAxisPage.razor NotifyNewAsync"] = "its button shows once the group is linked, and the panel it closes is that link's",
    };

    [Fact]
    public void NoEditorIsClosedBeforeItsSaveIsAccepted() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => MethodsLosingText(f.Text).Select(method => $"{f.Name} {method}"))
            .Should().BeEquivalentTo(Accepted.Keys, "a refused save leaves what was typed for it");

    [Theory]
    [InlineData("_open = false; await Things.SaveAsync(1);", true)]
    [InlineData("_id = null; await Things.SaveAsync(1);", true)]
    [InlineData("_text = \"\"; await Things.SaveAsync(1);", true)]
    [InlineData("await UpdateAsync(1); _open = false;", true)]
    [InlineData("await Things.SaveAsync(1); _open = false;", false)]
    [InlineData("if (await UpdateAsync(1)) _open = false;", false)]
    [InlineData("_confirming = false; await Things.SaveAsync(1);", false)]
    [InlineData("_open = false; await Things.GetAllAsync();", false)]
    public void TheScanSeesALostText(string body, bool found) =>
        MethodsLosingText($$"""
            @inject IThings Things
            @if (_id is not null)
            {
                <EditorView @ref="_editor" />
            }
            <input @bind="_text" />
            <ConfirmDialog IsOpen="_confirming" OnConfirm="Handle" />
            <ConfirmDialog IsOpen="_open" IsOpenChanged="@(open => _open = open)">
                <EditorView @ref="_editor" />
            </ConfirmDialog>
            @code {
                private async Task Handle()
                {
                    {{body}}
                }

                private async Task UpdateAsync(int id)
                {
                    try { await Things.SaveAsync(id); }
                    catch (Exception ex) { Show(ex); }
                }
            }
            """).Any().Should().Be(found);

    private static IEnumerable<string> MethodsLosingText(string source)
    {
        (string markup, string services, List<(string Name, string Body)> methods) = UncaughtRefusalTests.Component(source);
        markup = Regex.Replace(markup, @"(?s)@\*.*?\*@", "");
        const string editor = @"<(?:EditorView|input|textarea|Input\w+|\w+(?:Composer|Editor|EditorForm))\b";

        // What opens a dialog or a block that holds an editor, and what a field is bound to.
        IEnumerable<string> opening = Regex.Matches(markup, @"(?s)<(Modal|ConfirmDialog)\s(?:(?!<\1\s).)*?</\1>")
            .Where(d => Regex.IsMatch(d.Value, editor)).Select(d => Regex.Match(d.Value, @"IsOpen=""([^""]*)""").Groups[1].Value)
            .Concat(Regex.Matches(markup, @"\bif \((.*)\)\s*\{")
                .Where(b => Regex.IsMatch(markup[b.Index..UncaughtRefusalTests.BlockEnd(markup, b.Index + b.Length - 1)], editor))
                .Select(b => b.Groups[1].Value))
            .SelectMany(condition => Regex.Matches(condition, @"\b_\w+").Select(f => f.Value));
        IEnumerable<string> bound = Regex.Matches(markup, @"@bind(?:-Value)?=""@?(_\w+)").Select(m => m.Groups[1].Value);
        Regex closes = new($@"\b(?:{string.Join('|', opening.Concat(bound).Append("(?!)"))}) = (?:null|false|""""|string\.Empty)");

        Regex write = new($@"\b(?:{services})\.(?!Get|Search|Find|Invoke)\w+Async\(");
        HashSet<string> catching = UncaughtRefusalTests.Catching(methods.FindAll(m => write.IsMatch(m.Body)));
        Regex answersNothing = new($@"(?m)(?:^|[;{{}}])\s*await (?:{string.Join('|', catching.Append("(?!)"))})\(");
        return methods.Where(m =>
                write.Match(m.Body) is { Success: true } sent && closes.IsMatch(m.Body[..sent.Index])
                || answersNothing.Match(m.Body) is { Success: true } saved && closes.IsMatch(m.Body, saved.Index))
            .Select(m => m.Name);
    }
}
