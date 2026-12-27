using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.LateAnswerTests;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// A story picked in a select is still picked once another action has had the list read again, unless it has left the list:
/// the select then shows that none is, and a page that went on holding it would send a story nobody sees. That the options
/// have the keys by which the browser keeps its own choice, the Unit tier's <c>UnkeyedRowTests</c> sees.
/// Tier: RazorComponents (bUnit).
/// </summary>
public class PickedStoryTests
{
    [Theory]
    [InlineData(typeof(SeriesCreateEditPage), "SeriesId", "#series-add-story", "Remove")]
    [InlineData(typeof(MyAcknowledgmentsPage), null, "#ack-story", "Accept")]
    [InlineData(typeof(MyStoryLineagesPage), null, "#lineage-source-story", "Approve")]
    public async Task AStoryPicked_OutlastsAnotherActionsReload_UnlessItIsGone(Type page, string? id, string select, string button)
    {
        await using AnswerDesk desk = new();
        void list(params int[] stories) =>
            desk.Answers[nameof(IStoryReadService.GetListingsByIdsAsync)] = stories.Select(s => StoryListingTestSupport.MakeStory(s)).ToArray();
        list(1, 2);
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, id is null ? [] : new Dictionary<string, object?> { [id] = 7 });
        await desk.SettleAsync();
        cut.Find(select).Change("2");

        list(2, 3);
        Press(button)(cut);
        await desk.SettleAsync();
        cut.Find(select).GetAttribute("value").Should().Be("2");

        list(3);
        Press(button)(cut);
        await desk.SettleAsync();
        cut.FindAll($"{select} option").Should().HaveCount(2);
        cut.Find(select).GetAttribute("value").Should().BeNull("the browser then shows that none is picked, and none is what is sent");
    }
}
