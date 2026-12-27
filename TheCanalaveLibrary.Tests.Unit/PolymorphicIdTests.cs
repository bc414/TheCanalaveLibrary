using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// The id in a polymorphic <c>bigint</c> column becomes a table's <c>int</c> key in <c>PolymorphicId.ToIntKey</c>
/// alone. The notifications had that guard while the report services cut the id with a cast, so a report on story
/// 4294967298 was taken as one on story 2 and raised its count (2026-12-24). The scan knows such an id by its name,
/// <c>id</c> or one that ends in <c>EntityId</c>; under another name it is not seen. Tier: Unit.
/// </summary>
public class PolymorphicIdTests
{
    [Fact]
    public void OnlyToIntKeyCutsAPolymorphicId() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.Server", "*.cs")
            .Where(f => CutsAnId(f.Text)).Select(f => f.Name)
            .Should().Equal("PolymorphicId.cs");

    [Theory]
    [InlineData("await writeDb.Stories.SingleOrDefaultAsync(s => s.StoryId == (int)id);", true)]
    [InlineData("return exists ? (int?)id : null;", true)]
    [InlineData("var ids = rows.Select(r => (int)r.ReportedEntityId);", true)]
    [InlineData(".Select(c => (int?)c.StoryId)", false)] // an int made nullable
    [InlineData("// (int)id would take it for another row's", false)]
    public void TheScanSeesACutId_AndNotAnIntMadeNullable(string source, bool found) =>
        CutsAnId(source).Should().Be(found);

    private static bool CutsAnId(string source) =>
        Regex.IsMatch(UncaughtRefusalTests.WithoutComments(source), @"\(int\??\)\s*(?:\w+\.)*(?:id|\w*[eE]ntityId)\b");
}
