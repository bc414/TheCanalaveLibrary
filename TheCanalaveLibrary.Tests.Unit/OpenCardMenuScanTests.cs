using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A page that reads its stories again keeps a card whose menu is open, with what is typed in its Add to list: it draws its
/// cards in a StoryDeck, which holds such a card, and hears from the deck when the last menu has closed. The tree search's
/// three tabs did neither on 2026-12-27, after five other pages had been corrected the same day. What the scan cannot see is
/// a deck that is wired and still taken away; the pages there are have OpenCardMenuTests of the component tests for that.
/// Tier: Unit (it reads the source).
/// </summary>
public class OpenCardMenuScanTests
{
    [Fact]
    public void EveryPageOfStories_HearsOfItsCardsMenus()
    {
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => Unheard(f.Text).Select(_ => f.Name))
            .Should().BeEquivalentTo(
            [
                "BookshelvesPage.razor", // one deck, there whatever is read
                "SeriesPage.razor", // read once for a series
                "CommunitySpotlightDisplay.razor", // read once
                "TreeSearchPage.razor", // the root's card, which only a move to another root takes
            ], "another one draws its cards in a StoryDeck with OnMenusClosed and keeps that deck while it HasOpenMenu");
    }

    [Theory]
    [InlineData("<StoryCard Story=\"story\" OnUserStoryInteractionStateSaved=\"HandleStoryStateSavedAsync\" />", true)]
    [InlineData("<StoryDeck @ref=\"_deck\" Stories=\"@StoryItems\"\n    UserStoryInteractionStates=\"_states\">", true)]
    [InlineData("<StoryDeck @ref=\"_deck\" OnMenusClosed=\"StateHasChanged\"\n    Stories=\"@StoryItems\">", false)]
    [InlineData("<StoryCard Story=\"story\"\n    OnMenuToggled=\"open => HandleMenuToggled(story.StoryId, open)\" />", false)]
    public void TheScanSeesACardWhoseMenuNobodyHearsOf(string source, bool unheard) =>
        Unheard(source).Any().Should().Be(unheard);

    private static IEnumerable<string> Unheard(string source) =>
        StoryCardMarksTests.Cards(source).Where(card => !Regex.IsMatch(card, @"\sOnMenu(?:Toggled|sClosed)="));
}
