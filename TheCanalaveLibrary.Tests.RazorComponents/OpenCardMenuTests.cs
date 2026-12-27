using System.Text.Json;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.LateAnswerTests;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// A story card's menu holds what is typed in its Add to list, so an answer that comes while it is open leaves the card,
/// whatever it does to the page: another sort's stories or a failure in their place, a group or a profile that is gone.
/// What the deck does by itself is in <see cref="StoryDeckTests"/>, a list's page in <see cref="SaveBroadcastTests"/>, the
/// strips under a story in <see cref="RelatedStoriesSectionTests"/>. Tier: RazorComponents (bUnit).
/// </summary>
public class OpenCardMenuTests
{
    private const int Entity = 7;

    private static async Task<StoryCard> TypeInTheFirstCardsMenuAsync(AnswerDesk desk, IRenderedComponent<DynamicComponent> cut)
    {
        await cut.Find("[aria-label='Story options']").ClickAsync(new());
        cut.Find("[aria-label='Add to list']").Click();
        await desk.SettleAsync();
        cut.Find("[aria-label='New list']").Click();
        cut.Find("[aria-label='New list name']").Input("Half typed");
        return cut.FindComponents<StoryCard>()[0].Instance;
    }

    private static void AssertStaysOpen(IRenderedComponent<DynamicComponent> cut, StoryCard card)
    {
        cut.FindComponents<StoryCard>().Should().Contain(c => c.Instance == card);
        cut.Find("[aria-label='New list name']").GetAttribute("value").Should().Be("Half typed");
    }

    private static Task CloseMenuAsync(IRenderedComponent<DynamicComponent> cut) => cut.Find("[data-flyout-catcher]").ClickAsync(new());

    /// <summary>The filter comes back by itself, with a sort of its own, once the first stories are in use.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheFilterDiscoverKeptOnTheDevice_LeavesTheCard_ThoughItsStoriesCannotBeRead(bool fails)
    {
        await using AnswerDesk desk = new();
        DiscoveryFilterSnapshot kept = new(null, [], [Entity], TagIncludeMode.And, [], [], [], DefaultSortOrder.DatePublished);
        desk.JSInterop.Setup<string?>("canalaveDeviceStore.load", SearchPage.FilterKey(AnswerDesk.Viewer))
            .SetResult(JsonSerializer.Serialize(kept, JsonSerializerOptions.Web));
        desk.HoldNext(nameof(ITagReadService.GetTagChipsByIdsAsync));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SearchPage), new Route());
        await desk.SettleAsync();
        cut.FindAll("button").Should().Contain(b => b.TextContent.Trim() == "Give me more", "the first stories came at random");
        StoryCard card = await TypeInTheFirstCardsMenuAsync(desk, cut);
        if (fails) desk.RefuseNext(nameof(IStoryReadService.GetListingsAsync), new TimeoutException());

        await desk.ReleaseAsync();

        AssertStaysOpen(cut, card);
        cut.FindComponents<StoryCard>().Should().HaveCount(fails ? 1 : 3);
        cut.Markup.Contains(ExceptionPresenter.GenericMessage).Should().Be(fails);
        cut.FindAll("button").Should().NotContain(b => b.TextContent.Trim() == "Give me more");
        await CloseMenuAsync(cut);

        cut.FindComponents<StoryCard>().Should().HaveCount(fails ? 0 : 2).And.NotContain(c => c.Instance == card);
        cut.FindComponents<StoryDeck>().Should().HaveCount(fails ? 0 : 1, "an empty one would say that no stories were found");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // and is shown again by the next read, before the menu is closed
    public async Task AGroupNoLongerTheViewersToSee_IsLeftOnceTheMenuIsClosed(bool backAgain)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(GroupPage), new Route { ["GroupId"] = Entity });
        await desk.SettleAsync();
        desk.HoldNext(nameof(IGroupWriteService.LeaveAsync));
        Press("Leave")(cut);
        StoryCard card = await TypeInTheFirstCardsMenuAsync(desk, cut);
        desk.Answers[nameof(IGroupReadService.GetByIdAsync)] = null;

        await desk.ReleaseAsync();

        AssertStaysOpen(cut, card);
        if (backAgain)
        {
            desk.Answers.Clear();
            Press("Leave")(cut);
            await desk.SettleAsync();
        }
        await CloseMenuAsync(cut);

        cut.FindComponents<StoryCard>().Any().Should().Be(backAgain);
        cut.FindComponents<ContentGateInterstitial>().Should().HaveCount(backAgain ? 0 : 1);
        desk.NotFounds.Should().Be(0);
    }

    private static Route Profile(string tab) => new() { ["UserId"] = Entity, ["Tab"] = tab };

    private static async Task<IRenderedComponent<DynamicComponent>> OpenAuthoredWithUnfollowHeldAsync(AnswerDesk desk)
    {
        desk.Answers[nameof(IFollowingReadService.GetRelationshipStateAsync)] = new UserRelationshipStateDto(true, true, false, 4);
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ProfilePage), Profile("authored"));
        await desk.SettleAsync();
        desk.HoldNext(nameof(IFollowingWriteService.UnfollowAsync));
        Press("Following")(cut);
        return cut;
    }

    private static void HideTheProfile(AnswerDesk desk)
    {
        desk.Answers[nameof(IUserProfileReadService.GetProfileHeaderAsync)] = null;
        desk.Answers[nameof(IUserProfileReadService.GetProfileAccessStateAsync)] = ProfileAccessState.Private;
    }

    private static void AssertSaidToBeGone(IRenderedComponent<DynamicComponent> cut)
    {
        cut.FindComponents<StoryCard>().Should().BeEmpty();
        cut.FindComponents<ProfileBanner>().Should().BeEmpty();
        cut.Markup.Should().Contain("This profile is private.");
        cut.Find("[role=alert]").TextContent.Should().Contain("Your action went through");
    }

    [Fact]
    public async Task AProfileHiddenMeanwhile_IsLeftOnceTheMenuIsClosed()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAuthoredWithUnfollowHeldAsync(desk);
        StoryCard card = await TypeInTheFirstCardsMenuAsync(desk, cut);
        HideTheProfile(desk);

        await desk.ReleaseAsync();

        AssertStaysOpen(cut, card);
        await CloseMenuAsync(cut);

        AssertSaidToBeGone(cut);
    }

    /// <summary>The menu goes with its tab, and what waited for it to close, or would, waits no longer.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AProfileHiddenMeanwhile_IsLeftAtAChangeOfTabUnderTheOpenMenu(bool changedBeforeTheAnswer)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAuthoredWithUnfollowHeldAsync(desk);
        await TypeInTheFirstCardsMenuAsync(desk, cut);
        async Task changeTabAsync()
        {
            AnswerDesk.Move(cut, Profile("blog"));
            await desk.SettleAsync();
        }

        if (changedBeforeTheAnswer) await changeTabAsync();
        HideTheProfile(desk);
        await desk.ReleaseAsync();
        if (!changedBeforeTheAnswer) await changeTabAsync();

        AssertSaidToBeGone(cut);
    }
}
