using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A write of one statement runs in a <c>WriteTransaction</c>, whose doc says why: every raw <c>ExecuteSql</c>, and
/// an <c>ExecuteUpdate</c>, <c>ExecuteDelete</c> or returned row whose value is used. On its own, a lost reply
/// refused a landed story rejection as already handled, left a new follower uncounted and unannounced, and marked
/// a chapter read without starting its story. The transactions and the saves had been fixed for the same lost
/// reply before (<see cref="BareTransactionTests"/>) while these still held it. A value is seen only where it is
/// awaited: a helper that hands its caller the task of an <c>ExecuteUpdate</c> or <c>ExecuteDelete</c> is not.
/// Tier: Unit.
/// </summary>
public class LoneStatementTests
{
    /// <summary>The files with such a statement outside one, once for each place, all of them right as they are.</summary>
    private static readonly string[] Exceptions =
    [
        // Called only inside its caller's WriteTransaction.
        "RecommendationAttribution.cs", "RecommendationAttribution.cs",
        "ReportLedger.cs", "ServerChapterWriteService.cs", "ServerFanonWriteService.cs", "ServerFanonWriteService.cs",
        "ServerPollWriteService.cs", "ServerPollWriteService.cs", "ServerSavedTagSelectionWriteService.cs", "ServerStoryWriteService.cs", "ServerStoryWriteService.cs",
        "ServerTagWriteService.cs", "SpotlightPlacementRelease.cs", "SpotlightPlacementRelease.cs",
        .. Enumerable.Repeat("TptDelete.cs", 10),
        // An ExecuteUpdate whose second run finds the same rows, so it answers as the first did: 0 means the row
        // is not there.
        "MessagingEmailEndpoints.cs", "ServerChapterWriteService.cs", "ServerFollowingWriteService.cs", "ServerMessagingWriteService.cs",
        "ServerUserSettingsService.cs", "ServerUserSettingsService.cs",
        // Run again by what drives it: the buffer takes a failed batch back, and the next daily pass recomputes
        // every counter.
        "ReadingProgressFlusher.cs", "UserActivityFlusher.cs", "ViewCountFlusher.cs",
        "CounterReconciler.cs", "CounterReconciler.cs", "UserStatRecalculator.cs", "UserStatRecalculator.cs",
        // The count goes to a log line and decides nothing.
        "NotificationCleanupSweeper.cs",
    ];

    [Fact]
    public void AWriteOfOneStatement_RunsInAWriteTransaction() =>
        Directory.EnumerateFiles(Path.Combine(BareTransactionTests.RepoRoot(), "TheCanalaveLibrary.Server"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin)[\\/]"))
            .SelectMany(f => Enumerable.Repeat(Path.GetFileName(f), LoneIn(File.ReadAllText(f))))
            .Should().BeEquivalentTo(Exceptions);

    [Theory]
    [InlineData("int n = await db.Rows.Where(r => r.Id == id).ExecuteDeleteAsync();", 1)]
    [InlineData("if (await db.Rows.ExecuteUpdateAsync(s => s) == 0) throw new Refused();", 1)]
    [InlineData("return await db.Database.ExecuteSqlAsync($\"DELETE FROM rows WHERE id = {id}\");", 1)]
    [InlineData("var gone = await db.Database.SqlQuery<bool>($\"DELETE FROM rows RETURNING kept\").ToListAsync();", 1)]
    [InlineData("List<int?> gone = await db.Database.SqlQuery<int?>($\"DELETE FROM rows RETURNING owner\").ToListAsync();", 1)]
    [InlineData("await db.Database.ExecuteSqlAsync($\"INSERT {id}\");", 1)]
    [InlineData("Task MarkAsync() => db.Database.ExecuteSqlAsync($\"INSERT {id}\");", 1)]
    [InlineData("int n = add ? await db.Database.ExecuteSqlAsync($\"INSERT {id}\") : -await db.Rows.ExecuteDeleteAsync();", 2)]
    [InlineData("int n = skip ? 0 : await db.Rows.ExecuteDeleteAsync();", 1)]
    [InlineData("if (exists && await db.Rows.ExecuteDeleteAsync() == 0) throw new Refused();", 1)]
    [InlineData("if (skip || await db.Rows.ExecuteUpdateAsync(s => s) == 0) return;", 1)]
    [InlineData("total = a + await db.Rows.ExecuteDeleteAsync();", 1)]
    [InlineData("Report(id, await db.Rows.ExecuteDeleteAsync());", 1)]
    [InlineData("int n = await WriteTransaction.RunAsync(db, () => db.Rows.Where(r => r.Any()).ExecuteDeleteAsync());", 0)]
    [InlineData("await WriteTransaction.RunAsync(db, async () => { int n = await db.Rows.ExecuteDeleteAsync(); });", 0)]
    [InlineData("await db.Rows.ExecuteDeleteAsync();", 0)]
    [InlineData("if (delta != 0) await db.Rows.ExecuteUpdateAsync(s => s);", 0)]
    [InlineData("long n = await db.Database.SqlQuery<long>($\"SELECT COUNT(*) FROM rows\").SingleAsync();", 0)]
    [InlineData("// int n = await db.Rows.ExecuteDeleteAsync();", 0)]
    public void TheScanSeesARawStatementAndAUsedValue_AndNotADiscardedOne(string line, int found) =>
        LoneIn(line).Should().Be(found);

    private static int LoneIn(string source)
    {
        source = Regex.Replace(source, "//.*", "");
        // Each WriteTransaction.RunAsync(...) goes, arguments and all.
        source = Regex.Replace(source, @"WriteTransaction\.\w+\((?>[^()]+|(?<open>\()|(?<-open>\)))*(?(open)(?!))\)", "");
        // A raw statement anywhere, or another awaited after anything that takes its value; the ';' and braces
        // bound the C# statement.
        return Regex.Matches(source,
            @"\.ExecuteSql\w*Async\(|(?:[=?(<>&|+*,!-]|\breturn|\?[^;{}]*:)\s*await\b[^;{}]*?\.(?:Execute(?:Update|Delete)Async|SqlQuery(?:Raw)?<\w+\??>)\((?!\s*\$?""+\s*SELECT)").Count;
    }
}
