using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A SharedUI component stores what it has read only once it knows that nothing later was asked for meanwhile: answers do
/// not come in order, so a page turn is undone and a list just deleted is back. That was fixed in the loads of a page
/// (2026-12-22) while the tag directory, the chapters and arcs of a story, the menu of lists and the import still did it
/// (2026-12-24). The scan reads text: it sees an answer assigned straight to a field or a property, which leaves no place
/// to ask, as <c>PageLoader</c> and a count of the reads do. It sees neither an answer kept in a local and then stored
/// unasked, nor one that is older than a save the component has shown by itself, nor a box that an accepted save empties
/// whatever it holds; the RazorComponents tier's <c>LaterClickTests</c> holds those that have been wrong. Tier: Unit.
/// </summary>
public class UncountedReadTests
{
    private static readonly Dictionary<string, string> Accepted = new()
    {
        ["CommunitySpotlightDisplay.razor _states"] = "still wrong, for a mark saved from a card meanwhile",
        ["GroupAdminRescuePanel.razor (_members, _totalMembers)"] = "read again only after a refused assignment, and none can be sent before the first read",
        ["MessagesPage.razor _composePreset"] = "read once, as the page opens",
        ["ReportDialog.razor _reasons"] = "the same reasons whichever read brings them",
        ["SearchPage.razor _selection"] = "read once, as the page opens",
        ["SettingsPage.razor _reveals"] = "read once, as the page opens",
    };

    [Fact]
    public void NoReadIsStoredBeforeItIsAskedWhetherALaterOneHasBegun() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => ReadsStoredUnasked(f.Text).Select(field => $"{f.Name} {field}"))
            .Should().BeEquivalentTo(Accepted.Keys, "a read that can be asked for again goes through a PageLoader, or counts itself");

    [Theory]
    [InlineData("_things = await Things.GetAllAsync();", true)]
    [InlineData("Things = (await ThingService.GetAllAsync(1)).ToArray();", true)]
    [InlineData("(_things, _total) = await Things.GetPageAsync(1);", true)]
    [InlineData("_drafts = await ImportService.ResplitAsync(_parsed, strategy);", true)]
    [InlineData("_things ??= await Things.GetAllAsync();", false)]
    [InlineData("List<Thing> things = await Things.GetAllAsync();", false)]
    [InlineData("(Thing[] things, int total) = await Things.GetPageAsync(1);", false)]
    [InlineData("things = await Things.GetAllAsync();", false)]
    [InlineData("_state = await Things.SaveAsync(1);", false)]
    [InlineData("// _things = await Things.GetAllAsync();", false)]
    public void TheScanSeesAReadStoredUnasked(string statement, bool found) =>
        ReadsStoredUnasked($"@code {{\n        {statement}\n}}").Any().Should().Be(found);

    /// <summary>The fields and properties of a component to which a read's answer is assigned as it comes.</summary>
    private static IEnumerable<string> ReadsStoredUnasked(string source)
    {
        const string field = @"(?:_\w+|[A-Z]\w*)";
        return Regex.Matches(UncaughtRefusalTests.WithoutComments(source),
                $@"(?m)^\s*({field}|\({field}(?:, {field})*\)) = \(?await \w+\.(?:Get|Search|Find|Parse|Resplit)\w*Async\(")
            .Select(m => m.Groups[1].Value);
    }
}
