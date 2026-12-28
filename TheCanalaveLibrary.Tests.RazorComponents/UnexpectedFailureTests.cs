using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.LateAnswerTests;
using static TheCanalaveLibrary.Tests.RazorComponents.SecondPressTests;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// A control whose save or read fails for a reason the site has no message for says so on its page, which stays with
/// what was typed and picked. The custom lists' handlers caught the known refusals alone, so a server fault replaced
/// the page. The cases are the controls that save by themselves, and the lists' others. The Unit tier's
/// <c>UncaughtRefusalTests</c> finds the handler that forgets. Tier: RazorComponents (bUnit).
/// </summary>
public class UnexpectedFailureTests
{
    private static readonly Route List = new() { ["ListId"] = 7 };

    // Forty stories in a list, so that it has a second page to turn to.
    private static AnswerDesk Desk()
    {
        AnswerDesk desk = new();
        desk.Answers[nameof(ICustomListReadService.GetListStoryIdsAsync)] = Enumerable.Range(1, 40).ToList();
        return desk;
    }

    private static readonly Action<IRenderedComponent<DynamicComponent>> TurnThePage = cut =>
        cut.FindComponent<PaginationControls>().FindAll("button").Single(b => b.TextContent.Trim() == "2").Click();

    private static readonly Action<IRenderedComponent<DynamicComponent>> Sort = cut => cut.Find("#list-sort").Change("TitleAsc");

    public static TheoryData<Case> OfTheLists() =>
    [
        new(typeof(AddToCustomListMenu), new() { ["StoryId"] = 7 }, "GetMyListMembershipsAsync", Click("[aria-label='Add to list']")),
        new(typeof(CustomListPage), List, "DeleteListAsync", Raise<ConfirmDialog>(d => d.OnConfirm.InvokeAsync()), Press("Rename")),
        new(typeof(CustomListPage), List, "GetListStoryIdsAsync", Sort, Press("Rename")),
        new(typeof(CustomListPage), List, "GetListingsByIdsAsync", TurnThePage, Press("Rename")),
        new(typeof(MyListsPage), [], "DeleteListAsync", cut =>
        {
            Press("Delete")(cut);
            Raise<ConfirmDialog>(d => d.OnConfirm.InvokeAsync())(cut);
        }, Type("[aria-label='New list name']", "A list")),
    ];

    [Theory]
    [MemberData(nameof(SecondPressTests.Cases), MemberType = typeof(SecondPressTests), DisableDiscoveryEnumeration = true)]
    [MemberData(nameof(SecondPressTests.Creates), MemberType = typeof(SecondPressTests), DisableDiscoveryEnumeration = true)]
    [MemberData(nameof(OfTheLists), DisableDiscoveryEnumeration = true)]
    public async Task AnUnexpectedFailure_SaysSoOnThePage_WhichKeepsWhatItHeld(Case @case)
    {
        await using AnswerDesk desk = Desk();
        IRenderedComponent<DynamicComponent> cut = desk.Open(@case.Component, @case.Parameters);
        await desk.SettleAsync();
        foreach (Action<IRenderedComponent<DynamicComponent>> step in @case.Before)
        {
            step(cut);
            await desk.SettleAsync();
        }
        string[] held() =>
        [
            .. cut.FindAll("input, select, textarea").Select(field => $"{field.Id} {field.GetAttribute("value")}"),
            .. cut.FindComponents<StoryDeck>().Select(deck => $"page {deck.Instance.CurrentPage}"),
        ];
        string[] before = held();

        InvalidOperationException fault = new("A fault.");
        desk.RefuseNext(@case.Write, fault);
        @case.Act(cut);
        await desk.SettleAsync(); // throws what no handler caught

        cut.FindAll("[role='alert']").Should().ContainSingle().Which.TextContent.Should().Contain(ExceptionPresenter.GenericMessage);
        desk.Log.Entries.Should().Contain(e => e.Level == LogLevel.Error && ReferenceEquals(e.Exception, fault));
        before.Should().BeSubsetOf(held());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AListsFailedSortOrPage_SaysSoAtTheControlPressed_UntilTheNextTryIsRead(bool sorted)
    {
        await using AnswerDesk desk = Desk();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CustomListPage), List);
        await desk.SettleAsync();
        desk.RefuseNext("GetListingsByIdsAsync", new InvalidOperationException("A fault."));
        (sorted ? Sort : TurnThePage)(cut);
        await desk.SettleAsync();
        cut.FindAll("[role='alert']").Should().ContainSingle();
        cut.FindComponent<StoryDeck>().FindAll("[role='alert']").Should().HaveCount(sorted ? 0 : 1, "the deck holds the pager, below its cards, and not the sort menu");

        (sorted ? Sort : TurnThePage)(cut);
        await desk.SettleAsync();

        cut.FindAll("[role='alert']").Should().BeEmpty();
    }

    [Fact]
    public async Task AListsPageTurn_OvertakenByARemovalWhoseReloadFails_LeavesThePagerOnThePageShown()
    {
        await using AnswerDesk desk = Desk();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CustomListPage), List);
        await desk.SettleAsync();
        desk.HoldNext("GetListingsByIdsAsync");
        TurnThePage(cut);
        await desk.SettleAsync();
        cut.FindComponent<StoryDeck>().Instance.CurrentPage.Should().Be(2, "it is asked for");

        desk.RefuseNext("GetListDetailAsync", new InvalidOperationException("A fault."));
        Press("✕ Remove")(cut);
        await desk.SettleAsync();
        await desk.ReleaseAsync();

        cut.FindAll("[role='alert']").Should().ContainSingle().Which.TextContent.Should().Contain("Your action went through");
        cut.FindComponent<StoryDeck>().Instance.CurrentPage.Should().Be(1);
    }
}
