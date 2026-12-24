using FluentAssertions;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// The state map the recommendation card's hosts keep: each update is a new map, a Read It Later
/// takes the re-read row, and one whose re-read misses the row is still marked.
/// </summary>
public class UserStoryInteractionStateMapTests
{
    private static readonly UserStoryInteractionStateDto Favorite1 =
        UserStoryInteractionStateDto.AllFalse(1) with { IsFavorite = true };
    private static readonly UserStoryInteractionStateDto Started2 =
        UserStoryInteractionStateDto.AllFalse(2) with { HasStarted = true };

    private static readonly IReadOnlyDictionary<int, UserStoryInteractionStateDto> States =
        new Dictionary<int, UserStoryInteractionStateDto> { [1] = Favorite1, [2] = Started2 };

    private static readonly IReadOnlyDictionary<int, UserStoryInteractionStateDto> NoRows =
        new Dictionary<int, UserStoryInteractionStateDto>();

    [Fact]
    public void With_ReplacesTheSavedStorysEntry_InANewMap()
    {
        UserStoryInteractionStateDto saved = UserStoryInteractionStateDto.AllFalse(1);

        IReadOnlyDictionary<int, UserStoryInteractionStateDto> next = States.With(saved);

        next.Should().NotBeSameAs(States, "the map the read service returns is read-only");
        next[1].Should().Be(saved);
        next[2].Should().Be(Started2);
        States[1].Should().Be(Favorite1);
        States.With(null).Should().BeSameAs(States);
    }

    [Fact]
    public void WithReadItLaterSaved_TakesTheRereadRow()
    {
        UserStoryInteractionStateDto row = UserStoryInteractionStateDto.AllFalse(1) with { HasStarted = true };

        States.WithReadItLaterSaved(1, new Dictionary<int, UserStoryInteractionStateDto> { [1] = row })[1]
            .Should().Be(row, "the server's row is taken as it is, over the map's entry");
    }

    [Fact]
    public void WithReadItLaterSaved_WithoutTheRow_MarksTheEntryLocally()
    {
        IReadOnlyDictionary<int, UserStoryInteractionStateDto> next = States.WithReadItLaterSaved(1, NoRows);
        next[1].Should().Be(Favorite1 with { IsReadItLater = true });
        next[2].Should().Be(Started2);

        States.WithReadItLaterSaved(3, NoRows)[3].Should().Be(
            UserStoryInteractionStateDto.AllFalse(3) with { IsReadItLater = true });
    }
}
