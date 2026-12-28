using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A component that navigates once a call is answered asks first whether it is still there, by something its
/// <c>Dispose</c> sets or counts: a handler outlives its page, and took a reader who had gone elsewhere back to its result.
/// The tree search was given that for its address while the editors, lists, messages and notifications still went without
/// (2026-12-28). It goes on by <c>GoOnTo</c>, unless it loads the whole document or rewrites its own address,
/// so that the header's bell does not take the move for the reader's. The scan reads text: it asks for the mark between
/// the last <c>await</c> before the navigation and the navigation, not whether it is asked rightly, which the
/// RazorComponents tier's <c>LateNavigationTests</c> holds for each page. Tier: Unit.
/// </summary>
public class LateNavigationTests
{
    private static readonly Dictionary<string, string> Accepted = new()
    {
        ["ChapterEditorPage.razor AddAlternateAsync"] = "the read before it answers false once the page is left",
        ["ChapterReadingPage.razor ConsumeRecCarrierAsync"] = "its caller asks, right before",
    };

    [Fact]
    public void NoAnswerNavigatesBeforeItIsAskedWhetherItsPageIsStillThere() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => UnaskedNavigations(f.Text).Select(method => $"{f.Name} {method}"))
            .Should().BeEquivalentTo(Accepted.Keys, "an answered handler asks what Dispose has marked, and goes on by GoOnTo");

    [Theory]
    [InlineData("await Things.SaveAsync(); Nav.GoOnTo(\"/things\");", true)]
    [InlineData("await Things.SaveAsync(); if (id == Id) Nav.GoOnTo(\"/things\");", true)]
    [InlineData("if (_left) return; await Things.SaveAsync(); Nav.GoOnTo(\"/things\");", true)]
    [InlineData("await Things.SaveAsync(); if (!_left) Nav.NavigateTo(\"/things\");", true)]
    [InlineData("await Things.SaveAsync(); Nav.NavigateTo(\"/things\", forceLoad: true);", true)]
    [InlineData("await Things.SaveAsync(); if (!_left) Nav.GoOnTo(\"/things\");", false)]
    [InlineData("await Things.SaveAsync(); if (load != _loads) return; Nav.GoOnTo(\"/things\");", false)]
    [InlineData("await Things.SaveAsync(); if (!_left) Nav.NavigateTo(\"/things\", forceLoad: true);", false)]
    [InlineData("await Things.SaveAsync(); if (!_left) Nav.NavigateTo(_address, replace: true);", false)]
    [InlineData("Nav.NavigateTo(\"/things\");", false)]
    public void TheScanSeesANavigationThatAsksNothing(string body, bool found)
    {
        string component = $$"""
            @inject IThings Things
            @code {
                private int _loads;
                private bool _left;

                private async Task SaveAsync()
                {
                    {{body}}
                }

                public void Dispose()
                {
                    _loads++;
                    _left = true;
                }
            }
            """;

        UnaskedNavigations(component).Any().Should().Be(found);
        UnaskedNavigations(component.Replace("Dispose()", "Leave()")).Any().Should().Be(body.Contains("await"), "nothing marks the page as left");
    }

    private static IEnumerable<string> UnaskedNavigations(string source)
    {
        List<(string Name, string Body)> methods = UncaughtRefusalTests.Component(source).Methods;
        string[] marks = [.. methods.Where(m => m.Name is "Dispose" or "DisposeAsync")
            .SelectMany(m => Regex.Matches(m.Body, @"\b(_\w+)(?:\+\+| = )")).Select(mark => mark.Groups[1].Value)];
        return methods.Where(m => Regex.Matches(m.Body, @"\.(?:GoOnTo|NavigateTo)\(.*").Any(call =>
                m.Body.LastIndexOf("await ", call.Index, StringComparison.Ordinal) is >= 0 and int answered
                && (!marks.Any(mark => Regex.IsMatch(m.Body[answered..call.Index], $@"\b{mark}\b"))
                    || Regex.IsMatch(call.Value, @"^\.NavigateTo\((?!.*\b(?:forceLoad|replace): true)"))))
            .Select(m => m.Name);
    }
}
