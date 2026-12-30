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

    private static Task<StoryCard> TypeInTheFirstCardsMenuAsync(AnswerDesk desk, IRenderedComponent<DynamicComponent> cut) =>
        TypeInACardsMenuAsync(desk, cut, 0);

    private static async Task<StoryCard> TypeInACardsMenuAsync(AnswerDesk desk, IRenderedComponent<DynamicComponent> cut, int nth)
    {
        await cut.FindAll("[aria-label='Story options']")[nth].ClickAsync(new());
        cut.Find("[aria-label='Add to list']").Click();
        await desk.SettleAsync();
        cut.Find("[aria-label='New list']").Click();
        cut.Find("[aria-label='New list name']").Input("Half typed");
        return cut.FindComponents<StoryCard>()[nth].Instance;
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

    // ── The tree search, whose three tabs empty their results at the press that asks for others: with the keyboard, from
    // the open menu on, since the mouse closes it first ──

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnotherTreeSearch_LeavesTheCard_ThoughItFails(bool fails)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenATreeSearchAsync(desk);
        StoryCard card = await TypeInTheFirstCardsMenuAsync(desk, cut);
        desk.HoldNext(nameof(ITreeSearchReadService.SearchAsync), fails ? new TimeoutException() : null);

        cut.Find("#tsc-sort").Change("1"); // finds other stories
        cut.FindComponent<TreeSearchControls>().FindButton("Apply").Click();
        await desk.SettleAsync();

        AssertStaysOpen(cut, card);
        cut.FindComponents<StoryCard>().Should().ContainSingle();
        cut.Markup.Should().Contain("Loading…");
        await desk.ReleaseAsync();

        AssertStaysOpen(cut, card);
        cut.FindComponents<StoryCard>().Should().HaveCount(fails ? 2 : 3, "the stories found before come back where the search fails");
        cut.Markup.Contains(ExceptionPresenter.GenericMessage).Should().Be(fails);
        cut.Markup.Should().NotContain("Loading…");
        await CloseMenuAsync(cut);

        cut.FindComponents<StoryCard>().Should().HaveCount(2);
        cut.FindComponents<StoryCard>().Any(c => c.Instance == card).Should().Be(fails);
    }

    [Fact]
    public async Task AMoveToAnotherRootOfTheTreeSearch_TakesTheCard()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenATreeSearchAsync(desk);
        await TypeInTheFirstCardsMenuAsync(desk, cut);

        AnswerDesk.Move(cut, new Route { ["UserId"] = Entity - 1, ["StoryId"] = null });

        cut.FindComponents<StoryCard>().Should().BeEmpty();
        await desk.SettleAsync();
        cut.FindComponents<StoryCard>().Should().HaveCount(2);
    }

    private static async Task<IRenderedComponent<DynamicComponent>> OpenATreeSearchAsync(AnswerDesk desk)
    {
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(TreeSearchPage), new Route { ["UserId"] = Entity, ["StoryId"] = null });
        await desk.SettleAsync();
        cut.FindComponents<StoryCard>().Should().HaveCount(2);
        return cut;
    }

    /// <summary>The card is one of each section's in turn: two each of recommended, favorited, authored and vouched-for
    /// stories.</summary>
    [Theory]
    [InlineData("a connection type", 0)]
    [InlineData("a filter", 3)]
    [InlineData("a node", 0)]
    [InlineData("Reset", 5)]
    [InlineData("Show more", 6)]
    public async Task WhateverExploreIsAskedFor_LeavesTheCard(string ask, int nth)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ExploreTab),
            new Route { ["RootUser"] = new UserCardDto(Entity, "Root", null, null, []), ["CurrentUserId"] = AnswerDesk.Viewer });
        await desk.SettleAsync();
        cut.FindComponent<StoryDeck>().FindAll("button").First(b => b.TextContent.Trim() == "+ Add to tree").Click(); // a story's node
        cut.FindComponents<StoryCard>().Should().HaveCount(8);
        StoryCard card = await TypeInACardsMenuAsync(desk, cut, nth);
        bool listedAgain = ask is "a connection type" or "Reset";
        string read = ask == "a node" ? nameof(IManualTreeSearchReadService.GetStoryNeighborsAsync) : nameof(IManualTreeSearchReadService.GetUserNeighborsAsync);
        if (!listedAgain) desk.Answers[read] = new ManualTreeNeighborsDto(); // no section, as of a member hidden since
        desk.HoldNext(read);

        switch (ask)
        {
            case "a connection type": cut.FindComponent<ManualTreeEdgeToggles>().Find("input").Change(false); break;
            case "a filter": cut.Find("#explore-apply-filters").Click(); break;
            case "a node": Raise<ManualTreeCanvas>(c => c.OnNodeClicked.InvokeAsync(c.Root.Children[0]))(cut); break;
            case "Reset": Press("Reset")(cut); break;
            default: cut.FindAll("button").First(b => b.TextContent.Trim().StartsWith(ask)).Click(); break;
        }
        await desk.SettleAsync();

        AssertStaysOpen(cut, card);
        if (ask != "Show more")
        {
            cut.FindComponents<StoryCard>().Should().ContainSingle();
            cut.Markup.Should().Contain("Loading connections…").And.NotContain("Add to tree", "the node it would be added to is another by then");
        }
        await desk.ReleaseAsync();

        AssertStaysOpen(cut, card);
        cut.FindComponents<StoryCard>().Should().HaveCount(listedAgain ? 8 : 1);
        await CloseMenuAsync(cut);

        cut.FindComponents<StoryCard>().Should().HaveCount(listedAgain ? 8 : 0);
        cut.FindComponents<StoryDeck>().Should().HaveCount(listedAgain ? 4 : 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnotherNodeOfADeepDive_AndItsReset_LeaveTheCard(bool reset)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(DeepDiveTab),
            new Route { ["RootStory"] = StoryListingTestSupport.MakeStory(Entity), ["CurrentUserId"] = AnswerDesk.Viewer });
        await desk.SettleAsync();
        StoryCard card = await TypeInTheFirstCardsMenuAsync(desk, cut);
        desk.HoldNext(reset ? nameof(IManualTreeSearchReadService.GetStoryNeighborsAsync) : nameof(IManualTreeSearchReadService.GetUserNeighborsAsync));

        if (reset) Press("Reset")(cut);
        else Raise<ManualTreeCanvas>(c => c.OnNodeClicked.InvokeAsync(c.Root.Children[0]))(cut);
        await desk.SettleAsync();

        desk.Held.Should().NotBeNull();
        AssertStaysOpen(cut, card);
        await desk.ReleaseAsync();

        AssertStaysOpen(cut, card);
        cut.FindComponents<UserCard>().Any().Should().Be(!reset, "the panel shows what the node is of, below the card");
        await CloseMenuAsync(cut);

        cut.FindComponents<StoryCard>().Should().HaveCount(reset ? 1 : 0);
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

    [Fact]
    public async Task AStoryThatIsGone_IsLeftOnceTheMenuOfARelatedStoryIsClosed()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAStoryAsync(desk);
        desk.HoldNext("SetChapterReadAsync", new KeyNotFoundException());
        MarkTheChapter(cut);
        StoryCard card = await TypeInTheFirstCardsMenuAsync(desk, cut);
        desk.Answers[nameof(IStoryReadService.GetStoryByIdAsync)] = null;

        await desk.ReleaseAsync();

        AssertStaysOpen(cut, card);
        cut.Find("[role=alert]").TextContent.Should().Contain(ExceptionPresenter.NotFoundMessage);
        cut.Markup.Should().NotContain("This story has been removed");
        await CloseMenuAsync(cut);

        cut.FindComponents<StoryCard>().Should().BeEmpty();
        cut.Find("[role=alert]").TextContent.Should().Contain(ExceptionPresenter.NotFoundMessage);
        cut.Markup.Should().Contain("This story has been removed");
    }

    private static readonly StoryDetailsDTO OthersStory = new() { StoryId = Entity, StoryTitle = "Title 7", AuthorId = 5 };

    private static async Task<IRenderedComponent<DynamicComponent>> OpenAStoryAsync(AnswerDesk desk)
    {
        desk.Answers[nameof(IStoryReadService.GetStoryByIdAsync)] = OthersStory;
        desk.Answers[nameof(IChapterReadService.GetChapterListAsync)] = new List<ChapterListEntryDto> { new(71, 1, "One", 1, true, null, false, 0f, []) };
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(StoryPage), new Route { ["StoryId"] = Entity });
        await desk.SettleAsync();
        return cut;
    }

    private static void MarkTheChapter(IRenderedComponent<DynamicComponent> cut) => cut.Find("[aria-label='Mark read or unread']").Click();

    [Theory]
    [InlineData("the read after a chapter's refusal", true)]
    [InlineData("the read after a recommendation's refusal", true)]
    [InlineData("the read after a chapter is marked", true)]
    [InlineData("the read after the story's own buttons have saved", true)]
    [InlineData("a read on its way before it was gone", false)]
    public async Task AStoryFoundThereAgain_StaysOnceTheMenuOfARelatedStoryIsClosed(string by, bool stays)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAStoryAsync(desk);
        await TypeInTheFirstCardsMenuAsync(desk, cut);
        async Task refuseAMarkAsync()
        {
            desk.RefuseNext("SetChapterReadAsync", new KeyNotFoundException());
            MarkTheChapter(cut);
            await desk.SettleAsync();
        }
        async Task refuseARecommendationAsync()
        {
            Raise<RecommendationSection>(s => s.OnStale.InvokeAsync())(cut);
            await desk.SettleAsync();
        }
        if (!stays)
        {
            desk.HoldNext(nameof(IStoryReadService.GetStoryByIdAsync));
            await refuseARecommendationAsync();
        }
        desk.Answers[nameof(IStoryReadService.GetStoryByIdAsync)] = null;
        await refuseAMarkAsync();

        desk.Answers[nameof(IStoryReadService.GetStoryByIdAsync)] = OthersStory;
        switch (by)
        {
            case "the read after a chapter's refusal": await refuseAMarkAsync(); break;
            case "the read after a recommendation's refusal": await refuseARecommendationAsync(); break;
            case "the read after a chapter is marked": MarkTheChapter(cut); break;
            case "the read after the story's own buttons have saved":
                Raise<UserStoryInteractionPanel>(p => p.OnStateSaved.InvokeAsync(UserStoryInteractionStateDto.AllFalse(Entity)))(cut);
                break;
            default: await desk.ReleaseAsync(); break;
        }
        await desk.SettleAsync();
        await CloseMenuAsync(cut);

        cut.Markup.Contains("This story has been removed").Should().Be(!stays);
        cut.FindComponents<StoryCard>().Any().Should().Be(stays);
        if (!stays) return;
        desk.Answers[nameof(IStoryReadService.GetStoryByIdAsync)] = null;
        await refuseARecommendationAsync();
        cut.Markup.Should().Contain("This story has been removed");
        cut.FindAll("[role=alert]").Should().BeEmpty("the mark's refusal went when the story was there again");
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

    // The keyboard reaches the banner while a menu is open.
    [Fact]
    public async Task AVouchsNoteTypedMeanwhile_IsGivenBackOnceTheMenuIsClosed()
    {
        await using AnswerDesk desk = new();
        desk.JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult("<p>A note.</p>");
        IRenderedComponent<DynamicComponent> cut = await OpenAuthoredWithUnfollowHeldAsync(desk);
        await TypeInTheFirstCardsMenuAsync(desk, cut);
        Press("Vouch")(cut);
        HideTheProfile(desk);
        await desk.ReleaseAsync();
        cut.Find("[role=dialog]").TextContent.Should().Contain("Submit vouch");

        await CloseMenuAsync(cut);

        AssertSaidToBeGone(cut);
        cut.Find("[role=dialog]").TextContent.Should().Contain("The note of your vouch was not saved.").And.Contain("A note.");
    }

    /// <summary>The menu closes before it calls back, and the page gives way at that.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReportInTheMenuOfACard_OpensItsDialog_ThoughItsGroupOrProfileIsGone(bool profile)
    {
        await using AnswerDesk desk = new();
        desk.Answers[nameof(IStoryReadService.GetListingsByIdsAsync)] = new[] { StoryListingTestSupport.MakeStory(Entity) };
        IRenderedComponent<DynamicComponent> cut;
        if (profile) cut = await OpenAuthoredWithUnfollowHeldAsync(desk);
        else
        {
            cut = desk.Open(typeof(GroupPage), new Route { ["GroupId"] = Entity });
            await desk.SettleAsync();
            desk.HoldNext(nameof(IGroupWriteService.LeaveAsync));
            Press("Leave")(cut);
        }
        await cut.Find("[aria-label='Story options']").ClickAsync(new());
        desk.NothingThere = true;
        await desk.ReleaseAsync();

        Press("Report")(cut);
        await desk.SettleAsync();

        cut.FindComponents<StoryCard>().Should().BeEmpty();
        cut.Find("[role=dialog]").TextContent.Should().Contain("Report Content");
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
