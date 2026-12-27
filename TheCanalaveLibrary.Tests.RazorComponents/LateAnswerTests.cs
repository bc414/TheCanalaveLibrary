using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// The answers <see cref="OvertakenLoadTests"/> does not see. A write made on one entity's page and answered once
/// the page shows another, whether accepted or refused, changes nothing there and sends the reader nowhere; a reply in
/// Messages, whose refusal is told in a notice, is <see cref="LateTextTests"/>'. A load
/// that a click starts within one component (a page of a list, a sort, a filter, a tree node) and that a later click
/// overtakes leaves what the later one alone would have. Each case holds one answer back at the
/// <see cref="AnswerDesk"/> and gives it out last. Tier: RazorComponents (bUnit).
/// </summary>
public class LateAnswerTests
{
    private const int LeftBehind = 6, Shown = 7;

    // ── A write answered after the move ─────────────────────────────────────────────

    public sealed record Write(Type Page, string Method, Func<int, Route> Route, Action<IRenderedComponent<DynamicComponent>> Click)
    {
        public override string ToString() => $"{Page.Name} {Method}";
    }

    public static TheoryData<Write> Writes() =>
    [
        new(typeof(BlogPostPage), nameof(IBlogPostWriteService.SetLikeAsync), Id("BlogPostId"), Press("♡")),
        new(typeof(GroupPage), nameof(IGroupWriteService.LeaveAsync), Id("GroupId"), Press("Leave")),
        new(typeof(GroupPage), nameof(IGroupWriteService.AddStoryAsync), Id("GroupId"), cut =>
        {
            Press("+ Add Story")(cut);
            Raise<StoryTitlePicker>(p => p.OnStorySelected.InvokeAsync(new StoryTitleSearchDto(1, "A story", "author")))(cut);
        }),
        new(typeof(GroupPage), nameof(IGroupWriteService.RemoveStoryAsync), Id("GroupId"), cut =>
        {
            Press("Remove from group")(cut);
            Press("Remove")(cut);
        }),
        new(typeof(GroupFolderManagementPage), nameof(IGroupWriteService.SwapFoldersAsync), Id("GroupId"), Press("↓")),
        new(typeof(GroupFolderManagementPage), nameof(IGroupWriteService.RenameFolderAsync), Id("GroupId"), cut =>
        {
            Press("Rename")(cut);
            Press("Save")(cut);
        }),
        new(typeof(GroupFolderManagementPage), nameof(IGroupWriteService.CreateFolderAsync), Id("GroupId"), cut =>
        {
            cut.Find("#new-folder-name").Input("A folder");
            Press("Create Folder")(cut);
        }),
        new(typeof(GroupFolderManagementPage), nameof(IGroupWriteService.DeleteFolderAsync), Id("GroupId"), cut =>
        {
            Press("Delete")(cut);
            Press("Delete folder")(cut);
        }),
        new(typeof(GroupCreateEditPage), nameof(IGroupWriteService.UpdateGroupAsync), Id("GroupId"), Press("Save Changes")),
        new(typeof(SeriesCreateEditPage), nameof(ISeriesWriteService.UpdateSeriesAsync), Id("SeriesId"), Press("Save Changes")),
        new(typeof(SeriesCreateEditPage), nameof(ISeriesWriteService.RemoveStoryAsync), Id("SeriesId"), Press("Remove")),
        new(typeof(SeriesCreateEditPage), nameof(ISeriesWriteService.SwapStoriesAsync), Id("SeriesId"), Press("↓")),
        new(typeof(SeriesCreateEditPage), nameof(ISeriesWriteService.AddStoryAsync), Id("SeriesId"), cut =>
        {
            IElement stories = cut.Find("#series-add-story");
            stories.Change(stories.QuerySelectorAll("option")[1].GetAttribute("value"));
            Press("Add")(cut);
        }),
        new(typeof(SeriesCreateEditPage), nameof(ISeriesWriteService.DeleteSeriesAsync), Id("SeriesId"), cut =>
        {
            Press("Delete this series")(cut);
            Press("Delete")(cut);
        }),
        new(typeof(CustomListPage), nameof(ICustomListWriteService.SetListVisibilityAsync), Id("ListId"), Press("Make public")),
        new(typeof(CustomListPage), nameof(ICustomListWriteService.RemoveStoryAsync), Id("ListId"), Press("✕ Remove")),
        new(typeof(CustomListPage), nameof(ICustomListWriteService.RenameListAsync), Id("ListId"), cut =>
        {
            Press("Rename")(cut);
            Press("Save")(cut);
        }),
        new(typeof(CustomListPage), nameof(ICustomListWriteService.DeleteListAsync), Id("ListId"),
            Raise<ConfirmDialog>(d => d.OnConfirm.InvokeAsync())),
        new(typeof(MessagesPage), nameof(IMessagingWriteService.SetArchivedAsync), Id("ConversationId"),
            Raise<MessageThread>(t => t.OnToggleArchive.InvokeAsync(true))),
        new(typeof(MessagesPage), nameof(IMessagingReadService.GetConversationThreadAsync), Id("ConversationId"),
            Raise<MessageThread>(t => t.OnLoadOlderMessages.InvokeAsync())),
        new(typeof(ModUsersPage), nameof(IModerationWriteService.ApplyAccountActionToUserAsync), Id("UserId"), cut =>
        {
            Press("Warn")(cut);
            Raise<AccountActionPanel>(p => p.OnConfirm.InvokeAsync(new("A reason", null)))(cut);
        }),
        new(typeof(ModUsersPage), nameof(IModerationWriteService.SetCanAutoApproveAsync), Id("UserId"), cut =>
        {
            Press("Restore auto-approve")(cut);
            cut.Find("#auto-approve-reason").Change("A reason");
            Press("Confirm")(cut);
        }),
        new(typeof(ProfilePage), nameof(ISavedTagSelectionWriteService.CopyPublicSelectionAsync),
            id => new() { ["UserId"] = id, ["Tab"] = "tag-selections" }, Press("Add to my filters")),
        new(typeof(ProfilePage), nameof(IFollowingWriteService.RemoveVouchAsync), id => new() { ["UserId"] = id, ["Tab"] = "lists" },
            Raise<ProfileBanner>(b => b.OnRemoveVouch.InvokeAsync(9))),
        new(typeof(TagAdoptionDetailPage), nameof(IFanonWriteService.AdoptAsync), Id("TagId"), Press("Adopt")),
    ];

    [Theory]
    [MemberData(nameof(Writes), DisableDiscoveryEnumeration = true)]
    public async Task AWriteAnsweredAfterTheMove_ChangesNothingThere(Write write)
    {
        await using AnswerDesk undisturbed = new();
        IRenderedComponent<DynamicComponent> direct = undisturbed.Open(write.Page, write.Route(Shown));
        await undisturbed.SettleAsync();

        foreach (Exception? refusal in new Exception?[] { null, new KeyNotFoundException(), new InvalidOperationException("A fault.") })
        {
            await using AnswerDesk desk = new();
            IRenderedComponent<DynamicComponent> cut = desk.Open(write.Page, write.Route(LeftBehind));
            await desk.SettleAsync();
            desk.HoldNext(write.Method, refusal);
            write.Click(cut);
            await desk.SettleAsync();
            desk.Held.Should().Be(write.Method, "the click asks for it");

            AnswerDesk.Move(cut, write.Route(Shown));
            await desk.SettleAsync();
            await desk.ReleaseAsync();

            string because = refusal is null ? "it was accepted on the page that was left" : $"it was refused on the page that was left ({refusal.GetType().Name})";
            AnswerDesk.Shows(cut).Should().Be(AnswerDesk.Shows(direct), because);
            desk.Navigation.History.Should().BeEmpty(because);
            if (refusal is not null)
                desk.Log.Entries.Should().Contain(e => ReferenceEquals(e.Exception, refusal), "no one is shown it, so the log is its only trace");
        }
    }

    // The page has come back to the profile by then, and has the other one's banner until its own is read, which may be
    // as it was before the removal: so it is read once more after it, and again where that fails.
    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 4)]
    public async Task AVouchsRemoval_AnsweredWhileItsProfileIsOpenedAnew_HasItsBannerReadOnceMore(bool fails, int reads)
    {
        await using AnswerDesk desk = new();
        Route profile(int id) => new() { ["UserId"] = id, ["Tab"] = "lists" };
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ProfilePage), profile(Shown));
        await desk.SettleAsync();
        string shown = AnswerDesk.Shows(cut);
        desk.HoldNext(nameof(IFollowingWriteService.RemoveVouchAsync));
        Raise<ProfileBanner>(b => b.OnRemoveVouch.InvokeAsync(9))(cut);
        AnswerDesk.Move(cut, profile(LeftBehind));
        await desk.SettleAsync();

        AnswerDesk.Move(cut, profile(Shown));
        if (fails) desk.RefuseNext(nameof(IUserProfileReadService.GetProfileHeaderAsync), new InvalidOperationException("A fault."));
        await desk.ReleaseAsync();

        AnswerDesk.Shows(cut).Should().Be(shown);
        desk.Calls.Count(c => c.StartsWith($"GetProfileHeaderAsync({Shown}")).Should().Be(reads);
    }

    // The next profile's banner is still being read when they come, and its own selections are read after it.
    [Fact]
    public async Task SelectionsReadAgainAfterARefusedCopy_AnsweredOnAnotherProfile_AreNotShownThere()
    {
        Route selections(int id) => new() { ["UserId"] = id, ["Tab"] = "tag-selections" };
        await using AnswerDesk undisturbed = new();
        IRenderedComponent<DynamicComponent> direct = undisturbed.Open(typeof(ProfilePage), selections(Shown));
        await undisturbed.SettleAsync();
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ProfilePage), selections(LeftBehind));
        await desk.SettleAsync();
        desk.RefuseNext(nameof(ISavedTagSelectionWriteService.CopyPublicSelectionAsync), new SavedTagSelectionValidationException(["Refused."]));
        desk.HoldNext(nameof(ISavedTagSelectionReadService.GetPublicSelectionsByUserAsync));
        Press("Add to my filters")(cut);
        await desk.SettleAsync();
        desk.Held.Should().NotBeNull();

        AnswerDesk.Move(cut, selections(Shown));
        await desk.ReleaseAsync();

        AnswerDesk.Shows(cut).Should().Be(AnswerDesk.Shows(direct));
    }

    // The cards are being read by then. Read once more after the refusal, and that read failing, there would be none.
    [Fact]
    public async Task ACopy_RefusedWhileItsTabIsOpenedAnew_LeavesThatReadToShowTheCards()
    {
        await using AnswerDesk desk = new();
        Route tab(string name) => new() { ["UserId"] = Shown, ["Tab"] = name };
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ProfilePage), tab("tag-selections"));
        await desk.SettleAsync();
        desk.HoldNext(nameof(ISavedTagSelectionWriteService.CopyPublicSelectionAsync), new SavedTagSelectionValidationException(["Refused."]));
        Press("Add to my filters")(cut);
        AnswerDesk.Move(cut, tab("lists"));
        await desk.SettleAsync();

        AnswerDesk.Move(cut, tab("tag-selections"));
        desk.RefuseNext(nameof(ISavedTagSelectionReadService.GetPublicSelectionsByUserAsync), new InvalidOperationException("A fault."));
        await desk.ReleaseAsync();

        cut.FindAll("button").Where(b => b.TextContent.Trim() == "Add to my filters").Should().HaveCount(2);
        cut.Find("[role='alert']").TextContent.Should().Contain("Refused.").And.NotContain("out of date");
    }

    [Theory]
    [InlineData(nameof(IReadingProgressWriteService.RecordProgressAsync))]
    [InlineData(nameof(IUserStoryInteractionWriteService.MarkStartedAsync))]
    public async Task AChapterReadToItsEnd_IsMarkedOnItsOwnStory_WhenTheReaderMovesOnMeanwhile(string held)
    {
        await using AnswerDesk desk = new();
        Route chapterOf(int story) => new() { ["StoryId"] = story, ["ChapterNumber"] = 1, ["VersionOrder"] = null };
        desk.Navigation.NavigateTo("/story/6/1?rec=5");
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ChapterReadingPage), chapterOf(LeftBehind));
        await desk.SettleAsync();
        ChapterReadingPage page = cut.FindComponent<ChapterReadingPage>().Instance;
        page.Chapter = page.Chapter! with { NextChapterNumber = null, StoryIsComplete = true }; // both marks are due at its end
        int chapterId = page.Chapter.ChapterId;
        desk.HoldNext(held);
        Raise<ChapterReadingPage>(p => p.OnScrollProgress(1f))(cut);
        await desk.SettleAsync();

        desk.Navigation.NavigateTo("/story/7/1");
        AnswerDesk.Move(cut, chapterOf(Shown));
        await desk.SettleAsync();
        await desk.ReleaseAsync();

        desk.Calls.Where(c => c.StartsWith("Mark")).Should().Equal(["MarkStartedAsync(6, 5)", $"MarkCompletedAsync(6, {chapterId})"]);
        desk.Calls.Should().NotContain(c => c.StartsWith("GetHelpfulPromptAsync"), "the page no longer shows that story");
    }

    [Theory]
    [InlineData(false, nameof(IChapterWriteService.UpdateChapterContentAsync))]
    [InlineData(true, nameof(IChapterReadService.GetChapterForEditAsync))] // where a save returns to is read after it
    public async Task ASavedChapter_AnsweredAfterTheAuthorOpenedAnother_TakesThemNowhere(bool published, string held)
    {
        await using AnswerDesk desk = new();
        Route chapter(int number) => new() { ["StoryId"] = Shown, ["ChapterNumber"] = number, ["VersionOrder"] = 1 };
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ChapterEditorPage), chapter(1));
        await desk.SettleAsync();
        ChapterEditorPage page = cut.FindComponent<ChapterEditorPage>().Instance;
        page.EditSource = page.EditSource! with { IsPublished = published };
        desk.HoldNext(held);
        cut.Find("form").Submit();
        await desk.SettleAsync();
        desk.Held.Should().Be(held);

        AnswerDesk.Move(cut, chapter(2));
        await desk.SettleAsync();
        await desk.ReleaseAsync();

        desk.Navigation.History.Should().ContainSingle("the move alone starts a new document").Which.Options.ForceLoad.Should().BeTrue();
    }

    // ── A load overtaken by a later one within the component ────────────────────────

    public sealed record Overlap(string Name, Type Component, Route Parameters, string Method,
        Action<IRenderedComponent<DynamicComponent>> First, Action<IRenderedComponent<DynamicComponent>> Second,
        Action<IRenderedComponent<DynamicComponent>>? Before = null)
    {
        public override string ToString() => $"{Component.Name} {Name}";
    }

    public static TheoryData<Overlap> Overlaps()
    {
        StoryFilterDto sorted(int pinned) => new() { Sort = DefaultSortOrder.DatePublished, IncludedTagIds = [pinned], RandomSeed = 1 };
        Action<IRenderedComponent<DynamicComponent>> page(int n) => Raise<StoryDeck>(d => d.OnPageChanged.InvokeAsync(n));
        Action<IRenderedComponent<DynamicComponent>> filter(StoryFilterDto f) => Raise<ResultsFilterPanel>(p => p.OnSearch.InvokeAsync(f));
        Action<IRenderedComponent<DynamicComponent>> exclude(params UserStoryInteractionTypeEnum[] kinds) =>
            Raise<UserStoryInteractionFilter>(f => f.OnChanged.InvokeAsync(kinds));
        Route bookshelf = new() { ["Tab"] = "favorites" };
        Route favorites = new() { ["UserId"] = Shown, ["Tab"] = "favorites" };
        Route list = new() { ["ListId"] = Shown };
        Route tree = new() { ["UserId"] = null, ["StoryId"] = Shown };
        Route tab = new() { ["RootUser"] = new UserCardDto(Shown, "Root", null, null, []), ["CurrentUserId"] = AnswerDesk.Viewer };
        void pick(IRenderedComponent<DynamicComponent> cut, int nth) =>
            cut.FindAll("button").Where(b => b.TextContent.Contains("by AuthorName")).ElementAt(nth).Click();
        // The pager goes while a page is read, but a circuit's browser has it for a round trip more.
        EventCallback<int> pager = default;
        Action<IRenderedComponent<DynamicComponent>> keepPager = cut => pager = cut.FindComponent<PaginationControls>().Instance.OnPageChanged;
        Action<IRenderedComponent<DynamicComponent>> keptPage(int n) => cut => _ = cut.InvokeAsync(() => pager.InvokeAsync(n));

        return
        [
            new("pages", typeof(GroupsPage), [], "GetListingsAsync", keptPage(2), keptPage(3), Before: keepPager),
            new("pages", typeof(NewsPage), [], "GetSiteAnnouncementsAsync", keptPage(2), keptPage(3), Before: keepPager),
            new("pages", typeof(BookshelvesPage), bookshelf, "GetListingsAsync", page(2), page(3)),
            new("a page's marks", typeof(BookshelvesPage), bookshelf, "GetStatesByStoryIdsAsync", page(2), page(3)),
            new("a page and a filter", typeof(BookshelvesPage), bookshelf, "GetListingsAsync", page(2), filter(sorted(1))),
            new("pages", typeof(ProfilePage), favorites, "GetListingsAsync", page(2), page(3)),
            new("a page's marks", typeof(ProfilePage), favorites, "GetStatesByStoryIdsAsync", page(2), page(3)),
            new("sorts", typeof(CustomListPage), list, "GetListStoryIdsAsync",
                cut => cut.Find("#list-sort").Change("TitleAsc"), cut => cut.Find("#list-sort").Change("TitleDesc")),
            new("filters", typeof(TreeSearchPage), tree, "SearchAsync", filter(sorted(1)), filter(sorted(2) with { Sort = DefaultSortOrder.Relevance })),
            new("filters", typeof(SearchPage), [], "GetListingsAsync", filter(sorted(1)), filter(sorted(2) with { Page = 1, Sort = DefaultSortOrder.Relevance })),
            new("a batch and a filter", typeof(SearchPage), [], "GetRandomBatchAsync", Press("Give me more"), filter(sorted(1))),
            new("a filter's tags", typeof(SearchPage), [], "GetTagChipsByIdsAsync", filter(sorted(1)), filter(sorted(2))),
            new("nodes", typeof(ExploreTab), tab, "GetUserNeighborsAsync", Node(0), Node(1)),
            new("nodes", typeof(DeepDiveTab), tab, "GetUserNeighborsAsync", Node(0), Node(1)),
            new("filters", typeof(RelatedStoriesSection), new() { ["StoryId"] = Shown, ["CurrentUserId"] = AnswerDesk.Viewer }, "GetAlsoFavoritedAsync",
                exclude(UserStoryInteractionTypeEnum.Favorite), exclude(UserStoryInteractionTypeEnum.Ignore)),
            new("pages", typeof(CommentSection), new() { ["GroupId"] = Shown, ["CurrentUserId"] = AnswerDesk.Viewer }, "GetGroupCommentsAsync",
                Raise<PaginationControls>(p => p.OnPageChanged.InvokeAsync(2)), Raise<PaginationControls>(p => p.OnPageChanged.InvokeAsync(3))),
            new("the resolved box", typeof(ModReportsPage), [], "GetReportQueueAsync",
                cut => cut.Find("input[type=checkbox]").Change(true), cut => cut.Find("input[type=checkbox]").Change(false)),
            new("sorts", typeof(SavedTagSelectionLoadFlyout), [], "GetMySelectionsAsync",
                cut => { Press("Load saved")(cut); cut.Find("select").Change("2"); },
                cut => { if (cut.FindAll("select").Count == 0) Press("Load saved")(cut); cut.Find("select").Change("3"); }),
            new("the cards after an Author's Pick", typeof(RecommendationSection), AcceptedActionReloadTests.AuthorsRecs, "GetForStoryAsync",
                AcceptedActionReloadTests.Highlight(0), AcceptedActionReloadTests.Highlight(1), Before: AcceptedActionReloadTests.Cards(RecommendationStatusEnum.Approved)),
            new("the feed after Mark all read and the other view", typeof(NotificationsPage), [], "GetFeedAsync",
                Press("Mark all read"), Press("By category")),
            new("applies", typeof(TagFilter), [], "GetSelectionDetailAsync", PressNth("Apply", 0), PressNth("Apply", 1), Before: Press("Load saved")),
            new("picks", typeof(SpotlightRedemptionPage), [], "GetForStoryAsync",
                cut => { pick(cut, 0); Press("Change")(cut); }, cut => pick(cut, 1)),
            new("a group's stories and the other axis", typeof(FanonAxisPage), new() { ["AxisSlug"] = "characters" }, "GetGroupStoriesAsync",
                cut => cut.Find("button.font-medium").Click(), cut => AnswerDesk.Move(cut, new Route { ["AxisSlug"] = "settings" })),
            new("the rows after an adoption", typeof(TagAdoptionDetailPage), new() { ["TagId"] = Shown }, "GetMyAdoptionPageAsync",
                PressNth("Adopt", 0), PressNth("Adopt", 1)),
            new("the banner after a vouch's removal", typeof(ProfilePage), new() { ["UserId"] = Shown, ["Tab"] = "lists" }, "GetProfileHeaderAsync",
                Raise<ProfileBanner>(b => b.OnRemoveVouch.InvokeAsync(8)), Raise<ProfileBanner>(b => b.OnRemoveVouch.InvokeAsync(9))),
        ];
    }

    [Theory]
    [MemberData(nameof(Overlaps), DisableDiscoveryEnumeration = true)]
    public async Task AnEarlierLoadAnsweredLast_LeavesWhatTheLaterOneShows(Overlap overlap)
    {
        async Task<string> showsAsync(bool overlapped, Exception? fault = null)
        {
            await using AnswerDesk desk = new();
            IRenderedComponent<DynamicComponent> cut = desk.Open(overlap.Component, overlap.Parameters);
            await desk.SettleAsync();
            overlap.Before?.Invoke(cut);
            await desk.SettleAsync();
            if (overlapped)
            {
                desk.HoldNext(overlap.Method, fault);
                overlap.First(cut);
                await desk.SettleAsync();
                desk.Held.Should().Be(overlap.Method, "the first click asks for it");
            }
            overlap.Second(cut);
            await desk.SettleAsync();
            if (overlapped) await desk.ReleaseAsync();
            return AnswerDesk.Shows(cut);
        }

        string expected = await showsAsync(overlapped: false);
        (await showsAsync(overlapped: true)).Should().Be(expected);
        (await showsAsync(overlapped: true, new InvalidOperationException("A fault."))).Should().Be(expected, "its fault goes with it");
    }

    // ── An editor opened while another's save is being answered ─────────────────────

    [Fact]
    public async Task ASavedSelectionsRename_SavesWhatWasTypedForIt_AndLeavesTheNextRowsBoxOpen()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SavedTagSelectionLoadFlyout), new Route());
        Press("Load saved")(cut);
        await desk.SettleAsync();
        void type(int row, string name)
        {
            cut.FindAll("button[aria-label='More actions']")[row].Click();
            Press("Rename / edit note")(cut);
            cut.Find("input[type=text]").Input(name);
        }
        type(0, "first");
        desk.HoldNext(nameof(ISavedTagSelectionWriteService.UpdateAsync));
        Press("Save")(cut);
        type(1, "second");

        await desk.ReleaseAsync();

        desk.Calls.Should().ContainSingle(c => c.StartsWith("UpdateAsync")).Which.Should().Contain("Nickname = first,");
        cut.Find("input[type=text]").GetAttribute("value").Should().Be("second");
    }

    // The other action is clicked while the rename is on its way, and accepted once the rename has been refused.
    [Theory]
    [InlineData(0, "Make public", false)]
    [InlineData(1, "Make public", false)]
    [InlineData(1, "Make public", true)]
    [InlineData(1, "Apply", false)]
    public async Task ARefusedRename_KeepsItsBoxAndItsMessage_WhenAnotherActionIsAcceptedAfterIt(int row, string action, bool reloadFails)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenARenameAsync(desk);
        desk.RefuseNext(nameof(ISavedTagSelectionWriteService.UpdateAsync), new SavedTagSelectionValidationException(["Refused."]));
        Press("Save")(cut);
        desk.HoldNext(action == "Apply" ? nameof(ISavedTagSelectionReadService.GetSelectionDetailAsync) : nameof(ISavedTagSelectionWriteService.UpdateAsync));
        if (action != "Apply") cut.FindAll("button[aria-label='More actions']")[row].Click();
        PressNth(action, action == "Apply" ? row : 0)(cut);
        await desk.SettleAsync();
        if (reloadFails) desk.RefuseNext(nameof(ISavedTagSelectionReadService.GetMySelectionsAsync), new SessionExpiredException());

        await desk.ReleaseAsync();

        string alert = cut.Find("[role=alert]").TextContent;
        alert.Should().Contain("Refused.");
        alert.Contains("Your action went through").Should().Be(reloadFails);
        cut.Find("input[type=text]").GetAttribute("value").Should().Be("typed name");
        cut.Find("textarea").GetAttribute("value").Should().Be("typed note");
    }

    [Fact]
    public async Task ARenamesTextTypedWhileItIsSaved_KeepsItsBox_AndIsSavedByTheNextPress()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenARenameAsync(desk);
        desk.HoldNext(nameof(ISavedTagSelectionWriteService.UpdateAsync));
        Press("Save")(cut);
        cut.Find("input[type=text]").Input("typed since");

        await desk.ReleaseAsync();

        cut.Find("input[type=text]").GetAttribute("value").Should().Be("typed since");
        Press("Save")(cut);
        await desk.SettleAsync();
        desk.Calls.Last(c => c.StartsWith("UpdateAsync")).Should().Contain("Nickname = typed since,");
        cut.FindAll("textarea").Should().BeEmpty("all that was typed is saved");
    }

    [Fact]
    public async Task ADeletedSelection_TakesItsRenameBoxWithIt_ThoughTheListCannotBeReadAgain()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenARenameAsync(desk);
        cut.Find("button[aria-label='More actions']").Click();
        Press("Delete")(cut);
        desk.RefuseNext(nameof(ISavedTagSelectionReadService.GetMySelectionsAsync), new SessionExpiredException());

        Raise<ConfirmDialog>(d => d.OnConfirm.InvokeAsync())(cut);
        await desk.SettleAsync();

        cut.Find("[role=alert]").TextContent.Should().Contain("Your action went through");
        cut.FindAll("textarea").Should().BeEmpty();
    }

    /// <summary>Opens the saved selections and types a name and a note in the first one's rename box.</summary>
    private static async Task<IRenderedComponent<DynamicComponent>> OpenARenameAsync(AnswerDesk desk)
    {
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SavedTagSelectionLoadFlyout), new Route());
        Press("Load saved")(cut);
        await desk.SettleAsync();
        cut.FindAll("button[aria-label='More actions']")[0].Click();
        Press("Rename / edit note")(cut);
        cut.Find("input[type=text]").Input("typed name");
        cut.Find("textarea").Input("typed note");
        return cut;
    }

    [Theory]
    [InlineData(nameof(ICommentWriteService.PostGroupCommentAsync))]
    [InlineData(nameof(ICommentWriteService.EditCommentAsync))]
    public async Task ACommentsEditor_StaysOpen_WhenAnotherCommentsIsSaved(string save)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CommentSection),
            new Route { ["GroupId"] = Shown, ["CurrentUserId"] = AnswerDesk.Viewer });
        await desk.SettleAsync();
        Raise<PaginationControls>(p => p.OnPageChanged.InvokeAsync(2))(cut); // a page the save would leave
        await desk.SettleAsync();
        CommentEditor open(int nth)
        {
            CommentItem item = cut.FindComponents<CommentItem>()[nth].Instance;
            cut.InvokeAsync(() => (save == nameof(ICommentWriteService.EditCommentAsync) ? item.OnEdit : item.OnReply).InvokeAsync(item.Comment.CommentId));
            return editor();
        }
        CommentEditor editor() => cut.FindComponents<CommentEditor>().Single(e => e.Instance.OnCancel.HasDelegate).Instance;
        CommentEditor first = open(0);
        desk.HoldNext(save);
        _ = cut.InvokeAsync(() => first.OnSave.InvokeAsync("<p>Typed</p>"));
        CommentEditor second = open(1);

        await desk.ReleaseAsync();

        second.Should().NotBeSameAs(first);
        editor().Should().BeSameAs(second, "what is typed in it is the editor's own");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReportsPanel_KeepsWhatWasTyped_WhenAnotherReportsActionIsAnswered(bool refused)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModReportsPage), new Route());
        await desk.SettleAsync();
        PressNth("Act", 0)(cut);
        desk.HoldNext(nameof(IModerationWriteService.ResolveNoActionAsync), refused ? new SessionExpiredException() : null);
        Press("No action")(cut);
        PressNth("Act", 1)(cut);
        cut.Find("#action-notes").Change("typed for the second");

        await desk.ReleaseAsync();

        IElement notes = cut.Find("#action-notes");
        notes.GetAttribute("value").Should().Be("typed for the second");
        notes.ParentElement!.ParentElement!.TextContent.Should().NotContain(new SessionExpiredException().Message, "it is not this report's");
        cut.Markup.Contains(new SessionExpiredException().Message).Should().Be(refused, "a refusal shows over the queue");
    }

    // The report has left the queue that the Show resolved box brings, and is still in the one the refusal reads again.
    [Fact]
    public async Task AReportsPanel_ClosesByTheQueueShown_WhicheverLoadReadIt()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModReportsPage), new Route());
        await desk.SettleAsync();
        Press("Act")(cut);
        desk.RefuseNext(nameof(IModerationWriteService.ResolveNoActionAsync), new KeyNotFoundException());
        desk.HoldNext(nameof(IModerationReadService.GetReportQueueAsync));
        Press("No action")(cut);
        await desk.SettleAsync();
        cut.Find("input[type=checkbox]").Change(true);

        await desk.ReleaseAsync(); // before the box's

        cut.FindAll("#action-notes").Should().BeEmpty("its report is gone");
        cut.Find("[role='alert']").TextContent.Should().Contain(ExceptionPresenter.NotFoundMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheReportQueuesFirstLoad_AnsweredAfterTheResolvedBoxs_ChangesNothing(bool fails)
    {
        await using AnswerDesk desk = new();
        desk.HoldNext(nameof(IModerationReadService.GetReportQueueAsync), fails ? new TimeoutException() : null);
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModReportsPage), new Route());
        cut.Find("input[type=checkbox]").Change(true);
        await desk.SettleAsync();
        string shown = AnswerDesk.Shows(cut);
        shown.Should().Contain("<table");

        await desk.ReleaseAsync();

        AnswerDesk.Shows(cut).Should().Be(shown);
    }

    [Fact]
    public async Task AResolvedBoxsLoadThatFails_BeforeAnyQueueIsShown_SaysSo_AndCanBeAskedForAgain()
    {
        await using AnswerDesk desk = new();
        desk.HoldNext(nameof(IModerationReadService.GetReportQueueAsync));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModReportsPage), new Route());
        desk.RefuseNext(nameof(IModerationReadService.GetReportQueueAsync), new TimeoutException());
        cut.Find("input[type=checkbox]").Change(true);
        await desk.SettleAsync();
        await desk.ReleaseAsync();

        cut.FindAll("[role='alert']").Should().ContainSingle();
        cut.Markup.Should().NotContain("Loading…", "nothing more is on its way");
        cut.Find("input[type=checkbox]").HasAttribute("checked").Should().BeFalse();

        cut.Find("input[type=checkbox]").Change(true);
        await desk.SettleAsync();
        cut.FindAll("[role='alert']").Should().BeEmpty();
        cut.FindAll("table").Should().ContainSingle();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AListRenamedAndMadePublicDuringARead_StaysSo_UntilTheNextOne(bool reload)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CustomListPage), new Route { ["ListId"] = Shown });
        await desk.SettleAsync();
        string stored = cut.Find("h1").TextContent;
        // The header has been answered by then.
        desk.HoldNext(reload ? nameof(ICustomListReadService.GetListStoryIdsAsync) : nameof(IStoryReadService.GetListingsByIdsAsync));
        if (reload) Press("✕ Remove")(cut);
        else Raise<StoryDeck>(d => d.OnPageChanged.InvokeAsync(2))(cut);
        await desk.SettleAsync();
        desk.Held.Should().NotBeNull();
        Press("Rename")(cut);
        cut.Find("[aria-label='List name']").Input("A new name");
        Press("Save")(cut);
        Press("Make public")(cut);
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        cut.Find("h1").TextContent.Should().Be("A new name");
        cut.FindAll("[aria-label='Make private']").Should().ContainSingle("it is public");

        Press("✕ Remove")(cut);
        await desk.SettleAsync();
        cut.Find("h1").TextContent.Should().Be(stored, "it was read after the rename, so it is what the list is called by then");
        cut.FindAll("[aria-label='Make public']").Should().ContainSingle();
    }

    // After a full load the framework gives the page its restored snapshot once more with the first move, so what it has
    // at hand for the one it goes back to may be older than what it showed.
    [Theory]
    [InlineData(typeof(CustomListPage), "ListId", nameof(ICustomListReadService.GetListDetailAsync))]
    [InlineData(typeof(GroupPage), "GroupId", nameof(IGroupReadService.GetByIdAsync))]
    public async Task APageGoneBackTo_BeforeTheNextIsRead_IsReadAgainBeforeItIsShown(Type page, string id, string read)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, Id(id)(Shown));
        await desk.SettleAsync();
        string shown = AnswerDesk.Shows(cut);

        AnswerDesk.Move(cut, Id(id)(LeftBehind));
        AnswerDesk.Move(cut, Id(id)(Shown));
        cut.Markup.Should().Contain("Loading…");
        await desk.SettleAsync();

        AnswerDesk.Shows(cut).Should().Be(shown);
        desk.Calls.Where(c => c.StartsWith($"{read}({Shown}")).Should().HaveCount(2);
    }

    // ── A choice made while the viewer's defaults are being read ────────────────────

    [Theory]
    [InlineData(typeof(SearchPage), 1, nameof(IDiscoveryDefaultsReadService.GetDefaultExcludedInteractionsAsync))]
    [InlineData(typeof(SearchPage), 3, nameof(IUserSettingsService.GetMySettingsAsync))] // the panel's own read of them is the second
    [InlineData(typeof(TreeSearchPage), 1, nameof(IStoryReadService.GetListingsByIdsAsync))]
    [InlineData(typeof(TreeSearchPage), 3, nameof(IDiscoveryDefaultsReadService.GetDefaultExcludedInteractionsAsync))]
    public async Task AFilterAppliedWhileTheDefaultsAreRead_Stands(Type page, int call, string held)
    {
        await using AnswerDesk desk = new();
        desk.HoldCall(call);
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, page == typeof(SearchPage) ? [] : new Route { ["UserId"] = null, ["StoryId"] = Shown });
        await desk.SettleAsync();
        (desk.Held, desk.HeldBy).Should().Be((held, page));
        StoryFilterDto applied = new()
        {
            TextQuery = "applied", Sort = DefaultSortOrder.Relevance,
            ExcludedInteractions = [UserStoryInteractionTypeEnum.Complete],
        };
        Raise<ResultsFilterPanel>(p => p.OnSearch.InvokeAsync(applied))(cut);
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        cut.FindComponent<ResultsFilterPanel>().Instance.InitialFilter.Should().BeEquivalentTo(applied);
    }

    [Fact]
    public async Task ATreeSearchsControlsAppliedWhileTheDefaultsAreRead_SearchWithThem()
    {
        await using AnswerDesk desk = new();
        desk.HoldNext(nameof(IDiscoveryDefaultsReadService.GetDefaultExcludedInteractionsAsync));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(TreeSearchPage), new Route { ["UserId"] = null, ["StoryId"] = Shown });
        await desk.SettleAsync();
        Press("Apply")(cut);
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        cut.FindComponent<ResultsFilterPanel>().Instance.InitialFilter!.ExcludedInteractions.Should().NotBeEmpty();
        desk.Calls.Should().ContainSingle(c => c.StartsWith("SearchAsync"), "the first load's is overtaken");
    }

    [Fact]
    public async Task ARelatedStoriesFilterChosenWhileTheDefaultsAreRead_Stands()
    {
        await using AnswerDesk desk = new();
        desk.HoldNext(nameof(IDiscoveryDefaultsReadService.GetDefaultExcludedInteractionsAsync));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(RelatedStoriesSection),
            new Route { ["StoryId"] = Shown, ["CurrentUserId"] = AnswerDesk.Viewer });
        Raise<UserStoryInteractionFilter>(f => f.OnChanged.InvokeAsync([UserStoryInteractionTypeEnum.Complete]))(cut);
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        cut.FindComponent<UserStoryInteractionFilter>().Instance.ExcludedKinds.Should().Equal(UserStoryInteractionTypeEnum.Complete);
        desk.Calls.Should().ContainSingle(c => c.StartsWith("GetAlsoFavoritedAsync"), "the choice has loaded its own stories");
    }

    [Theory]
    [InlineData(nameof(IDiscoveryDefaultsReadService.GetDefaultExcludedInteractionsAsync))]
    [InlineData(nameof(ICoOccurrenceReadService.GetAlsoFavoritedAsync))]
    [InlineData(nameof(IStoryReadService.GetListingsByIdsAsync))]
    [InlineData(nameof(IUserStoryInteractionReadService.GetStatesByStoryIdsAsync))]
    public async Task TheRelatedStoriesFirstRead_FailingOnceAFilterIsChosen_LeavesTheFiltersStories(string read)
    {
        await using AnswerDesk desk = new();
        desk.HoldNext(read, new TimeoutException());
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(RelatedStoriesSection),
            new Route { ["StoryId"] = Shown, ["CurrentUserId"] = AnswerDesk.Viewer });
        await desk.SettleAsync();
        desk.Held.Should().Be(read);
        Raise<UserStoryInteractionFilter>(f => f.OnChanged.InvokeAsync([UserStoryInteractionTypeEnum.Complete]))(cut);
        await desk.SettleAsync();
        string shown = AnswerDesk.Shows(cut);

        await desk.ReleaseAsync();

        AnswerDesk.Shows(cut).Should().Be(shown);
        cut.FindComponent<StoryDeck>().Instance.Stories.Should().NotBeEmpty();
        desk.Log.Entries.Should().ContainSingle(e => e.Exception is TimeoutException);
    }

    // ── Components that outlive what they were opened for ───────────────────────────

    [Fact]
    public async Task AReportSentBeforeTheDialogWasOpenedForSomethingElse_SaysNothingThere()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ReportDialog), new Route());
        Raise<ReportDialog>(d => d.OpenAsync(ReportedEntityType.Story, LeftBehind))(cut);
        await desk.SettleAsync();
        cut.Find("#report-reason").Change(cut.FindAll("#report-reason option")[1].GetAttribute("value"));
        desk.HoldNext(nameof(IReportSubmissionService.SubmitReportAsync));
        Press("Submit Report")(cut);
        Press("Cancel")(cut);

        Raise<ReportDialog>(d => d.OpenAsync(ReportedEntityType.Story, Shown))(cut);
        await desk.SettleAsync();
        await desk.ReleaseAsync();

        cut.Markup.Should().Contain("Submit Report").And.NotContain("Your report has been submitted");
    }

    [Fact]
    public async Task AStorysViews_NeverShowOnTheNextStoryInItsSlot()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(StoryViewStats), new Route { ["StoryId"] = LeftBehind });
        desk.HoldNext(nameof(IStoryReadService.GetStoryTotalViewsAsync));
        Press("View stats")(cut);
        AnswerDesk.Move(cut, new Route { ["StoryId"] = Shown });

        await desk.ReleaseAsync();

        cut.Find("button").TextContent.Trim().Should().Be("View stats");
    }

    [Theory]
    [InlineData(TreeSearchTab.Explore)]
    [InlineData(TreeSearchTab.DeepDive)]
    public async Task AManualTreeTab_GrowsTheNewRootsTree_AfterAMoveToAnotherRoot(TreeSearchTab tab)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(TreeSearchPage), new Route { ["UserId"] = null, ["StoryId"] = LeftBehind });
        await desk.SettleAsync();
        Raise<TreeSearchTabStrip>(s => s.OnTabChanged.InvokeAsync(tab))(cut);
        await desk.SettleAsync();
        int rootOf() => cut.FindComponent<ManualTreeCanvas>().Instance.Root.EntityId;
        int left = rootOf();

        AnswerDesk.Move(cut, new Route { ["UserId"] = null, ["StoryId"] = Shown });
        await desk.SettleAsync();

        rootOf().Should().NotBe(left).And.Be(cut.FindComponent<StoryCard>().Instance.Story.StoryId,
            "the tree is saved on the device under the root the page shows");
    }

    // The tab reads for itself, so the page cannot catch for it: its own boundary keeps the failure off the page.
    [Theory]
    [InlineData(TreeSearchTab.Explore, TreeSearchTab.Explore)]
    [InlineData(TreeSearchTab.Explore, TreeSearchTab.Automatic)]
    [InlineData(TreeSearchTab.Explore, TreeSearchTab.DeepDive)]
    [InlineData(TreeSearchTab.Explore, TreeSearchTab.Explore, true)]
    [InlineData(TreeSearchTab.DeepDive, TreeSearchTab.DeepDive)]
    [InlineData(TreeSearchTab.DeepDive, TreeSearchTab.Automatic)]
    [InlineData(TreeSearchTab.DeepDive, TreeSearchTab.Explore)]
    [InlineData(TreeSearchTab.DeepDive, TreeSearchTab.DeepDive, true)]
    public async Task AManualTreeTabsReadThatFails_ShowsInItsOwnTabAlone(TreeSearchTab tab, TreeSearchTab shown, bool anotherRoot = false)
    {
        await using AnswerDesk desk = new();
        Route root(int userId) => new() { ["UserId"] = userId, ["StoryId"] = null };
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(TreeSearchPage), root(LeftBehind));
        await desk.SettleAsync();
        desk.HoldNext(nameof(IManualTreeSearchReadService.GetUserNeighborsAsync), new TimeoutException());
        Raise<TreeSearchTabStrip>(s => s.OnTabChanged.InvokeAsync(tab))(cut);
        await desk.SettleAsync();
        desk.Held.Should().NotBeNull("the tab reads its root's connections");
        if (shown != tab) Raise<TreeSearchTabStrip>(s => s.OnTabChanged.InvokeAsync(shown))(cut);
        if (anotherRoot) AnswerDesk.Move(cut, root(Shown));
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        cut.FindAll("[data-error-boundary]").Should().HaveCount(shown == tab && !anotherRoot ? 1 : 0);
        cut.FindComponents<TreeSearchTabStrip>().Should().ContainSingle("the page stays");
        desk.Log.Entries.Should().ContainSingle(e => e.Exception is TimeoutException);
    }

    // The page makes the Automatic tab's search itself, so a tab's boundary does not keep its failure off the others.
    [Theory]
    [InlineData(nameof(ITreeSearchReadService.SearchAsync), TreeSearchTab.Automatic)]
    [InlineData(nameof(ITreeSearchReadService.SearchAsync), TreeSearchTab.Explore)]
    [InlineData(nameof(ITreeSearchReadService.SearchAsync), TreeSearchTab.DeepDive)]
    [InlineData(nameof(IDiscoveryDefaultsReadService.GetDefaultExcludedInteractionsAsync), TreeSearchTab.DeepDive)]
    public async Task AnAutomaticSearchThatFails_ShowsInItsOwnTabAlone(string held, TreeSearchTab shown)
    {
        await using AnswerDesk desk = new();
        desk.HoldNext(held, new TimeoutException());
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(TreeSearchPage), new Route { ["UserId"] = null, ["StoryId"] = Shown });
        await desk.SettleAsync();
        (desk.Held, desk.HeldBy).Should().Be((held, typeof(TreeSearchPage)));
        Raise<TreeSearchTabStrip>(s => s.OnTabChanged.InvokeAsync(shown))(cut);
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        cut.FindAll("[data-error-boundary]").Should().HaveCount(shown == TreeSearchTab.Automatic ? 1 : 0);
        cut.Markup.Contains(ExceptionPresenter.GenericMessage).Should().Be(shown == TreeSearchTab.Automatic);
        cut.FindComponents<ManualTreeCanvas>().Should().HaveCount(shown == TreeSearchTab.Automatic ? 0 : 1);
        desk.Log.Entries.Should().ContainSingle(e => e.Exception is TimeoutException);

        Raise<TreeSearchTabStrip>(s => s.OnTabChanged.InvokeAsync(TreeSearchTab.Automatic))(cut);
        cut.Markup.Should().Contain(ExceptionPresenter.GenericMessage);
        cut.FindComponents<StoryDeck>().Should().BeEmpty("it would say that the search is still on its way");

        Press("Apply")(cut);
        await desk.SettleAsync();

        cut.Markup.Should().NotContain(ExceptionPresenter.GenericMessage);
        cut.FindComponent<StoryDeck>().Instance.Stories.Should().NotBeEmpty();
        cut.FindComponent<ResultsFilterPanel>().Instance.InitialFilter!.ExcludedInteractions.Should().NotBeEmpty("a search goes with the viewer's defaults");
    }

    [Fact]
    public async Task ATreeSearchsFailure_GoesWithItsRoot()
    {
        await using AnswerDesk desk = new();
        desk.HoldNext(nameof(ITreeSearchReadService.SearchAsync), new TimeoutException());
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(TreeSearchPage), new Route { ["UserId"] = null, ["StoryId"] = LeftBehind });
        await desk.SettleAsync();
        await desk.ReleaseAsync();
        cut.Markup.Should().Contain(ExceptionPresenter.GenericMessage);

        AnswerDesk.Move(cut, new Route { ["UserId"] = null, ["StoryId"] = Shown });

        cut.Markup.Should().NotContain(ExceptionPresenter.GenericMessage);
    }

    [Fact]
    public async Task ATreeSearchFilter_GoesFromThePanelToo_AfterAMoveToAnotherRoot()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(TreeSearchPage), new Route { ["UserId"] = null, ["StoryId"] = LeftBehind });
        await desk.SettleAsync();
        cut.Find("#rfp-text-query").Input("typed for the first root");
        cut.Find("#rfp-apply").Click();
        await desk.SettleAsync();

        AnswerDesk.Move(cut, new Route { ["UserId"] = null, ["StoryId"] = Shown });
        await desk.SettleAsync();

        cut.Find("#rfp-text-query").GetAttribute("value").Should().BeNullOrEmpty("the new root's search runs without it");
    }

    // ── Discover's filter kept on the device, which its first visit reads ───────────

    private static readonly DiscoveryFilterSnapshot Kept =
        new("kept", [], [], TagIncludeMode.And, [UserStoryInteractionTypeEnum.Ignore], [], [], DefaultSortOrder.Random);

    private static string KeptText => JsonSerializer.Serialize(Kept, JsonSerializerOptions.Web);

    [Fact]
    public async Task Discover_ADeviceFilterReadAfterTheViewerAppliedOne_LeavesTheAppliedOne()
    {
        await using AnswerDesk desk = new();
        var device = desk.JSInterop.Setup<string?>("canalaveDeviceStore.load", SearchPage.FilterKey(AnswerDesk.Viewer));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SearchPage), new Route());
        await desk.SettleAsync();
        Raise<ResultsFilterPanel>(p => p.OnSearch.InvokeAsync(new StoryFilterDto { TextQuery = "applied" }))(cut);
        await desk.SettleAsync();

        device.SetResult(KeptText);
        // The script's answer reaches the page through a few turns of its dispatcher, not through the desk.
        for (int turn = 0; turn < 10; turn++) await cut.InvokeAsync(() => { });
        await desk.SettleAsync();

        cut.FindComponent<ResultsFilterPanel>().Instance.InitialFilter!.TextQuery.Should().Be("applied");
    }

    [Fact]
    public async Task Discover_TheViewersDefaultsAnsweredLast_LeaveTheDeviceFilterItsOwn()
    {
        await using AnswerDesk desk = new();
        desk.JSInterop.Setup<string?>("canalaveDeviceStore.load", SearchPage.FilterKey(AnswerDesk.Viewer)).SetResult(KeptText);
        desk.HoldNext(nameof(IDiscoveryDefaultsReadService.GetDefaultExcludedInteractionsAsync));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SearchPage), new Route());
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        StoryFilterDto shown = cut.FindComponent<ResultsFilterPanel>().Instance.InitialFilter!;
        shown.TextQuery.Should().Be("kept");
        shown.ExcludedInteractions.Should().Equal(Kept.ExcludedInteractions);
    }

    private static Func<int, Route> Id(string parameter) => id => new() { [parameter] = id };

    internal static Action<IRenderedComponent<DynamicComponent>> Press(string text) => cut =>
        cut.FindAll("button").First(b => b.TextContent.Trim() == text || (text.Length == 1 && b.TextContent.Trim().StartsWith(text))).Click();

    internal static Action<IRenderedComponent<DynamicComponent>> PressNth(string text, int nth) => cut =>
        cut.FindAll("button").Where(b => b.TextContent.Trim() == text).ElementAt(nth).Click();

    /// <summary>Raises a child's callback as the child would, without waiting for its answer.</summary>
    internal static Action<IRenderedComponent<DynamicComponent>> Raise<T>(Func<T, Task> callback) where T : IComponent => RaiseNth(0, callback);

    internal static Action<IRenderedComponent<DynamicComponent>> RaiseNth<T>(int nth, Func<T, Task> callback) where T : IComponent => cut =>
    {
        T child = cut.FindComponents<T>()[nth].Instance;
        Task raised = cut.InvokeAsync(() => callback(child));
        if (raised.IsFaulted) raised.GetAwaiter().GetResult();
    };

    /// <summary>Clicks one of two users put on a manual tree's root.</summary>
    private static Action<IRenderedComponent<DynamicComponent>> Node(int nth) => cut =>
    {
        ManualTreeCanvas canvas = cut.FindComponent<ManualTreeCanvas>().Instance;
        if (canvas.Root.Children.Count == 0)
            foreach (int user in new[] { 71, 72 })
            {
                canvas.Root.AddChild(isStory: false, user, ManualTreeEdge.StoryFavoriter, ghost: false);
                ((IDictionary<(bool, int), ManualTreeNodeDisplay>)canvas.Displays)[(false, user)] = new($"User {user}", null);
            }
        Raise<ManualTreeCanvas>(c => c.OnNodeClicked.InvokeAsync(c.Root.Children[nth]))(cut);
    };
}
