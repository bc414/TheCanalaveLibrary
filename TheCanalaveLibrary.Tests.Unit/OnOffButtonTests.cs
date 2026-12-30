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
/// and <c>UserStoryInteractionPanelTests</c> the story buttons. A tick box says what it shows with the event, and a poll's
/// turned over what the page held all the same, so a change that came twice, or that was lost, voted for what was not
/// ticked (2026-12-27): its scan asks that the handler is given the event. Tier: Unit.
/// </summary>
public class OnOffButtonTests
{
    private static readonly Dictionary<string, string> NamingNothing = new()
    {
        ["AddToCustomListMenuInner.razor ToggleAsync"] = "stores nothing: it opens and closes the lists",
        ["CreateMenu.razor Toggle"] = "stores nothing: it opens and closes the menu",
        ["GroupPage.razor ToggleAddStory"] = "stores nothing: it opens and closes the search",
        ["ImportReviewPanel.razor () => row.Expanded = !row.Expanded"] = "stores nothing: it opens and closes the preview",
        ["MatureDisclosureLine.razor () => _expanded = !_expanded"] = "stores nothing: it opens and closes the list",
        ["ModUsersPage.razor () => OpenAutoApproveChange(userId)"] = "stores nothing: it opens a form that says which way it goes",
        ["NotificationBellInner.razor Toggle"] = "stores nothing: it opens and closes the notifications",
        ["RecommendationCard.razor () => OnReadItLater.InvokeAsync(Rec.RecommendationId)"] = "only saves the story: once it is, the button takes no press",
        ["ReportDialog.razor Cancel"] = "closes the dialog, whichever it says",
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
    [InlineData("@page \"/things/{ThingId:int}\"\n@{ int thingId = Thing.ThingId; }<button @onclick=\"() => Toggle(thingId)\">@(_isOn ? \"Turn off\" : \"Turn on\")</button>", true)]
    [InlineData("@page \"/things/{ThingId:int}\"\n@{ int thingId = Thing.ThingId; }<button @onclick=\"() => SetAsync(thingId, !isOn)\">@(_isOn ? \"Turn off\" : \"Turn on\")</button>", false)]
    public void TheScanSeesAPressThatNamesNothing(string button, bool found) => PressesNamingNothing(button).Any().Should().Be(found);

    // What a press calls, for each button that says one of two things and whose press names nothing the markup has named.
    private static IEnumerable<string> PressesNamingNothing(string source)
    {
        string ownIds = LatePressTests.OwnIds(source);
        foreach (Match button in Regex.Matches(source, @"(?s)<button\b.*?</button>"))
        {
            string says = Regex.Replace(button.Value, @"\bclass=""[^""]*""", "");
            if (!Regex.IsMatch(says, @"\baria-(?:pressed|expanded)=|\? ""(?!true"")[^""…]+"" : ""[^""…]+""")) continue;

            string press = Regex.Match(says, @"@onclick=""([^""]*)""").Groups[1].Value;
            // A field or a parameter is read when the press comes; a name of the markup's own is what the button was drawn with,
            // but the page's own id does not say which of the two things the button said.
            bool namesOne = Regex.IsMatch(Regex.Replace(press, $@"\((?:{ownIds})\)", "()"), @"(?<![\w.])[a-z]\w*(?![\w(])")
                && !Regex.IsMatch(press, @"([\w.]+) = !\1\b");
            if (press.Length > 0 && !namesOne) yield return press;
        }
    }

    [Fact]
    public void EveryTickBoxHandsOnWhatItShows() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => TicksHandingNothingOn(f.Text).Select(handler => $"{f.Name} {handler}"))
            .Should().BeEmpty("a tick that comes twice leaves the box as it is shown");

    [Theory]
    [InlineData("<input type=\"@(Poll.AllowMultiple ? \"checkbox\" : \"radio\")\" @onchange=\"() => ToggleOption(option.PollOptionId)\" />", true)]
    [InlineData("<input type=\"checkbox\" @onchange=\"@(async () => await ToggleAsync())\" />", true)]
    [InlineData("<input type=\"checkbox\" @onchange=\"Toggle\" /> @code { void Toggle() => _on = !_on; }", true)]
    [InlineData("<input type=\"checkbox\" @onchange=\"SetOn\" /> @code { void SetOn(ChangeEventArgs e) => _on = (bool)e.Value!; }", false)]
    [InlineData("<input type=\"checkbox\" @onchange=\"e => _on = (bool)e.Value!\" />", false)]
    [InlineData("<input type=\"radio\" @onchange=\"() => _picked = option\" />", false)]
    public void TheScanSeesATickBoxThatHandsNothingOn(string source, bool found) => TicksHandingNothingOn(source).Any().Should().Be(found);

    // The handler of each tick box that is given nothing of the event: a lambda without it, or a method that takes nothing.
    private static IEnumerable<string> TicksHandingNothingOn(string source) =>
        Regex.Matches(source, @"<input\b[^<]*").Select(m => m.Value).Where(input => input.Contains("checkbox"))
            .Select(input => Regex.Match(input, @"@onchange=""([^""]*)""").Groups[1].Value)
            .Where(handler => handler.Contains("() =>") || handler.Length > 0 && Regex.IsMatch(source, $@"\b{Regex.Escape(handler)}\(\)"));
}
