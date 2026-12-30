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
/// of a reply lost its text (2026-12-23).
/// <para>So is every <c>option</c> that a loop draws, whether or not its list can change, which its markup does not say: the
/// browser keeps which one is selected, and unkeyed that is a place in the list, so once another story had left the list a
/// series' picker named one story and Add stored the one picked (2026-12-26). The scan does not see a page that goes on
/// holding a choice which has left the list.</para>
/// <para>So is a row with a button marked <c>data-single-click</c>, whose press takes its row away or moves it: the browser
/// keeps the keyboard's focus on the button, and unkeyed that is the next row's by then, so Enter pressed twice adopted a
/// tag for a second story and approved a second request (2026-12-26). And no press names its row by its place, since on a
/// circuit the second one can arrive before the browser has the answer to the first, when another row stands there.</para>
/// <para>So is a component that is handed a callback, a tag's Remove among them: its button reads its row when the press
/// comes, and unkeyed that is the row in its place by then, so a report was filed on the first post of the page just turned
/// to, another on the message sent since, and another notification than the one pressed was marked read (2026-12-30).</para>
/// <para>The scan reads text: a component keeps something when it has a private field that is written after it is made, and a
/// loop's rows are those spelled between its braces or drawn by a method of the same file called there. It does not see a
/// key two rows may share, something kept outside the row by its place, nor a button in a component of the row's own that
/// hands its host nothing; and it sees a press by place only where the loop copies its <c>i</c> and the press hands that copy
/// on as it is.</para>
/// Tier: Unit.
/// </summary>
public class UnkeyedRowTests
{
    private const string Loop = @"\b(?:foreach|for) \((?>[^()]+|\((?<d>)|\)(?<-d>))*(?(d)(?!))\)\s*(?={)";

    [Fact]
    public void EveryRowThatKeepsSomethingOrHandsOnItsButtonIsKeyed()
    {
        (string Name, string Text)[] sources = [.. UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")];
        HashSet<string> keeping = [.. sources.Where(f => KeepsSomething(f.Text)).Select(f => Path.GetFileNameWithoutExtension(f.Name))];
        keeping.Should().Contain(["CharacterEntry", "UserStoryInteractionPanel"]).And.NotContain("TagChip");

        string.Join(", ", sources.SelectMany(f => UnkeyedRows(f.Text, keeping).Select(row => $"{f.Name} {row}")))
            .Should().Be("MessageThread.razor <MessageItem, RecommendationSection.razor <button, TagDirectoryPage.razor <details, TagDirectoryPage.razor <TagDirectorySection, TagDirectoryPage.razor <TagDirectorySection",
                "what a row keeps goes with it, whatever is taken off before it; a thread can hold a message twice, which no key survives, so its Report names the "
                + "message it was drawn for, a revision is asked for in the one panel open, which its answer closes, and the tag directory lists every type, so no section moves");
    }

    [Theory]
    [InlineData("<Row Item=\"item\" />", true)]
    [InlineData("<Row @key=\"item.Id\" Item=\"item\" />", false)]
    [InlineData("<li @key=\"item.Id\"><div><Row Item=\"item\" /></div></li>", false)]
    [InlineData("<li><div @key=\"item.Id\"><div>a</div></div><Row Item=\"item\" /></li>", true)]
    [InlineData("@* @key is missing *@ @if (item.IsOpen) { <Row Item=\"item\" /> }", true)]
    [InlineData("<details open><summary>a</summary></details>", true)]
    [InlineData("<details @key=\"item.Id\"><summary>a</summary></details>", false)]
    [InlineData("<option value=\"@item.Id\">a</option>", true)]
    [InlineData("<option @key=\"item.Id\" value=\"@item.Id\">a</option>", false)]
    [InlineData("<Leaf Item=\"item\" />", false)]
    [InlineData("<li><Row @key=\"item.Id\" Item=\"item\" /></li>", true)]
    [InlineData("@Drawn(item)", true)]
    [InlineData("<li @key=\"item.Id\">@Drawn(item)</li>", false)]
    [InlineData("<li><button data-single-click @onclick=\"() => Take(item)\">Take</button></li>", true)]
    [InlineData("<li @key=\"item.Id\"><button data-single-click @onclick=\"() => Take(item)\">Take</button></li>", false)]
    [InlineData("<li><button @onclick=\"() => Open(item)\">Open</button></li>", false)]
    [InlineData("<TagChip Tag=\"item\" OnRemove=\"@(() => Remove(item))\" />", true)]
    [InlineData("<TagChip @key=\"item\" Tag=\"item\" OnRemove=\"@(() => Remove(item))\" />", false)]
    [InlineData("<TagChip Tag=\"item\" />", false)]
    [InlineData("<Leaf Item=\"item\" OnOpen=\"@(_canOpen ? Open : default)\">a</Leaf>", true)]
    [InlineData("<Leaf @key=\"item.Id\" Item=\"item\" OnOpen=\"@(_canOpen ? Open : default)\">a</Leaf>", false)]
    [InlineData("<Leaf Item=\"item\"><p title=\"Only\">OnOpen=</p></Leaf>", false)]
    public void TheScanSeesAnUnkeyedRow(string row, bool found)
    {
        foreach (string loop in (string[])["@foreach (Item item in Items.Where(i => i.IsShown))", "@for (int i = 0; i < Items.Count; i++)"])
            UnkeyedRows($$"""
                {{loop}} { {{row}} } <Row Item="_first" />
                private RenderFragment Drawn(Item item) => @<Row @key="item.Id" Item="item" />;
                """, ["Row"]).Any().Should().Be(found);
    }

    [Fact]
    public void NoPressNamesItsRowByItsPlace() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => PressesByPlace(f.Text).Select(press => $"{f.Name} {press}")).Should().BeEmpty();

    [Theory]
    [InlineData("<button @onclick=\"() => Take(at)\">Take</button>", true)]
    [InlineData("<button @onclick=\"() => Move(at, -1)\">Up</button>", true)]
    [InlineData("<input @onchange=\"@(e => Write(item, at))\" />", true)]
    [InlineData("<button @onclick=\"() => Take(item)\">@Label(at)</button>", false)]
    [InlineData("<button @onclick=\"() => Swap(items[at - 1].Id, item.Id)\">Up</button>", false)]
    public void TheScanSeesAPressByPlace(string row, bool found) =>
        PressesByPlace($$"""@for (int i = 0; i < Items.Count; i++) { int at = i; Item item = Items[at]; {{row}} }""")
            .Any().Should().Be(found);

    private static IEnumerable<string> PressesByPlace(string source) =>
        from Match loop in Regex.Matches(source, Loop)
        let open = loop.Index + loop.Length
        let body = source[open..UncaughtRefusalTests.BlockEnd(source, open)]
        from Match place in Regex.Matches(body, @"\bint (\w+) = i;")
        from Match press in Regex.Matches(body, $@"@on\w+=""[^""]*[(,]\s*{place.Groups[1].Value}\s*[,)][^""]*""")
        select press.Value;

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
        foreach (Match loop in Regex.Matches(source, Loop))
        {
            int open = loop.Index + loop.Length;
            string body = Regex.Replace(source[open..UncaughtRefusalTests.BlockEnd(source, open)], @"@(\w+)\(",
                call => Regex.Match(source, $@"(?s)\bRenderFragment {call.Groups[1].Value}\(.*?>;").Value.Replace("@key=", "") + call.Value);
            HashSet<int> withKey = [.. Regex.Matches(body, "@key=").Select(key => body.LastIndexOf('<', key.Index))];
            List<(int Start, int End)> elements = [.. Regex.Matches(body, @"<\w+(?=[\s/>])").Select(tag => Element(body, tag.Index))];
            List<(int Start, int End)> keyed = [.. elements.Where(e => withKey.Contains(e.Start)
                && !elements.Any(outer => outer.Start < e.Start && e.Start < outer.End && !withKey.Contains(outer.Start)))];
            foreach (Match row in Regex.Matches(body, @"<([A-Z]\w+|details|option|button)(?=[\s/>])"))
                if (isMoreThanItsPlace(row) && !keyed.Any(k => k.Start <= row.Index && row.Index < k.End))
                    yield return row.Value;

            bool isMoreThanItsPlace(Match row) => row.Groups[1].Value switch
            {
                "details" or "option" => true,
                "button" => body[row.Index..Element(body, row.Index).End].Contains("data-single-click"),
                string component => keeping.Contains(component) || Regex.IsMatch(body[row.Index..], @"^<\w+(?:[^>""]|""[^""]*"")*?\sOn[A-Z]\w*="),
            };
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
