using System.Reflection;
using FluentAssertions;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A write that takes a chapter's number also takes chapter ids, since a number names another chapter once
/// another tab has moved or deleted one, and only ids let the server tell. A chapter moved from such a list was
/// the wrong one (2026-12-22), and after that was fixed an arc saved from one still covered the wrong chapters.
/// The check goes by name and sees that the ids are asked for, not that the service compares them. Tier: Unit.
/// </summary>
public class ChapterNumberWriteTests
{
    [Fact]
    public void EveryWriteThatTakesAChapterNumber_TakesChapterIdsToo()
    {
        List<MethodInfo> takingNumbers = [.. typeof(IChapterWriteService).Assembly.GetTypes()
            .Where(t => t.IsInterface && t.Name.EndsWith("WriteService"))
            .SelectMany(t => t.GetMethods())
            .Where(TakesANumber)];

        takingNumbers.Select(m => m.Name).Should().Contain(
            [nameof(IChapterWriteService.MoveChapterAsync), nameof(IStoryArcWriteService.UpdateArcAsync)], "the check still sees them");
        takingNumbers.Where(m => !TakesChapterIds(m)).Select(m => $"{m.DeclaringType!.Name}.{m.Name}").Should().BeEmpty();
    }

    [Theory]
    [InlineData(nameof(IWrites.ByNumber), true)]
    [InlineData(nameof(IWrites.ByDto), true)]
    [InlineData(nameof(IWrites.ByNumberAndId), false)]
    public void TheCheckSeesANumberAlone(string method, bool found)
    {
        MethodInfo write = typeof(IWrites).GetMethod(method)!;
        (TakesANumber(write) && !TakesChapterIds(write)).Should().Be(found);
    }

    private interface IWrites
    {
        Task ByNumber(int storyId, int fromNumber);
        Task ByDto(StoryArcDto dto);
        Task ByNumberAndId(int chapterId, int chapterNumber);
    }

    private static bool TakesANumber(MethodInfo write) => Inputs(write).Any(n => n.EndsWith("Number", StringComparison.OrdinalIgnoreCase));

    private static bool TakesChapterIds(MethodInfo write) => Inputs(write).Any(n => n.Contains("ChapterId", StringComparison.OrdinalIgnoreCase));

    /// <summary>The names of a write's parameters and of the properties of those that are Core types.</summary>
    private static IEnumerable<string> Inputs(MethodInfo write) =>
        write.GetParameters().SelectMany(p => p.ParameterType.Assembly == typeof(StoryArcDto).Assembly
            ? p.ParameterType.GetProperties().Select(property => property.Name)
            : [p.Name!]);
}
