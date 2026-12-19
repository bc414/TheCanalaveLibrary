using Bunit;
using FluentAssertions;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>Render tests for <see cref="UserStatsBlock"/>'s words-written stat.</summary>
public class UserStatsBlockTests : BunitContext
{
    [Theory]
    [InlineData(999, "999")]
    [InlineData(1_234, "1.2k")]
    [InlineData(999_949, "999.9k")]
    [InlineData(999_950, "1.0M")]   // rounds to 1000.0k, so it reads in millions
    [InlineData(999_999, "1.0M")]
    [InlineData(1_500_000, "1.5M")]
    public void WordsWritten_IsShownInTheLargestUnitItReachesOnceRounded(long words, string expected)
    {
        IRenderedComponent<UserStatsBlock> cut = Render<UserStatsBlock>(p => p
            .Add(c => c.Stats, new UserStatsDto(0, words, 0, 0, 0, 0, 0, 0, 0, 0, 0)));

        cut.FindAll("span").First(s => s.TextContent.EndsWith(" words"))
            .QuerySelector("strong")!.TextContent.Should().Be(expected);
    }
}
