using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A server method that takes rows away and adds others by those it has read, or numbers them anew, locks a row first, so
/// that of two such saves at once the second goes by what the first stored. The forms had their locks (2026-12-24,
/// <see cref="SplitSaveTests"/>) while two votes of one member at once still stored the choices of both, or of neither, and
/// two moves of one story left it in no folder; the chapters' moves had theirs while a series' and a group's folders' mixed
/// two orders. Not seen: a method that has a method it calls read, remove or add, one that does it by <c>ExecuteDelete</c>
/// or SQL, or a lock taken after the rows were read. Tier: Unit.
/// </summary>
public class UnlockedReplacementTests
{
    [Fact]
    public void ASetReplacedByWhatWasRead_IsLockedFirst() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.Server", "*.cs")
            .SelectMany(f => ReplacingUnlocked(f.Text).Select(method => $"{f.Name} {method}"))
            .Should().BeEquivalentTo(
            [
                "ServerChapterWriteService.cs ShiftArcsForMoveAsync", // its caller holds the lock
            ], "two saves at once would each change the set by rows the other has changed");

    [Theory]
    [InlineData("db.Votes.Remove(old);\n        db.Votes.AddRange(picked);", true)]
    [InlineData("await db.Database.ExecuteSqlAsync($\"SELECT 1 FROM things FOR NO KEY UPDATE\");\n        db.Votes.Remove(old);\n        db.Votes.Add(picked);", false)]
    [InlineData("db.Votes.Remove(old); // then db.Votes.Add(picked)", false)]
    [InlineData("votes[i].SortOrder = i;", true)]
    [InlineData("await db.Votes.ExecuteUpdateAsync(s => s.SetProperty(v => v.SortOrder, last + 1));", true)]
    [InlineData("Vote vote = votes.First(v => v.SortOrder == 1);", false)]
    public void TheScanSeesAReplacementWithoutALock(string body, bool found) =>
        ReplacingUnlocked($$"""
            class Things
            {
                private async Task ReplaceAsync(int id)
                {
                    {{body}}
                    await db.SaveChangesAsync();
                }

                public Task AddAsync(Vote vote) => db.Votes.Add(vote);
            }
            """).Should().BeEquivalentTo(found ? ["ReplaceAsync"] : Array.Empty<string>());

    private static IEnumerable<string> ReplacingUnlocked(string source) =>
        Regex.Split(UncaughtRefusalTests.WithoutComments(source), @"(?m)^(?=    (?:public|private|protected|internal)\b[^\n=;]*\()")
            .Where(method => Regex.IsMatch(method, @"\.(?:SaveChanges|ExecuteUpdate)Async\(")
                && (Regex.IsMatch(method, @"\.Remove(?:Range)?\(") && Regex.IsMatch(method, @"\.Add(?:Range)?\(")
                    || Regex.IsMatch(method, @"\.\w*(?:Order|Index|Number)(?:\s*=(?![=>])|,)"))
                && !Regex.IsMatch(method, @"FOR (?:NO KEY )?UPDATE|\bLock\w+Async\("))
            .Select(method => Regex.Match(method, @"(\w+)(?:<\w+>)?\(").Groups[1].Value);
}
