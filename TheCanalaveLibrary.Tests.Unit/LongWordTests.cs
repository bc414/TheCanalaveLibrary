using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A run of letters with no place to break, such as a web address, breaks inside its own column, so no page scrolls
/// sideways for it. <c>app.css</c> has every word break at its line's end and holds an item of a wrapping row to the row's
/// width; in a flex row that does not wrap, an item stays as wide as its longest word until it carries <c>min-w-0</c>, or
/// the text <c>wrap-anywhere</c>. The spotlight's recommendation was held so on its own (2026-07-12) and the
/// recommendation prompt after it (2026-09-30), while a group's description made its page 19139 pixels wide (2026-12-22).
/// The scan reads text: it looks at names, titles and notes printed in a file's own rows, not at a <c>Username</c>, which
/// is short, a row and its item in two files, a row that is one only on a wide window, an item kept whole by
/// <c>shrink-0</c>, a grid's track, a column's item, a table's cell or classes made in code.
/// Tier: Unit.
/// </summary>
public class LongWordTests
{
    [Fact]
    public void ALongWordBreaksAtItsLinesEnd()
    {
        string css = File.ReadAllText(Path.Combine(BareTransactionTests.RepoRoot(), "TheCanalaveLibrary.Server", "Styles", "app.css"));

        css.Should().MatchRegex(@"(?s)\nbody \{[^}]*overflow-wrap: break-word;")
            .And.MatchRegex(@"(?s)@layer base \{\s*\.flex-wrap > \* \{\s*max-width: 100%;");
    }

    [Fact]
    public void EveryRowThatDoesNotWrapLetsALongWordBreak() =>
        string.Join(", ", UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
                .SelectMany(f => HeldText(f.Text).Select(text => $"{f.Name} {text}")).Distinct().Order())
            .Should().Be("ChapterNavigation.razor @(CurrentChapterTitle, FanonAxisPage.razor @group.BaseTag.TagName, "
                + "FlatTagOverlayEntry.razor @Chip.TagName, ShipFilter.razor @tag.TagName, TagSelector.razor @tag.TagName",
                "a long word in any other would push the row, and the page with it, out of the window; these are still to be held in, "
                + "a chapter's title in the dropdown it is picked from and a tag's name, which only a moderator writes");

    [Theory]
    [InlineData("<div class=\"flex gap-2\"><h1 class=\"font-bold\">@Story.Title</h1></div>", true)]
    [InlineData("<div class=\"flex gap-2\"><h1 class=\"min-w-0 font-bold\">@Story.Title</h1></div>", false)]
    [InlineData("<div class=\"flex gap-2\"><h1 class=\"wrap-anywhere\">@Story.Title</h1></div>", false)]
    [InlineData("<div class=\"flex flex-wrap gap-2\"><h1>@Story.Title</h1></div>", false)]
    [InlineData("<div class=\"flex flex-col gap-2\"><h1>@Story.Title</h1></div>", false)]
    [InlineData("<div class=\"flex\"><div><p>a</p><p class=\"truncate\">@(List.ListName ?? \"a\")</p></div></div>", true)]
    [InlineData("<div class=\"flex\"><div class=\"flex\"><span class=\"min-w-0\">@Group.GroupName</span></div></div>", true)]
    [InlineData("<div class=\"flex\"><button @onclick=\"() => Open(1 > 0)\">Open</button></div><p>@Story.Title</p>", false)]
    [InlineData("<summary class=\"flex items-center\">Chapter @Chapter.Title</summary>", true)]
    [InlineData("<div class=\"flex\"><span aria-label=\"@Story.Title\">@User.Username</span></div>", false)]
    public void TheScanSeesARowHeldOpen(string markup, bool found) => HeldText(markup).Any().Should().Be(found);

    // What a member or a moderator writes, by the names the site gives it, but for the signed-in username and two names of the site's own.
    private static readonly Regex Written = new(
        @"@(?!Title\b)\(?[\w.!?]*(?:Title|Name|Description|Subject|Handle|Nuance|Notes?)\b(?!\??\.\w|\(| is \{)(?<!Identity\?\.Name|platform\.Name|setting\.Name)");

    private static IEnumerable<string> HeldText(string source)
    {
        source = Regex.Replace(source, @"(?s)@\*.*?\*@", "");
        List<(string Name, string Tag)> open = [];
        int textStart = 0;
        foreach (Match tag in Regex.Matches(source, @"<(/?)([A-Za-z][\w.]*)(?:""[^""]*""|[^"">])*>"))
        {
            foreach (Match print in Written.Matches(source[textStart..tag.Index]))
                if (IsHeld(open)) yield return print.Value;
            if (tag.Groups[1].Length > 0)
            {
                int opener = open.FindLastIndex(e => e.Name == tag.Groups[2].Value);
                if (opener >= 0) open.RemoveRange(opener, open.Count - opener);
            }
            else if (!tag.Value.EndsWith("/>") && tag.Groups[2].Value is not ("img" or "input" or "br" or "hr"))
                open.Add((tag.Groups[2].Value, tag.Value));
            textStart = tag.Index + tag.Length;
        }
    }

    // Whether a row around the text keeps the item the text is in, or the text itself, as wide as its longest word.
    private static bool IsHeld(List<(string Name, string Tag)> open)
    {
        string item = "";
        foreach ((_, string tag) in Enumerable.Reverse(open))
        {
            if (Has(tag, "wrap-anywhere")) return false;
            if (Has(tag, "(?:inline-)?flex") && !Has(tag, "flex-(?:col|wrap)") && !Has(item, "(?:min-w-0|truncate)"))
                return true;
            item = tag;
        }
        return false;

        static bool Has(string tag, string utility) => Regex.IsMatch(tag, $@"(?<![\w:.()-]){utility}(?![\w-])");
    }
}
