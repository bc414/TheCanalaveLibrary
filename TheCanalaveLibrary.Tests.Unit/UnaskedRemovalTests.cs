using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A press that takes away what cannot be put back from its page asks first: a vouch's note and a story arc went at one
/// press (2026-12-26), a draft on offer, a story's cover and a passkey still did once those two had been put right, and a
/// poll's voting ended so for good (2026-12-30). The scan reads text: it sees a press, or an event of a child component, that
/// comes to a removal (a service's or the device's Delete, Remove, Revoke, Discard or Clear) or a Close other than by a confirm
/// dialog, and asks for the reason. On a page of the server project, which has no circuit, it asks for a <c>ConfirmSubmit</c>
/// anywhere on it. It does not see a removal by another name, as a saved selection's tags that are overwritten, a picture that
/// another replaces or the marks of a story's chapters that are set all at once, a press drawn in code, as a list's Remove on a
/// card, nor what a dialog says. Tier: Unit.
/// </summary>
public class UnaskedRemovalTests
{
    private static readonly Dictionary<string, string> NeedingNoQuestion = new()
    {
        ["AddToCustomListMenuInner.razor CreateAndAddAsync"] = "takes nothing off: it puts the story on the list it makes",
        ["AddToCustomListMenuInner.razor ToggleMembershipAsync"] = "the same tick puts the story on the list again",
        ["DeepDiveTab.razor ResetTreeAsync"] = "the device keeps the page's view alone there",
        ["ExploreTab.razor ResetTreeAsync"] = "the device keeps the page's view alone there",
        ["ModSpotlightPage.razor RevokeAsync"] = "the same page grants another slot",
        ["MyAcknowledgmentsPage.razor HandleRevokeAsync"] = "the credit holds no text, and can be asked for again",
        ["MyStoryLineagesPage.razor HandleRemoveAsync"] = "the link holds no text, and can be asked for again",
        ["ProfilePage.razor HandleRemoveVouchAsync"] = "the server leaves a vouch that has a note, and the page asks then",
        ["SeriesCreateEditPage.razor HandleRemoveAsync"] = "the same page adds the story again",
        ["SettingsPage.razor HandleRemoveRevealAsync"] = "the story or group asks again when it is opened",
        ["StoryEditorPage.razor HandleRemoveCoverAsync"] = "StoryPropertiesForm asks before it raises the event",
        ["VouchButton.razor HandleRemoveVouch"] = "the server leaves a vouch that has a note, and the button asks then",
    };

    [Fact]
    public void EveryPressThatRemoves_AsksFirst_OrIsListed() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => Unasked(f.Text).Select(press => $"{f.Name} {press}")).Distinct()
            .Should().BeEquivalentTo(NeedingNoQuestion.Keys, "what goes at one press cannot be put back from the page");

    [Fact]
    public void EveryAccountPageThatRemoves_AsksFirst_OrIsTheQuestion() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.Server", "*.razor")
            .Where(f => Regex.IsMatch(f.Text, $@"\.{Removal}") && !f.Text.Contains("<ConfirmSubmit "))
            .Select(f => f.Name)
            .Should().BeEquivalentTo(["DeletePersonalData.razor"], "what goes at one press cannot be put back from the page");

    [Theory]
    [InlineData("<button @onclick=\"() => DropAsync(item)\">Delete</button>", true)]
    [InlineData("<Row OnRemove=\"DropAsync\" />", true)]
    [InlineData("<button @onclick=\"EndAsync\">Close now</button>", true)]
    [InlineData("<button @onclick=\"() => _pending = item\">Delete</button>", false)]
    [InlineData("<ConfirmDialog IsOpenChanged=\"@(open => { if (!open) _pending = null; })\" OnConfirm=\"() => DropAsync(_pending!)\" />", false)]
    [InlineData("<button @onclick=\"ReadAsync\">Read</button>", false)]
    public void TheScanSeesAnUnaskedRemoval(string markup, bool found) =>
        Unasked($$"""
            @inject IThings Things
            {{markup}}
            @code {
                private Task DropAsync(Item item) => RunAsync(() => Things.DeleteThingAsync(item.Id));

                private Task EndAsync() => RunAsync(() => Things.CloseThingAsync(_id));

                private Task ReadAsync() => Things.GetAsync();
            }
            """).Any().Should().Be(found);

    private const string Removal = @"(?:Delete|Remove|Revoke|Discard|Clear|Close)\w*Async\(";

    // The methods that a press or a child's event calls outside a confirm dialog, and that come to a removal.
    private static IEnumerable<string> Unasked(string source)
    {
        (string markup, string services, List<(string Name, string Body)> methods) = UncaughtRefusalTests.Component(source);
        Regex removing = StaleRowRefusalTests.Reaching(methods, $@"\b(?:{services}|\w*Store)\.{Removal}");
        markup = Regex.Replace(markup, @"(?s)@\*.*?\*@|<(?:ConfirmDialog|StoryDeleteDialog)\b.*?(?:/>|</)", "");
        return Regex.Matches(markup, @"\s(?:@on|On)\w+=""([^""]*)""").Select(handler => removing.Match(handler.Groups[1].Value))
            .Where(m => m.Success).Select(m => m.Value);
    }
}
