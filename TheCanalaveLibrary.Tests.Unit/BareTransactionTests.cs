using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// No <c>.cs</c> file of the server but <c>WriteTransaction</c> calls <c>BeginTransaction</c> or creates an
/// execution strategy to run one. A transaction begun under the strategy any other way is replayed when its
/// commit landed but the acknowledgement was lost, so the write is applied twice or answers an error. That was
/// fixed in three rounds (the deletes, the moderation resolves, then the approval, redemption and folder
/// delete) while four chapter and poll writes still held it, and those rounds' own checks, each reading a row,
/// still replayed a commit that was running. A transaction inside a raw SQL string (the discovery mart swaps)
/// is outside the scan. Tier: Unit.
/// </summary>
public class BareTransactionTests
{
    [Fact]
    public void OnlyWriteTransactionBeginsATransaction()
    {
        string server = Path.Combine(RepoRoot(), "TheCanalaveLibrary.Server");
        Directory.EnumerateFiles(server, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin)[\\/]") && BeginsATransaction(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .Should().Equal("WriteTransaction.cs");
    }

    [Theory]
    [InlineData("await using var tx = await writeDb.Database.BeginTransactionAsync();", true)]
    [InlineData("using var tx = connection.BeginTransaction();", true)]
    [InlineData("var strategy = writeDb.Database.CreateExecutionStrategy();", true)]
    [InlineData("// a bare BeginTransactionAsync throws under EnableRetryOnFailure", false)]
    [InlineData("await WriteTransaction.RunAsync(writeDb, async () => { });", false)]
    public void TheScanSeesABareTransaction_AndNotAComment(string line, bool found) =>
        BeginsATransaction(line).Should().Be(found);

    private static bool BeginsATransaction(string source) =>
        Regex.IsMatch(Regex.Replace(source, "//.*", ""), "BeginTransaction|CreateExecutionStrategy");

    internal static string RepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TheCanalaveLibrary.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("TheCanalaveLibrary.sln is not above the test output.");
    }
}
