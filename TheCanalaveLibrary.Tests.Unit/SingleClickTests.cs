using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A button of a row that stores at once is marked <c>data-single-click</c> where its answer can bring another button that
/// stores under the pointer: its row leaves the list or its place, or a panel in it closes. <c>single-click.js</c> then drops
/// the second click of a double click, which published a second story on Approve (2026-12-26), though the same page had just
/// been put right for an Approve that is refused. The scan reads text: it sees a button that a loop draws and whose press
/// writes, or is handed to the host, and asks for the mark. It does not see what the answer moves, which the lists below say,
/// nor a button drawn by a component that each row has of its own, as a poll's Archive, or by a fragment, as a chapter's read
/// mark, one that writes through a class instead of an interface, as a draft's Discard, or a form on an account page. Tier: Unit.
/// </summary>
public class SingleClickTests
{
    private static readonly Dictionary<string, string> NeedingNoMark = new()
    {
        ["GroupFolderManagementPage.razor HandleRenameAsync"] = "the folder stays, and its Rename, which stores nothing, takes the place of Save",
        ["ManualTreeCanvas.razor OnNodeClicked.InvokeAsync"] = "stores nothing: it opens the node",
        ["ModSpotlightPage.razor RevokeAsync"] = "the slot stays, revoked",
        ["SavedTagSelectionLoadFlyoutInner.razor OverwriteTagsAsync"] = "its menu closes over buttons that store nothing",
        ["SavedTagSelectionLoadFlyoutInner.razor SaveRenameAsync"] = "the next selection moves up, whose buttons store nothing",
        ["SavedTagSelectionLoadFlyoutInner.razor TogglePublicAsync"] = "its menu closes over buttons that store nothing",
        ["TagDirectorySection.razor OnDeleteTag.InvokeAsync"] = "stores nothing: it opens a dialog",
        ["TagDirectorySection.razor OnEditTag.InvokeAsync"] = "stores nothing: it opens a dialog",
    };

    // A double click on these still acts on another row too, each with when.
    private static readonly Dictionary<string, string> StillLackingTheMark = new()
    {
        ["AddToCustomListMenuInner.razor ToggleMembershipAsync"] = "the list was deleted meanwhile and goes",
        ["GroupFolderManagementPage.razor HandleSwapAsync"] = "the folder that took its place is moved back",
        ["ModReportsPage.razor ClaimAsync"] = "the report was settled meanwhile and goes",
        ["ProfilePage.razor HandleCopyTagSelectionAsync"] = "the selection was made private meanwhile and goes",
        ["SeriesCreateEditPage.razor HandleSwapAsync"] = "the story that took its place is moved back",
        ["StoryPropertiesForm.razor OnRequestLinkVerification.InvokeAsync"] = "the link was removed meanwhile and goes",
    };

    [Fact]
    public void EveryButtonThatWritesInARowIsMarkedOrListed() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => UnmarkedButtons(f.Text).Select(press => $"{f.Name} {press}")).Distinct()
            .Should().BeEquivalentTo(NeedingNoMark.Keys.Concat(StillLackingTheMark.Keys),
                "a double click's second click lands on what the first one's answer brought under the pointer");

    [Theory]
    [InlineData("TheCanalaveLibrary.SharedUI", "ChapterList.razor", "ToggleReadAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "ChapterList.razor", "MarkAllAsync(true)")]
    [InlineData("TheCanalaveLibrary.SharedUI", "CustomListPage.razor", "RemoveStoryAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "DraftAutosave.razor", "DiscardAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "DraftAutosave.razor", "RestoreAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "PollView.razor", "\"ToggleArchiveAsync\"")]
    [InlineData("TheCanalaveLibrary.SharedUI", "RecommendationCard.razor", "OnToggleHighlight.InvokeAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "RecommendationCard.razor", "OnUnblock.InvokeAsync(")]
    [InlineData("TheCanalaveLibrary.Server", "Passkeys.razor", "value=\"delete\"")]
    public void AButtonTheScanPassesOverIsMarked(string project, string file, string press) =>
        Regex.Matches(UncaughtRefusalTests.Sources(project, file).Single().Text, @"(?s)<button\b.*?</button>").Select(b => b.Value)
            .Should().ContainSingle(b => b.Contains(press)).Which.Should().Contain("data-single-click");

    [Theory]
    [InlineData("<button @onclick=\"() => TakeAsync(item)\">Take</button>", true)]
    [InlineData("<button data-single-click @onclick=\"() => TakeAsync(item)\">Take</button>", false)]
    [InlineData("<li><button class=\"a\" disabled=\"@(_busy)\" @onclick=\"() => TakeAsync(item)\">Take</button></li>", true)]
    [InlineData("<button @onclick=\"() => OnTake.InvokeAsync(item)\">Take</button>", true)]
    [InlineData("<button @onclick=\"() => TakeAndCloseAsync(item)\">Take</button>", true)]
    [InlineData("<button @onclick=\"() => Open(item)\">Open</button>", false)]
    [InlineData("<button @onclick=\"() => _open = item\">Open</button>", false)]
    [InlineData("<button data-single-click @onclick=\"() => TakeAsync(item)\">Take</button><button @onclick=\"() => OnTake.InvokeAsync(item)\">Take</button>", true)]
    public void TheScanSeesAnUnmarkedButton(string row, bool found) =>
        UnmarkedButtons($$"""
            @inject IThings Things
            <button @onclick="() => TakeAsync(_first)">Take the first</button>
            @foreach (Item item in Items.Where(i => i.IsShown)) { {{row}} }
            @code {
                private void Open(Item item) => _open = item;

                private async Task TakeAndCloseAsync(Item item)
                {
                    await TakeAsync(item);
                    _open = null;
                }

                private Task TakeAsync(Item item) => RunAsync("Taking", async () => await Things.TakeAsync(item.Id));
            }
            """).Any().Should().Be(found);

    // What a press calls, for each button a loop draws that has no mark and whose press writes or goes to the host.
    private static IEnumerable<string> UnmarkedButtons(string source)
    {
        (_, string services, List<(string Name, string Body)> methods) = UncaughtRefusalTests.Component(source);
        Regex writing = StaleRowRefusalTests.Reaching(methods, $@"\b(?:{services})\.(?!Get|Search|Find|Invoke)\w+Async\(");

        foreach (Match loop in Regex.Matches(source, @"\b(?:foreach|for) \([^\n]*\)\s*(?={)"))
        {
            int open = loop.Index + loop.Length;
            foreach (Match button in Regex.Matches(source[open..UncaughtRefusalTests.BlockEnd(source, open)], @"(?s)<button\b.*?</button>"))
                if (!button.Value.Contains("data-single-click")
                    && Regex.Match(button.Value, @"@onclick=""(?:\(\) => )?([\w.]+)").Groups[1].Value is var press
                    && (press.EndsWith(".InvokeAsync") || writing.IsMatch(press + "(")))
                    yield return press;
        }
    }
}
