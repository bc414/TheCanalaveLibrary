using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// Whoever shows a story's card hands it the viewer's marks: without them its buttons read as not pressed, and a mark the
/// viewer holds cannot be taken off there. The Community Spotlight left them out until 2026-09-30, and the story a tree
/// search starts from until 2026-12-23. Tier: Unit (it reads the source).
/// </summary>
public class StoryCardMarksTests
{
    [Fact]
    public void EveryStoryCard_IsGivenTheViewersMarks()
    {
        (string Name, string Text)[] sources = [.. UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")];

        sources.Where(f => Cards(f.Text).Any()).Select(f => f.Name).Should().Contain(["StoryDeck.razor", "TreeSearchPage.razor"], "the check still sees them");
        sources.Where(f => Unmarked(f.Text).Any()).Select(f => f.Name).Should().BeEmpty();
    }

    [Theory]
    [InlineData("<StoryCard Story=\"RootStory\" IsOwnStory=\"@IsOwnRootStory\" />", true)]
    [InlineData("<StoryDeck Stories=\"stories\" OnReport=\"@(id => OpenAsync(id))\"\n    EmptyMessage=\"None.\">", true)]
    [InlineData("<StoryCard Story=\"story\" UserStoryInteractionState=\"@StateFor(story.StoryId)\" />", false)]
    [InlineData("<StoryDeck Stories=\"stories\" OnReport=\"@(id => OpenAsync(id))\"\n    UserStoryInteractionStates=\"_states\" />", false)]
    [InlineData("@* <StoryCard Story=\"story\" /> *@", false)]
    public void TheScanSeesACardWithoutMarks(string source, bool unmarked) =>
        Unmarked(source).Any().Should().Be(unmarked);

    private static IEnumerable<string> Unmarked(string source) =>
        Cards(source).Where(card => !Regex.IsMatch(card, @"\sUserStoryInteractionStates?="));

    internal static IEnumerable<string> Cards(string source) =>
        Regex.Matches(Regex.Replace(source, @"(?s)@\*.*?\*@", ""), @"<Story(?:Card|Deck)\b(?:""[^""]*""|[^"">])*>").Select(m => m.Value);
}
