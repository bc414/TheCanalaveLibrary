using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// Every statement that adds to or takes from a counter runs in <c>PostCommitCounter.MoveAsync</c>, whose doc says
/// why: on its own, its failure reached the caller as the failure of a write that was stored, so a comment was posted
/// twice and a deleted chapter was said not to be. The notifications after a write had each been given a catch of
/// their own long before, while the counters beside them still held it. What a move that fails leaves behind is
/// <c>CounterFailureTests</c>' (Integration). Not seen: a counter set to a new total. A read made after a write is
/// <see cref="PostCommitReadTests"/>'. Tier: Unit.
/// </summary>
public class PostCommitCounterTests
{
    /// <summary>The files with such a statement outside it, once for each place, all of them right as they are:
    /// <c>AdjustActiveReportCountAsync</c>, which a resolve calls inside its transaction and a submission through
    /// <c>MoveAsync</c>.</summary>
    private static readonly string[] Exceptions = [.. Enumerable.Repeat("ServerModerationWriteService.cs", 5)];

    [Fact]
    public void ACounterIsMovedWhereItsFailureStops() =>
        Directory.EnumerateFiles(Path.Combine(BareTransactionTests.RepoRoot(), "TheCanalaveLibrary.Server"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin)[\\/]"))
            .SelectMany(f => Enumerable.Repeat(Path.GetFileName(f), BareIn(File.ReadAllText(f))))
            .Should().BeEquivalentTo(Exceptions);

    [Theory]
    [InlineData("await db.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Likes, r => r.Likes + 1));", 1)]
    [InlineData("await db.Rows.ExecuteUpdateAsync(s => s.SetProperty(\n    r => r.Likes,\n    r => r.Likes - delta));", 1)]
    [InlineData("await db.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Likes, r => r.Likes + delta < 0 ? 0 : r.Likes + delta));", 1)]
    [InlineData("await PostCommitCounter.MoveAsync(logger, nameof(Row.Likes), id, () => db.Rows.Where(r => r.Any()).ExecuteUpdateAsync(s => s.SetProperty(r => r.Likes, r => r.Likes + 1)));", 0)]
    [InlineData("await WriteTransaction.RunAsync(db, async () => { await db.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Likes, r => r.Likes + 1)); });", 0)]
    [InlineData("await db.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Published, r => r.Published ?? now));", 0)]
    [InlineData("// await db.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Likes, r => r.Likes + 1));", 0)]
    public void TheScanSeesABareMove_AndNotOneThatIsHeld(string line, int found) =>
        BareIn(line).Should().Be(found);

    private static int BareIn(string source)
    {
        source = Regex.Replace(source, "//.*", "");
        // Each PostCommitCounter.MoveAsync(...) goes, arguments and all, and so does each WriteTransaction.RunAsync(...),
        // which commits a move with the write it counts.
        source = Regex.Replace(source, @"(?:PostCommitCounter|WriteTransaction)\.\w+\((?>[^()]+|(?<open>\()|(?<-open>\)))*(?(open)(?!))\)", "");
        return Regex.Matches(source, @"SetProperty\(\s*\w+ => \w+\.(\w+),\s*\w+ => \w+\.\1 [+-]").Count;
    }
}
