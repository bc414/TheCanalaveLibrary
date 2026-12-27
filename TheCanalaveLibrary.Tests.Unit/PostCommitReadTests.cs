using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// No write reads after its commit what it answers with, unless it catches the read's failure: on its own, that failure
/// reached the caller as the failure of a write that was stored, so a message was sent twice and a like that was stored
/// was shown as not given. The counters and the notifications after a commit had been held before
/// (<see cref="PostCommitCounterTests"/>) while these reads still did it. What the answer needs is read before the write,
/// comes from its own statement or transaction, or is left out of the answer. What the answers then say is
/// <c>AnswerReadFailureTests</c>' (Integration). Not seen: a write that commits by a save or a statement outside
/// <c>WriteTransaction</c>, a read in a helper that is not named as one, and what an endpoint reads after its service.
/// Tier: Unit.
/// </summary>
public class PostCommitReadTests
{
    /// <summary>The writes that do, all of them right as they are.</summary>
    private static readonly string[] Exceptions =
    [
        // The row each stores is empty, and what the member pressed is stored after the read.
        "ServerUserStoryInteractionWriteService.cs EnsureDatePartitionAsync",
        "ServerUserStoryInteractionWriteService.cs EnsureRowAsync",
        // Read only where the statement stored nothing, to tell why.
        "NotificationSettingUpsert.cs UnsubscribeAsync",
        "ServerExternalVerificationWriteService.cs DecideAccountAsync",
        "ServerExternalVerificationWriteService.cs RequestLinkVerificationAsync",
        "ServerExternalVerificationWriteService.cs SubmitAccountForVerificationAsync",
        "ServerFollowingWriteService.cs FollowAsync",
        "ServerFollowingWriteService.cs VouchAsync",
        "ServerStoryAcknowledgmentWriteService.cs AnswerAsync",
        "ServerStoryLineageWriteService.cs AnswerAsync",
    ];

    [Fact]
    public void WhatAnAnswerNeeds_IsNotReadAfterTheCommit() =>
        Directory.EnumerateFiles(Path.Combine(BareTransactionTests.RepoRoot(), "TheCanalaveLibrary.Server"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin|Migrations)[\\/]"))
            .SelectMany(f => ReadersIn(File.ReadAllText(f)).Select(member => $"{Path.GetFileName(f)} {member}"))
            .Should().BeEquivalentTo(Exceptions);

    [Theory]
    [InlineData("await WriteTransaction.RunAsync(db, async () => { await db.SaveChangesAsync(); }); return await db.Rows.Where(r => r.Id == id).Select(r => new { r.Name }).SingleAsync();", true)]
    [InlineData("int n = await WriteTransaction.RunAsync<int>(db, () => StoreAsync()); Row? row = await GetRowAsync(id);", true)]
    [InlineData("try { n = await WriteTransaction.RunAsync(db, () => StoreAsync()); } catch (Exception ex) when (IsGone(ex)) { throw; } return await db.Rows.CountAsync();", true)]
    [InlineData("Row? row = await GetRowAsync(id); await WriteTransaction.RunAsync(db, () => StoreAsync());", false)]
    [InlineData("return await WriteTransaction.RunAsync(db, async () => { await StoreAsync(); return await db.Rows.CountAsync(); });", false)]
    [InlineData("await WriteTransaction.RunAsync(db, () => StoreAsync()); int? n = await PostCommitCounter.ReadAsync(logger, name, id, () => db.Rows.CountAsync());", false)]
    [InlineData("await WriteTransaction.RunAsync(db, () => StoreAsync()); try { row = await GetRowAsync(id); } catch (Exception ex) { logger.LogWarning(ex, $\"{id}\"); }", false)]
    [InlineData("await WriteTransaction.RunAsync(db, () => StoreAsync()); // await GetRowAsync(id);", false)]
    public void TheScanSeesAReadAfterTheCommit_AndNotOneBeforeItOrThatIsHeld(string body, bool found) =>
        ReadersIn($"class C\n{{\n    public async Task WriteAsync(int id)\n    {{\n        {body}\n    }}\n}}").Should().Equal(found ? ["WriteAsync"] : []);

    private static IEnumerable<string> ReadersIn(string source)
    {
        const string arguments = @"\((?>[^()]+|(?<open>\()|(?<-open>\)))*(?(open)(?!))\)";
        source = Regex.Replace(source, "//.*", "");
        source = Regex.Replace(source, @"\b(?:PostCommitCounter\.\w+|NotifyBestEffortAsync)" + arguments, "");
        source = Regex.Replace(source, @"\bWriteTransaction\.\w+(?:<[^=;]*?>)?" + arguments, "COMMITTED");
        // A block whose every failure is caught holds what is in it.
        source = Regex.Replace(source, @"\btry\s*\{(?>[^{}]+|(?<open>\{)|(?<-open>\}))*(?(open)(?!))\}(?=\s*catch \(Exception(?: \w+)?\)\s*\{)", "");
        return Regex.Split(source, @"\r?\n(?=    (?:public|private|internal|protected)\b)").Skip(1)
            .Where(member => Regex.IsMatch(member, @"\bCOMMITTED\b[\s\S]*?\bawait\b[^;]*?"
                + @"(?:\.(?:Find|First|Single|Any|All|Count|LongCount|Max|Min|Sum|To(?:List|Array|Dictionary|HashSet))(?:OrDefault)?Async|\b(?:Get|Build|Read|Load|Find)\w*Async)\("))
            .Select(member => Regex.Match(member, @"(\w+)(?:<\w+>)?\(").Groups[1].Value);
    }
}
