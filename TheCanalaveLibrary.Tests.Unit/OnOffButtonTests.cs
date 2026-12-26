using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A button that turns something on or off hands its handler what it said as it was drawn. On a circuit the browser shows
/// an answer a round trip late, so a second press, still on Follow, met a handler that turned over what was stored by then
/// and took the follow back without a word; eleven more buttons did the same, a list's Make public among them (2026-12-26),
/// after a poll's vote had been corrected for going by what its page held at the press and not by what it had shown. The
/// scan reads text: of a button that says one of two things, by its text, its label or its pressed or expanded state, it
/// asks that the press names something the markup named while it drew the button. It does not see what the handler then goes
/// by, as with an arc's header in a chapter list, whose press names the arc and still turns over what the page holds, nor a
/// button that says it by its color alone. <c>SecondPressTests</c> of the component tests presses each corrected one twice,
/// and <c>UserStoryInteractionPanelTests</c> the story buttons. Tier: Unit.
/// </summary>
public class OnOffButtonTests
{
    private static readonly Dictionary<string, string> NamingNothing = new()
    {
        ["AddToCustomListMenuInner.razor ToggleAsync"] = "stores nothing: it opens and closes the lists",
        ["CreateMenu.razor Toggle"] = "stores nothing: it opens and closes the menu",
        ["GroupCreateEditPage.razor HandleSubmitAsync"] = "saves the form, which is a new group's or a stored one's by the page's address",
        ["GroupPage.razor ToggleAddStory"] = "stores nothing: it opens and closes the search",
        ["ImportReviewPanel.razor () => row.Expanded = !row.Expanded"] = "stores nothing: it opens and closes the preview",
        ["MatureDisclosureLine.razor () => _expanded = !_expanded"] = "stores nothing: it opens and closes the list",
        ["MessageThread.razor () => OnToggleArchive.InvokeAsync()"] = "the conversation closes once it is archived, and says until then what it was opened with",
        ["ModUsersPage.razor OpenAutoApproveChange"] = "stores nothing: it opens a form that says which way it goes",
        ["NotificationBellInner.razor Toggle"] = "stores nothing: it opens and closes the notifications",
        ["RecommendationCard.razor () => OnReadItLater.InvokeAsync(Rec.RecommendationId)"] = "only saves the story: once it is, the button takes no press",
        ["ReportDialog.razor Cancel"] = "closes the dialog, whichever it says",
        ["SeriesCreateEditPage.razor HandleSubmitAsync"] = "saves the form, which is a new series' or a stored one's by the page's address",
        ["StoryCard.razor ToggleDownload"] = "stores nothing: it opens and closes the menu",
        ["StoryCard.razor ToggleMenu"] = "stores nothing: it opens and closes the menu",
        ["StoryChapterImport.razor () => _open = !_open"] = "stores nothing: it opens and closes the panel",
        ["UserCard.razor ToggleMenu"] = "stores nothing: it opens and closes the menu",
        ["UserMenu.razor Toggle"] = "stores nothing: it opens and closes the menu",
    };

    [Fact]
    public void EveryButtonThatSaysOneOfTwoThingsHandsOnWhichOneOrIsListed() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => PressesNamingNothing(f.Text).Select(press => $"{f.Name} {press}"))
            .Should().BeEquivalentTo(NamingNothing.Keys, "a press does what its button said, also where that is so already");

    [Theory]
    [InlineData("<button @onclick=\"Toggle\">@(_isOn ? \"Turn off\" : \"Turn on\")</button>", true)]
    [InlineData("<button @onclick=\"() => _isOn = !_isOn\" aria-expanded=\"@_isOn\">Menu</button>", true)]
    [InlineData("<button @onclick=\"@(() => row.IsOn = !row.IsOn)\" aria-pressed=\"@row.IsOn\">Pick</button>", true)]
    [InlineData("<button aria-label=\"@(Item.IsOn ? \"Unlike\" : \"Like\")\" @onclick=\"() => OnToggle.InvokeAsync(Item.Id)\">♥</button>", true)]
    [InlineData("<button aria-label=\"@(Item.IsOn ? \"Unlike\" : \"Like\")\" @onclick=\"() => OnToggle.InvokeAsync((Item.Id, !isOn))\">♥</button>", false)]
    [InlineData("<button @onclick=\"() => SetAsync(!isOn)\">@(_isOn ? \"Turn off\" : \"Turn on\")</button>", false)]
    [InlineData("<button @onclick=\"() => SetAsync(row)\" aria-pressed=\"@row.IsOn\">Pick</button>", false)]
    [InlineData("<button @onclick=\"SaveAsync\">@(_busy ? \"Saving…\" : \"Save\")</button>", false)]
    [InlineData("<button class=\"@(_isOn ? \"bright\" : \"dim\")\" @onclick=\"SaveAsync\">Save</button>", false)]
    public void TheScanSeesAPressThatNamesNothing(string button, bool found) => PressesNamingNothing(button).Any().Should().Be(found);

    // What a press calls, for each button that says one of two things and whose press names nothing the markup has named.
    private static IEnumerable<string> PressesNamingNothing(string source)
    {
        foreach (Match button in Regex.Matches(source, @"(?s)<button\b.*?</button>"))
        {
            string says = Regex.Replace(button.Value, @"\bclass=""[^""]*""", "");
            if (!Regex.IsMatch(says, @"\baria-(?:pressed|expanded)=|\? ""(?!true"")[^""…]+"" : ""[^""…]+""")) continue;

            string press = Regex.Match(says, @"@onclick=""([^""]*)""").Groups[1].Value;
            // A field or a parameter is read when the press comes; a name of the markup's own is what the button was drawn with.
            bool namesOne = Regex.IsMatch(press, @"(?<![\w.])[a-z]\w*(?![\w(])") && !Regex.IsMatch(press, @"([\w.]+) = !\1\b");
            if (press.Length > 0 && !namesOne) yield return press;
        }
    }
}
