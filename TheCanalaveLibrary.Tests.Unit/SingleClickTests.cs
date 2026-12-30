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
/// that hands itself to the host by a function instead of a callback, as a draft's Restore it, or a form on an account page.
/// <para>A second scan asks for the mark on a save whose refusal has the page read again and drop what can no longer be had:
/// a second press is accepted then, for what is left, and takes the refusal with it. A poll was stored so without an option,
/// a chapter without the rating picked for it (2026-12-26), as a vote and an approval had been before. It passes over a press
/// that hands something on, as a poll's Vote, unless that is the page's own id alone or what a field is bound to, as an open
/// rename box is, a button of a form or a dialog whose save is its host's, and a page that reads again by code of its own,
/// without <c>refused: true</c>, as <c>GroupAdminRescuePanel</c> does. Tier: Unit.</para>
/// </summary>
public class SingleClickTests
{
    private static readonly Dictionary<string, string> NeedingNoMark = new()
    {
        ["GroupFolderManagementPage.razor HandleRenameAsync"] = "the folder stays, and its Rename, which stores nothing, takes the place of Save",
        ["GroupFolderManagementPage.razor HandleSwapAsync"] = "the folders are keyed, and a second move is not sent while the first is on its way",
        ["ManualTreeCanvas.razor OnNodeClicked.InvokeAsync"] = "stores nothing: it opens the node",
        ["ModSpotlightPage.razor RevokeAsync"] = "the slots are keyed, and the one pressed stays, revoked",
        ["SavedTagSelectionLoadFlyoutInner.razor SaveRenameAsync"] = "the next selection moves up, whose buttons store nothing",
        ["SavedTagSelectionLoadFlyoutInner.razor TogglePublicAsync"] = "its menu closes over buttons that store nothing",
        ["TagDirectorySection.razor OnDeleteTag.InvokeAsync"] = "stores nothing: it opens a dialog",
        ["TagDirectorySection.razor OnEditTag.InvokeAsync"] = "stores nothing: it opens a dialog",
    };

    // What a second press does once the first one's refusal has had the page read again.
    private static readonly Dictionary<string, string> StoringNothingElse = new()
    {
        ["CustomListPage.razor CloneAsync"] = "asks for the same copy again, or finds the list gone",
        ["CustomListPage.razor SaveRenameAsync"] = "sends the same name again, or finds the list gone",
        ["GroupFolderManagementPage.razor HandleRenameAsync"] = "sends the same name again, or finds the folder gone",
        ["GroupPage.razor HandleJoinAsync"] = "finds the group gone",
        ["ModReportsPage.razor ResolveNoActionAsync"] = "sends the same again, or nothing where the report's panel has closed",
        ["ModReportsPage.razor SoftRemoveAsync"] = "sends the same again, or nothing where the report's panel has closed",
        ["ModSpotlightPage.razor GrantAsync"] = "asks for the same slot again",
        ["PollView.razor RetractVoteAsync"] = "withdraws the vote, as the first was to",
        ["SeriesCreateEditPage.razor HandleAddAsync"] = "sends the same story again, or nothing where it can no longer be added",
        ["TagAdoptionDetailPage.razor AdoptAllAsync"] = "nothing: the offer is gone",
    };

    [Fact]
    public Task TheScriptDropsWhatNobodyMeant() => ScriptTestPasses("single-click.test.mjs");

    /// <summary>Runs the test of a browser script, a file of this project, in node.</summary>
    internal static async Task ScriptTestPasses(string file)
    {
        string test = Path.Combine(BareTransactionTests.RepoRoot(), "TheCanalaveLibrary.Tests.Unit", file);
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

    [Fact]
    public void EveryButtonWhoseRefusalHasThePageReadAgainIsMarkedOrListed() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => UnmarkedReReading(f.Text).Select(press => $"{f.Name} {press}")).Distinct()
            .Should().BeEquivalentTo(StoringNothingElse.Keys,
                "a second press would store what the refusal tells of, and take it away before it is read");

    [Theory]
    [InlineData("TheCanalaveLibrary.SharedUI", "AccountActionPanel.razor", "ConfirmAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "MyAcknowledgmentsPage.razor", "HandleRequestAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "MyStoryLineagesPage.razor", "HandleRequestAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "BadgeSettingsForm.razor", "MoveUp(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "BadgeSettingsForm.razor", "MoveDown(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "BadgeSettingsForm.razor", "Hide(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "BadgeSettingsForm.razor", "Show(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "BlogPostPropertiesForm.razor", "type=\"submit\"")]
    [InlineData("TheCanalaveLibrary.SharedUI", "ChapterList.razor", "ToggleReadAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "ChapterPropertiesForm.razor", "type=\"submit\"")]
    [InlineData("TheCanalaveLibrary.SharedUI", "CustomListPage.razor", "RemoveStoryAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "DraftAutosave.razor", "RestoreAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "ImportReviewPanel.razor", "MergeIntoPrevious(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "ImportReviewPanel.razor", "Move(row, -1)")]
    [InlineData("TheCanalaveLibrary.SharedUI", "ImportReviewPanel.razor", "Move(row, +1)")]
    [InlineData("TheCanalaveLibrary.SharedUI", "ImportReviewPanel.razor", "_rows.Remove(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "MessageThread.razor", "OnToggleArchive.InvokeAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "PaginationControls.razor", "HandlePage(p)")]
    [InlineData("TheCanalaveLibrary.SharedUI", "PairingBuilder.razor", "RemovePairing(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "PollEditorForm.razor", "RemoveOption(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "PollEditorForm.razor", "\"SubmitAsync\"")]
    [InlineData("TheCanalaveLibrary.SharedUI", "PollView.razor", "SetArchivedAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "PollView.razor", "VoteAsync([.. Picked.Options]")]
    [InlineData("TheCanalaveLibrary.SharedUI", "RecommendationCard.razor", "OnToggleHighlight.InvokeAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "RecommendationCard.razor", "OnUnblock.InvokeAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "SavedTagSelectionLoadFlyoutInner.razor", "ApplyAsync(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "ShipFilter.razor", "RemoveShip(ship, excluded: false)")]
    [InlineData("TheCanalaveLibrary.SharedUI", "ShipFilter.razor", "RemoveShip(ship, excluded: true)")]
    [InlineData("TheCanalaveLibrary.SharedUI", "StoryPropertiesForm.razor", "ExternalLinks.Remove(")]
    [InlineData("TheCanalaveLibrary.SharedUI", "TagChip.razor", "OnRemove.InvokeAsync(")]
    [InlineData("TheCanalaveLibrary.Server", "ConfirmSubmit.razor", "type=\"submit\"")]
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

    [Theory]
    [InlineData("<button @onclick=\"SaveAsync\">Save</button>", true)]
    [InlineData("<button data-single-click @onclick=\"SaveAsync\">Save</button>", false)]
    [InlineData("<button @onclick=\"() => SaveNamedAsync(name)\">Save</button>", false)]
    [InlineData("<input @bind=\"box.Name\" /><button @onclick=\"() => SaveNamedAsync(box)\">Save</button>", true)]
    [InlineData("@{ int thingId = Thing.ThingId; }<button @onclick=\"() => SaveNamedAsync(thingId)\">Save</button>", true)]
    [InlineData("@{ int thingId = Thing.ThingId; }<button @onclick=\"() => SaveNamedAsync(thingId, name)\">Save</button>", false)]
    [InlineData("<button @onclick=\"LoadAsync\">Try again</button>", false)]
    public void TheScanSeesASaveWhoseRefusalHasThePageReadAgain(string button, bool found) =>
        UnmarkedReReading($$"""
            @page "/things/{ThingId:int}"
            @inject IThings Things
            {{button}}
            @code {
                private Task SaveAsync() => SaveNamedAsync(_picked);

                private async Task SaveNamedAsync(string? name)
                {
                    try { await Things.SaveAsync(name); }
                    catch (Exception ex) { _error = ex.Message; await ReloadAsync(); }
                }

                private Task ReloadAsync() => Loader.ReloadAsync(ReadAsync, refused: true);

                private Task LoadAsync() => Loader.ShowAsync(ReadAsync);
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

    // What a press calls, for each button that has no mark, whose press hands on nothing, the page's own id alone or what a
    // field is bound to, so that it sends what the page holds by then, and whose refusal has the page read again.
    private static IEnumerable<string> UnmarkedReReading(string source)
    {
        Regex rereading = StaleRowRefusalTests.Reaching(UncaughtRefusalTests.Component(source).Methods, "refused: true");
        string held = string.Join('|', Regex.Matches(source, @"@bind(?:-Value)?=""@?([a-z]\w*)\.").Select(m => m.Groups[1].Value).Append("(?!)"));
        return Regex.Matches(source, @"(?s)<button\b.*?</button>").Select(b => b.Value).Where(b => !b.Contains("data-single-click"))
            .Select(b => Regex.Match(b, $@"@onclick=""(?:\(\) => )?(\w+)(?:\((?:[^""]*\b(?:{held})\b[^""]*|{LatePressTests.OwnIds(source)})\))?""").Groups[1].Value)
            .Where(press => press.Length > 0 && rereading.IsMatch(press));
    }
}
