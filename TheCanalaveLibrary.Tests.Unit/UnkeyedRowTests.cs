using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A component that a loop draws and that keeps something of its own, an open box, a hint or a menu, is keyed by what it
/// is drawn for, or stands in an element that is; so is a <c>details</c>, whose open state the browser keeps. Unkeyed it
/// belongs to its place, and the next item takes it when one before it goes: a story deck's interaction panel wrote one
/// story's marks onto the next (2026-06-27), and taking a character off the story form put its official-tag hint, and a
/// genre its open details, on the one after it (2026-12-22). A key counts on the row's outermost element alone: below an
/// unkeyed one, or inside a fragment that a method draws, what it is on is made anew when the row moves, and an open edit
/// of a reply lost its text (2026-12-23). The scan reads text: a component keeps something when it has a private field that
/// is written after it is made, and a loop's rows are those spelled between its braces or drawn by a method of the same
/// file called there. It does not see a key two rows may share, nor something kept outside the row by its place.
/// Tier: Unit.
/// </summary>
public class UnkeyedRowTests
{
    [Fact]
    public void EveryRowThatKeepsSomethingOfItsOwnIsKeyed()
    {
        (string Name, string Text)[] sources = [.. UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")];
        HashSet<string> keeping = [.. sources.Where(f => KeepsSomething(f.Text)).Select(f => Path.GetFileNameWithoutExtension(f.Name))];
        keeping.Should().Contain(["CharacterEntry", "UserStoryInteractionPanel"]).And.NotContain("TagChip");

        string.Join(", ", sources.SelectMany(f => UnkeyedRows(f.Text, keeping).Select(row => $"{f.Name} {row}")))
            .Should().Be("TagDirectoryPage.razor <details",
                "what a row keeps goes with it, whatever is taken off before it, and the tag directory lists every type, so no section moves");
    }

    [Theory]
    [InlineData("<Row Item=\"item\" />", true)]
    [InlineData("<Row @key=\"item.Id\" Item=\"item\" />", false)]
    [InlineData("<li @key=\"item.Id\"><div><Row Item=\"item\" /></div></li>", false)]
    [InlineData("<li><div @key=\"item.Id\"><div>a</div></div><Row Item=\"item\" /></li>", true)]
    [InlineData("@* @key is missing *@ @if (item.IsOpen) { <Row Item=\"item\" /> }", true)]
    [InlineData("<details open><summary>a</summary></details>", true)]
    [InlineData("<details @key=\"item.Id\"><summary>a</summary></details>", false)]
    [InlineData("<Leaf Item=\"item\" />", false)]
    [InlineData("<li><Row @key=\"item.Id\" Item=\"item\" /></li>", true)]
    [InlineData("@Drawn(item)", true)]
    [InlineData("<li @key=\"item.Id\">@Drawn(item)</li>", false)]
    public void TheScanSeesAnUnkeyedRow(string row, bool found)
    {
        foreach (string loop in (string[])["@foreach (Item item in Items.Where(i => i.IsShown))", "@for (int i = 0; i < Items.Count; i++)"])
            UnkeyedRows($$"""
                {{loop}} { {{row}} } <Row Item="_first" />
                private RenderFragment Drawn(Item item) => @<Row @key="item.Id" Item="item" />;
                """, ["Row"]).Any().Should().Be(found);
    }

    [Theory]
    [InlineData("private bool _open;", true)]
    [InlineData("private List<int> _picked = [];", true)]
    [InlineData("private readonly string _uid = \"a\";", false)]
    [InlineData("private bool IsOpen => Item.IsOpen;", false)]
    [InlineData("[CascadingParameter] private ThemeContext? _theme { get; set; }", false)]
    public void TheScanSeesWhatAComponentKeeps(string member, bool keeps) =>
        KeepsSomething($$"""
            <p>a</p>
            @code {
                {{member}}
            }
            """).Should().Be(keeps);

    private static bool KeepsSomething(string source) =>
        Regex.IsMatch(source, @"(?m)^    private (?!static|readonly|const)[^\n=;({]+ _\w+\s*(?:;|=(?!>))");

    private static IEnumerable<string> UnkeyedRows(string source, HashSet<string> keeping)
    {
        source = Regex.Replace(source, @"(?s)@\*.*?\*@", "");
        foreach (Match loop in Regex.Matches(source, @"\b(?:foreach|for) \((?>[^()]+|\((?<d>)|\)(?<-d>))*(?(d)(?!))\)\s*(?={)"))
        {
            int open = loop.Index + loop.Length;
            string body = Regex.Replace(source[open..UncaughtRefusalTests.BlockEnd(source, open)], @"@(\w+)\(",
                call => Regex.Match(source, $@"(?s)\bRenderFragment {call.Groups[1].Value}\(.*?>;").Value.Replace("@key=", "") + call.Value);
            HashSet<int> withKey = [.. Regex.Matches(body, "@key=").Select(key => body.LastIndexOf('<', key.Index))];
            List<(int Start, int End)> elements = [.. Regex.Matches(body, @"<\w+(?=[\s/>])").Select(tag => Element(body, tag.Index))];
            List<(int Start, int End)> keyed = [.. elements.Where(e => withKey.Contains(e.Start)
                && !elements.Any(outer => outer.Start < e.Start && e.Start < outer.End && !withKey.Contains(outer.Start)))];
            foreach (Match row in Regex.Matches(body, @"<([A-Z]\w+|details)(?=[\s/>])"))
                if ((row.Groups[1].Value == "details" || keeping.Contains(row.Groups[1].Value))
                    && !keyed.Any(k => k.Start <= row.Index && row.Index < k.End))
                    yield return row.Value;
        }
    }

    // From an element's start to its closing tag, or its start alone where it has none.
    private static (int Start, int End) Element(string body, int start)
    {
        string name = Regex.Match(body[start..], @"^<(\w+)").Groups[1].Value;
        int depth = 0;
        foreach (Match tag in new Regex($@"<(/?){name}(?=[\s/>])").Matches(body, start))
            if ((depth += tag.Groups[1].Length == 0 ? 1 : -1) == 0)
                return (start, tag.Index);
        return (start, start + 1);
    }
}
