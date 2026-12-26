using System.Diagnostics;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// <c>single-click.js</c> drops the second click of a double click where it lands on something else than the first, and on
/// a button marked <c>data-single-click</c> on that same one too, so that a double click there counts once: one on Approve
/// published a second story (2026-12-26), though the same page had just been put right for an Approve that is refused. By
/// the mark <c>UnkeyedRowTests</c> also knows the button whose row needs a key. The scan reads text: it sees a button that
/// a loop draws and whose press writes, or is handed to the host, and asks for the mark. It does not see what the answer
/// moves, which the list below says, nor a button that writes nothing, as a poll option's Remove or a page's number, one
/// drawn by a component that each row has of its own, as a poll's Archive, or by a fragment, as a chapter's read mark, one
/// that writes through a class instead of an interface, as a draft's Discard, or a form on an account page. Tier: Unit.
/// </summary>
public class SingleClickTests
{
    private static readonly Dictionary<string, string> NeedingNoMark = new()
    {
        ["GroupFolderManagementPage.razor HandleRenameAsync"] = "the folder stays, and its Rename, which stores nothing, takes the place of Save",
        ["GroupFolderManagementPage.razor HandleSwapAsync"] = "the folders are keyed, and a second move is not sent while the first is on its way",
        ["ManualTreeCanvas.razor OnNodeClicked.InvokeAsync"] = "stores nothing: it opens the node",
        ["ModSpotlightPage.razor RevokeAsync"] = "the slots are keyed, and the one pressed stays, revoked",
        ["SavedTagSelectionLoadFlyoutInner.razor OverwriteTagsAsync"] = "its menu closes over buttons that store nothing",
        ["SavedTagSelectionLoadFlyoutInner.razor SaveRenameAsync"] = "the next selection moves up, whose buttons store nothing",
        ["SavedTagSelectionLoadFlyoutInner.razor TogglePublicAsync"] = "its menu closes over buttons that store nothing",
        ["TagDirectorySection.razor OnDeleteTag.InvokeAsync"] = "stores nothing: it opens a dialog",
        ["TagDirectorySection.razor OnEditTag.InvokeAsync"] = "stores nothing: it opens a dialog",
    };

    [Fact]
    public async Task TheScriptDropsWhatNobodyMeant()
    {
        string test = Path.Combine(BareTransactionTests.RepoRoot(), "TheCanalaveLibrary.Tests.Unit", "single-click.test.mjs");
        using Process node = Process.Start(new ProcessStartInfo("node", [test]) { RedirectStandardOutput = true })!;
        string report = await node.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromMinutes(1));
        await node.WaitForExitAsync();
        node.ExitCode.Should().Be(0, "{0}", report);
    }

    [Fact]
    public void EveryButtonThatWritesInARowIsMarkedOrListed() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => UnmarkedButtons(f.Text).Select(press => $"{f.Name} {press}")).Distinct()
            .Should().BeEquivalentTo(NeedingNoMark.Keys,
                "a double click's second click lands on what the first one's answer brought under the pointer");

    [Theory]
    [InlineData("TheCanalaveLibrary.SharedUI", "BadgeSettingsForm.razor", "MoveUp(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "BadgeSettingsForm.razor", "MoveDown(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "BadgeSettingsForm.razor", "Hide(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "BadgeSettingsForm.razor", "Show(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "ChapterList.razor", "ToggleReadAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "ChapterList.razor", "MarkAllAsync(true)")]
    [InlineData("TheCanalaveLibrary.SharedUI", "CustomListPage.razor", "RemoveStoryAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "DraftAutosave.razor", "DiscardAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "DraftAutosave.razor", "RestoreAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "ImportReviewPanel.razor", "MergeIntoPrevious(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "ImportReviewPanel.razor", "Move(row, -1)")]
    [InlineData("TheCanalaveLibrary.SharedUI", "ImportReviewPanel.razor", "Move(row, +1)")]
    [InlineData("TheCanalaveLibrary.SharedUI", "ImportReviewPanel.razor", "_rows.Remove(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "PaginationControls.razor", "HandlePage(p)")]
    [InlineData("TheCanalaveLibrary.SharedUI", "PairingBuilder.razor", "RemovePairing(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "PollEditorForm.razor", "RemoveOption(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "PollView.razor", "\"ToggleArchiveAsync\"")]
    [InlineData("TheCanalaveLibrary.SharedUI", "RecommendationCard.razor", "OnToggleHighlight.InvokeAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "RecommendationCard.razor", "OnUnblock.InvokeAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "SavedTagSelectionLoadFlyoutInner.razor", "ApplyAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "ShipFilter.razor", "RemoveShip(ship, excluded: false)")]
    [InlineData("TheCanalaveLibrary.SharedUI", "ShipFilter.razor", "RemoveShip(ship, excluded: true)")]
    [InlineData("TheCanalaveLibrary.SharedUI", "StoryPropertiesForm.razor", "ExternalLinks.Remove(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "TagChip.razor", "OnRemove.InvokeAsync(")]
    [InlineData("TheCanalaveLibrary.Server", "Passkeys.razor", "value=\"delete\"")]
    public void AButtonTheScanPassesOverIsMarkedOrKeyed(string project, string file, string press) =>
        Regex.Matches(UncaughtRefusalTests.Sources(project, file).Single().Text, @"(?s)<button\b.*?</button>").Select(b => b.Value)
            .Should().ContainSingle(b => b.Contains(press)).Which.Should().ContainAny("data-single-click", "@key=");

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
