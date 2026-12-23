using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// No file of the server writes a whole row back as it read it: that undoes whatever another request stored on the
/// row since, without a word. Identity's own user store did it, so a new password saved while a moderator banned the
/// account lifted the ban. A tracked save, an <c>ExecuteUpdate</c> and raw SQL store only the columns they name.
/// Tier: Unit.
/// </summary>
public class FullRowWriteTests
{
    [Fact]
    public void NoWrite_StoresAWholeRow() =>
        new[] { "*.cs", "*.razor" }
            .SelectMany(pattern => UncaughtRefusalTests.Sources("TheCanalaveLibrary.Server", pattern))
            .SelectMany(f => FullRowWrites(f.Text).Select(write => $"{f.Name}: {write}"))
            .Should().BeEmpty();

    [Theory]
    [InlineData("writeDb.Update(user);", true)]
    [InlineData("writeDb.Users.Update(user);", true)]
    [InlineData("writeDb.Stories.UpdateRange(stories);", true)]
    [InlineData("writeDb.Entry(user).State = EntityState.Modified;", true)]
    [InlineData("return await base.UpdateAsync(user, cancellationToken);", true)]
    [InlineData("await writeDb.Users.ExecuteUpdateAsync(set => set);", false)]
    [InlineData("await tags.UpdateAsync(tag);", false)]
    [InlineData("if (entry.State == EntityState.Modified) return;", false)]
    [InlineData("// writeDb.Update(user);", false)]
    public void TheScanSeesAFullRowWrite_AndNotAnother(string line, bool found) =>
        FullRowWrites(line).Any().Should().Be(found);

    private static IEnumerable<string> FullRowWrites(string source) =>
        Regex.Matches(UncaughtRefusalTests.WithoutComments(source),
            @"\.Update(?:Range)?\(|\bbase\.UpdateAsync\(|[^=!]=\s*EntityState\.Modified").Select(m => m.Value);
}
