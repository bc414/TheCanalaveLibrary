using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A server method that decides on a loaded row's status, or sets one, and then saves the row locks it before it loads
/// it: the second of two decisions at once would otherwise replace the first. A report's resolution took the lock and a
/// lineage link's approval named the status in its statement (2026-10-01), while a revision still put a recommendation
/// back to live as its story's author removed it, and an accepted credit replaced a declined one (2026-12-24). Not
/// seen: a state kept in a flag or a date, as a poll's and a chapter's are; a lock taken after the load; or a method
/// that hands the loaded row to another to be saved. Tier: Unit.
/// </summary>
public class UnlockedDecisionTests
{
    [Fact]
    public void AStatusDecidedOnALoadedRow_IsLockedFirst() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.Server", "*.cs").Where(f => f.Name != "DataSeeder.cs")
            .SelectMany(f => DecidingUnlocked(f.Text).Select(method => $"{f.Name} {method}"))
            .Should().BeEquivalentTo(
            [
                "ServerStoryWriteService.cs StoreNewStoryAsync", // it stores a new story
            ], "of two decisions at once, the second would replace the first");

    [Theory]
    [InlineData("if (thing.StatusId != Open) throw new Refused();\nthing.StatusId = Closed;", true)]
    [InlineData("if (wanted && thing!.Status is Status.Open) thing.IsPicked = true;", true)]
    [InlineData("thing.Status = Status.Closed;", true)]
    [InlineData("await db.Database.ExecuteSqlAsync($\"SELECT 1 FROM things FOR NO KEY UPDATE\");\nthing.Status = Status.Closed;", false)]
    [InlineData("Thing thing = await LockThingAsync(id);\nif (thing.StatusId != Open) throw new Refused();", false)]
    [InlineData("bool any = await db.Things.AnyAsync(t => t.StatusId == Open);", false)]
    [InlineData("// thing.Status = Status.Closed;", false)]
    public void TheScanSeesADecisionWithoutALock(string body, bool found) =>
        DecidingUnlocked($$"""
            class Things
            {
                public async Task CloseAsync(int id)
                {
                    {{body}}
                    await db.SaveChangesAsync();
                }
            }
            """).Should().BeEquivalentTo(found ? ["CloseAsync"] : Array.Empty<string>());

    private static IEnumerable<string> DecidingUnlocked(string source) =>
        SplitSaveTests.MethodsWhere(UncaughtRefusalTests.WithoutComments(source), method =>
            method.Contains(".SaveChangesAsync(")
            && !Regex.IsMatch(method, @"FOR (?:NO KEY )?UPDATE|\bLock\w+Async\(|LockSql\b")
            && Regex.Matches(method, @"(?<![\w.])([a-z]\w*)!?\.\w*Status(?:Id)?\s*(?:[!=]=|=(?![=>])|is\b)")
                .Any(use => !Regex.IsMatch(method, $@"\b{use.Groups[1].Value}\s*=>")));
}
