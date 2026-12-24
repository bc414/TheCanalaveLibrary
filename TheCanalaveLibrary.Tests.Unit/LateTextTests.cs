using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A SharedUI handler that asks the browser for an editor's text knows before it asks what the text is for: on a circuit
/// it comes a round trip later, when the page may show something else. A page's address read only then had the edit of a
/// post stored as a new one and a story's saved over another (2026-12-24), after the pages that ask for no text had been
/// corrected (2026-12-22); and a chapter whose three texts were asked for one after another was lost with its editors, once
/// its page was left (2026-12-24). The scan reads text: it sees a method that awaits what an editor or a form holds, and
/// asks that from there on it read no parameter of its component and no other text. It sees neither a parameter read inside
/// a string or by a property, nor a handler to which a child hands the text; the RazorComponents tier's <c>LateTextTests</c>
/// holds those that have been wrong. Tier: Unit.
/// </summary>
public class LateTextTests
{
    [Fact]
    public void NoHandlerAsksWhatATextIsForOnceItHasCome() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => HandlersAskingLate(f.Text).Select(handler => $"{f.Name} {handler}"))
            .Should().Equal(["VouchButton.razor HandleSubmitVouch"], "the button is one member's, and goes with that member's profile");

    [Theory]
    [InlineData("string text = await _form.GetTextAsync(); await Things.SaveAsync(ThingId, text);", true)]
    [InlineData("string text = _form is not null ? await _form.GetTextAsync() : \"\"; await Things.SaveAsync(new Thing { ThingId = ThingId, Text = text });", true)]
    [InlineData("if (await _editor.TryGetHtmlAsync() is not { } html) return; if (ThingId.HasValue) await Things.SaveAsync(1, html);", true)]
    [InlineData("string text = await _form.GetTextAsync(); string note = await _form.GetNoteAsync(); await Things.SaveAsync(1, text + note);", true)]
    [InlineData("(string text, string note) = await _form.GetTextsAsync(); await Things.SaveAsync(1, text + note);", false)]
    [InlineData("int? thingId = ThingId; string text = await _form.GetTextAsync(); await Things.SaveAsync(new Thing { ThingId = thingId, Text = text });", false)]
    [InlineData("string text = await _form.GetTextAsync(); Logger.LogError(\"Saving {ThingId} failed\", 1); await OnSave.InvokeAsync(text);", false)]
    [InlineData("string text = await Things.GetTextAsync(1); await Things.SaveAsync(ThingId, text);", false)]
    public void TheScanSeesATextAskedForTooEarly(string body, bool found) =>
        HandlersAskingLate($$"""
            @inject IThings Things
            <button @onclick="Handle">Go</button>
            @code {
                [Parameter] public int? ThingId { get; set; }
                [Parameter] public EventCallback<string> OnSave { get; set; }

                private async Task Handle()
                {
                    {{body}}
                }
            }
            """).Any().Should().Be(found);

    /// <summary>The methods of a component that read one of its parameters, or ask for another text, once they have awaited
    /// an editor's.</summary>
    private static IEnumerable<string> HandlersAskingLate(string source)
    {
        // A component that injects nothing has no methods to Component.
        (_, _, List<(string Name, string Body)> methods) = UncaughtRefusalTests.Component("@inject INothing Nothing\n" + source);
        const string text = @"\b_?[a-z]\w*\.(?:Try)?Get\w+Async\(";
        // Neither the member an initializer sets nor one of another object.
        IEnumerable<string> late = Regex.Matches(source, @"\[Parameter\b[^\]]*\]\s*public\s+(?!EventCallback)[^\s{]+\s+(\w+)\s*\{")
            .Select(p => $@"(?<![\w.]){p.Groups[1].Value}\b(?!\s*=[^=>])").Append(text);
        Regex asks = new($@"\bawait {text}[\s\S]*?(?:{string.Join('|', late)})");
        return methods.Where(m => asks.IsMatch(Regex.Replace(m.Body, @"""[^""]*""", "\"\""))).Select(m => m.Name);
    }
}
