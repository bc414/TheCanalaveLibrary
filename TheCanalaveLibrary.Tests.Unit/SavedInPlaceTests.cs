using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A save of something that is there already leaves its page as it is, and an editor then says that it was saved. The
/// document loaded anew takes away the page's message and whatever else is typed on it, and a move to the address the page
/// is already on shows nothing: the settings did the first (corrected 2026-12-26) while the story's, the blog post's and the
/// announcement's editor still did, and the series' did the second (2026-12-27). The scan reads text: it sees a method that
/// loads a document, or goes to an address written out as a route of its own page, after a call of a service, its own or a
/// helper's, that is named as a change of something stored; and a page with an edit route that goes nowhere after such a
/// call and names no <c>SavedNotice</c>. It does not see where an address made elsewhere leads, nor what follows a create,
/// whose page becomes the editor of what it made. What each editor says is the RazorComponents tier's
/// <c>SavedNoticeTests</c>'. Tier: Unit.
/// </summary>
public class SavedInPlaceTests
{
    [Fact]
    public void NoSaveLoadsItsPageAnew() =>
        string.Join(", ", UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
                .SelectMany(f => LoadingAnew(f.Text).Select(method => $"{f.Name} {method}")))
            .Should().BeEmpty("the page stays as it is, with what is typed on it, and says that it saved");

    [Fact]
    public void AnEditorThatStaysOpenSaysThatItSaved() =>
        string.Join(", ", UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor").Where(f => StaysSilent(f.Text)).Select(f => f.Name))
            .Should().BeEmpty("nothing else on the page changes");

    [Theory]
    [InlineData("await Things.UpdateAsync(1); Nav.NavigateTo($\"/things/{id.Value}/edit\");", true)]
    [InlineData("await Things.UpdateAsync(1); Nav.GoOnTo($\"/things/{id.Value}/edit\");", true)]
    [InlineData("await SaveAsync(); if (!_left) Nav.NavigateTo($\"/things/{id}/edit\", forceLoad: true);", true)]
    [InlineData("if (a) { await SaveAsync(); } else { id = await Things.CreateAsync(1); } Nav.NavigateTo($\"/things/{id}/edit\");", true)]
    [InlineData("if (await RunAsync(() => Things.UpdateAsync(1))) Nav.NavigateTo(\"/renew?returnUrl=%2Fthings\", forceLoad: true);", true)]
    [InlineData("await Things.SetNameAsync(1); Nav.Refresh(forceReload: true);", true)]
    [InlineData("await Things.UpdateAsync(1); Reopen();", true)]
    [InlineData("if (a) { await SaveAsync(); } else { id = await Things.CreateAsync(1); Reopen(); }", false)]
    [InlineData("try { await SaveAsync(); } catch (Exception ex) { Reopen(); }", false)]
    [InlineData("id = await Things.CreateAsync(1); Reopen();", false)]
    [InlineData("await Things.UpdateAsync(1); Nav.NavigateTo($\"/things/{id}\");", false)]
    [InlineData("if (a) { Reopen(); return; } await Things.UpdateAsync(1);", false)]
    public void TheScanSeesAPageLoadedAnew(string body, bool found) => LoadingAnew(ComponentWith(body)).Any().Should().Be(found);

    [Theory]
    [InlineData("await SaveAsync();", true)]
    [InlineData("if (a) { await SaveAsync(); } else { Nav.NavigateTo(\"/things\"); }", true)]
    [InlineData("await SaveAsync(); Nav.NavigateTo(_returnUrl);", false)]
    [InlineData("await SaveAsync(); Nav.GoOnTo(_returnUrl);", false)]
    [InlineData("await SaveAsync(); _said = SavedNotice.Saved;", false)]
    [InlineData("await Things.CreateAsync(1);", false)]
    public void TheScanSeesAnEditorThatSaysNothing(string body, bool found)
    {
        // Without the helper that saves, where the handler does not call it.
        string source = ComponentWith(body);
        if (!body.Contains("SaveAsync")) source = source.Replace("Things.UpdateAsync(2)", "Task.Yield()");

        StaysSilent(source).Should().Be(found);
        StaysSilent(source.Replace("/edit\"", "\"")).Should().BeFalse("it is no editor's page");
    }

    private static string ComponentWith(string body) => $$"""
        @page "/things/new"
        @page "/things/{ThingId:int}/edit"
        @inject IThings Things
        <button @onclick="Handle">Go</button>
        @code {
            private async Task Handle()
            {
                {{body}}
            }

            private async Task SaveAsync()
            {
                await Things.UpdateAsync(2);
            }

            private void Reopen()
            {
                Nav.NavigateTo($"/things/{_id}/edit", forceLoad: true);
            }
        }
        """;

    private const string GoesTo = @"\b(?:NavigateTo|GoOnTo)\(";

    /// <summary>The methods of a component that load a document, or go to a route of its own, after a save.</summary>
    private static IEnumerable<string> LoadingAnew(string source)
    {
        IEnumerable<string> own = Regex.Matches(source, @"(?m)^@page ""([^""]+)""")
            .Select(route => string.Join(@"[^/""]+", Regex.Split(route.Groups[1].Value, @"\{[^}]*\}").Select(Regex.Escape))).Append("(?!)");
        return AfterASave(source, $@"{GoesTo}(?:\$?""(?:{string.Join('|', own)})""|[^;]*\bforceLoad: true)|\.Refresh\(");
    }

    private static bool StaysSilent(string source) =>
        Regex.IsMatch(source, @"(?m)^@page ""[^""]*\}/edit""") && !source.Contains("SavedNotice")
        && AfterASave(source, "").Any() && !AfterASave(source, GoesTo).Any();

    /// <summary>The methods of a component in which <paramref name="then"/>, their own or a helper's, follows a save.</summary>
    private static IEnumerable<string> AfterASave(string source, string then)
    {
        (_, string services, List<(string Name, string Body)> methods) = UncaughtRefusalTests.Component(source);
        Regex save = StaleRowRefusalTests.Reaching(methods, $@"\b(?:{services})\.(?:Update|Save|Set|Rename|Edit)\w*Async\(");
        Regex next = StaleRowRefusalTests.Reaching(methods, then);
        return methods.Where(m => save.Matches(m.Body, m.Body.IndexOf(m.Name) + m.Name.Length).Any(call => next.IsMatch(Following(m.Body, call.Index))))
            .Select(m => m.Name);
    }

    /// <summary>What runs after the call at <paramref name="at"/>: the rest of the body, but for the <c>else</c> and the
    /// <c>catch</c> of each block the call stands in.</summary>
    private static string Following(string body, int at)
    {
        Regex other = new(@"\G\s*(?:else|catch)\b[^{;]*\{");
        int from = at, depth = 0;
        string following = "";
        for (int i = at; i < body.Length; i++)
        {
            if (body[i] == '{') depth++;
            if (body[i] != '}' || depth-- > 0) continue;
            depth = 0;
            following += body[from..i];
            from = i + 1;
            for (Match m = other.Match(body, from); m.Success; m = other.Match(body, from))
                from = UncaughtRefusalTests.BlockEnd(body, m.Index + m.Length - 1);
            i = from - 1;
        }
        return following + body[Math.Min(from, body.Length)..];
    }
}
