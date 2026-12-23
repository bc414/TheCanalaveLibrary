using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.LateAnswerTests;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// An accepted action whose reload fails says both: that it went through, and that what is shown is out of date, with
/// the reload's own message and Sign in for an expired session. What was on screen stays, and nothing is left on
/// "Loading…". Each case takes one action at the <see cref="AnswerDesk"/>, which accepts it, and refuses the read that
/// follows. The Unit tier's <c>AcceptedActionReloadTests</c> finds the handler that forgets. Tier: RazorComponents (bUnit).
/// </summary>
public class AcceptedActionReloadTests
{
    public sealed record Case(string Action, Type Component, Route Parameters, string Held, params Action<IRenderedComponent<DynamicComponent>>[] Act)
    {
        public override string ToString() => $"{Component.Name} {Action} {Held}";
    }

    public static TheoryData<Case> Cases()
    {
        Route group = new() { ["GroupId"] = 7 };
        Route comments = new() { ["GroupId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer };
        Route recs = new() { ["StoryId"] = 7, ["StoryAuthorId"] = AnswerDesk.Viewer, ["CurrentUserId"] = AnswerDesk.Viewer };
        Route series = new() { ["SeriesId"] = 7 };
        Route list = new() { ["ListId"] = 7 };
        Route user = new() { ["UserId"] = 7 };
        Route story = new() { ["StoryId"] = 7 };
        Route thread = new() { ["ConversationId"] = 7 };
        Route fanon = new() { ["AxisSlug"] = "characters" };
        Route chapter = new() { ["StoryId"] = 7, ["ChapterNumber"] = 1, ["VersionOrder"] = 1 };
        // Puts the page in a state the desk's made-up data does not hold.
        Action<IRenderedComponent<DynamicComponent>> change<T>(Action<T> to) where T : IComponent => cut =>
        {
            to(cut.FindComponent<T>().Instance);
            cut.FindComponent<T>().Render();
        };
        Action<IRenderedComponent<DynamicComponent>> type(string css, string text) => cut => cut.Find(css).Change(text);
        Action<IRenderedComponent<DynamicComponent>> choose(string css) => cut =>
            cut.Find(css).Change(cut.Find(css).QuerySelectorAll("option").Last().GetAttribute("value"));
        Action<IRenderedComponent<DynamicComponent>> confirm = cut => _ = cut.InvokeAsync(
            () => cut.FindComponents<ConfirmDialog>().First(d => d.Instance.IsOpen).Instance.OnConfirm.InvokeAsync());
        Action<IRenderedComponent<DynamicComponent>> warn = Raise<AccountActionPanel>(p => p.OnConfirm.InvokeAsync(new("A reason", null)));
        Action<IRenderedComponent<DynamicComponent>> editPoll = Raise<PollView>(p => p.OnEditRequested.InvokeAsync(p.Poll));
        Action<IRenderedComponent<DynamicComponent>> savePoll = Raise<PollEditorForm>(p => p.OnSubmit.InvokeAsync());
        Action<IRenderedComponent<DynamicComponent>> pickStory = Raise<StoryTitlePicker>(p => p.OnStorySelected.InvokeAsync(new(1, "A story", "author")));
        Action<IRenderedComponent<DynamicComponent>> pickUser = Raise<UserPicker>(p => p.OnUserSelected.InvokeAsync(new(9, "Someone", null, null, [])));
        Action<IRenderedComponent<DynamicComponent>> card(Func<RecommendationCard, EventCallback<int>> callback) =>
            Raise<RecommendationCard>(c => callback(c).InvokeAsync(c.Rec.RecommendationId));

        return
        [
            new("approve", typeof(ModSubmissionsPage), [], "GetPendingSubmissionsAsync", Press("Approve")),
            new("reject", typeof(ModSubmissionsPage), [], "GetPendingSubmissionsAsync", Press("Reject"), type("textarea", "A reason"), Press("Confirm reject")),
            new("approve an account", typeof(ModSubmissionsPage), [], "GetPendingAccountVerificationsAsync", Press("Imports"), Press("Approve")),
            new("reject a link", typeof(ModSubmissionsPage), [], "GetPendingLinkVerificationsAsync", Press("Imports"),
                cut => cut.FindAll("button").Last(b => b.TextContent.Trim() == "Reject").Click(), type("textarea", "A reason"), Press("Confirm reject")),
            new("warn", typeof(ModUsersPage), user, "GetUserModerationHistoryAsync", Press("Warn"), warn),
            new("warn", typeof(ModUsersPage), user, "GetReportQueueAsync", Press("Warn"), warn),
            new("auto-approve", typeof(ModUsersPage), user, "GetUserModerationHistoryAsync",
                Press("Restore auto-approve"), type("#auto-approve-reason", "A reason"), Press("Confirm")),
            new("save a poll", typeof(PollsPage), [], "GetSitePollsAsync", editPoll, savePoll),
            new("archive a poll", typeof(PollsPage), [], "GetPollAsync", Press("Archive")),
            new("save a poll", typeof(BlogPostEditorPage), new() { ["BlogPostId"] = 7 }, "GetPollsForBlogPostAsync", editPoll, savePoll),
            new("grant", typeof(ModSpotlightPage), [], "GetRecentGrantsAsync", pickUser, Press("Grant slot")),
            new("revoke", typeof(ModSpotlightPage), [], "GetRecentGrantsAsync", Press("Revoke")),
            new("book", typeof(SpotlightRedemptionPage), [], "GetMyBookingsAsync",
                pickStory, cut => cut.Find("input[name='spotlight-block']").Change(true), Press("Book the spotlight")),
            new("request", typeof(MyStoryLineagesPage), [], "GetManageDataForUserAsync",
                choose("#lineage-source-story"), choose("#lineage-type"), pickStory, Press("Request Link")),
            new("approve", typeof(MyStoryLineagesPage), [], "GetManageDataForUserAsync", Press("Approve")),
            new("reject", typeof(MyStoryLineagesPage), [], "GetManageDataForUserAsync", Press("Reject")),
            new("remove", typeof(MyStoryLineagesPage), [], "GetManageDataForUserAsync", Press("Remove")),
            new("request", typeof(MyAcknowledgmentsPage), [], "GetManageDataForUserAsync",
                choose("select"), cut => { IElement role = cut.FindAll("select")[1]; role.Change(role.QuerySelectorAll("option").Last().GetAttribute("value")); },
                pickUser, cut => cut.FindAll("button").Last(b => !b.HasAttribute("disabled")).Click()),
            new("accept", typeof(MyAcknowledgmentsPage), [], "GetManageDataForUserAsync", Press("Accept")),
            new("decline", typeof(MyAcknowledgmentsPage), [], "GetManageDataForUserAsync", Press("Decline")),
            new("revoke", typeof(MyAcknowledgmentsPage), [], "GetManageDataForUserAsync", Press("Revoke")),
            new("create", typeof(MyListsPage), [], "GetMyListsAsync", cut => cut.Find("[aria-label='New list name']").Input("A list"), Press("Create list")),
            new("delete", typeof(MyListsPage), [], "GetMyListsAsync", Press("Delete"), confirm),
            new("add", typeof(CustomListPage), list, "GetListDetailAsync", pickStory),
            new("remove", typeof(CustomListPage), list, "GetListStoryIdsAsync", Press("✕ Remove")),
            new("post", typeof(CommentSection), comments, "GetGroupCommentsAsync",
                cut => _ = cut.InvokeAsync(() => cut.FindComponents<CommentEditor>().Last().Instance.OnSave.InvokeAsync("<p>Posted</p>"))),
            new("reply", typeof(CommentSection), comments, "GetGroupCommentsAsync",
                Raise<CommentItem>(c => c.OnReply.InvokeAsync(c.Comment.CommentId)), Raise<CommentEditor>(e => e.OnSave.InvokeAsync("<p>A reply</p>"))),
            new("edit", typeof(CommentSection), comments, "GetGroupCommentsAsync",
                Raise<CommentItem>(c => c.OnEdit.InvokeAsync(c.Comment.CommentId)), Raise<CommentItem>(c => c.OnEditSave.InvokeAsync("<p>Edited</p>"))),
            new("delete", typeof(CommentSection), comments, "GetGroupCommentsAsync",
                Raise<CommentItem>(c => c.OnDelete.InvokeAsync(c.Comment.CommentId)), confirm),
            new("request a revision", typeof(RecommendationSection), recs, "GetForStoryAsync",
                card(c => c.OnRequestRevision), cut => cut.Find("textarea").Input("A note"), Press("Send revision request")),
            new("remove", typeof(RecommendationSection), recs, "GetForStoryAsync", card(c => c.OnRemove), confirm),
            new("leave", typeof(GroupPage), group, "GetByIdAsync", Press("Leave")),
            new("leave", typeof(GroupPage), group, "GetByGroupAsync", Press("Leave")),
            new("assign an admin", typeof(GroupPage), group, "GetByIdAsync", change<GroupPage>(p => p.Group = p.Group! with { AdminCount = 0 }),
                choose("select[id^='group-rescue-member']"), cut => cut.Find("textarea[id^='group-rescue-notes']").Input("Asked by mail"),
                Press("Assign as admin")),
            new("add a story", typeof(GroupPage), group, "GetListingsByIdsAsync", Press("+ Add Story"), pickStory),
            new("remove a story", typeof(GroupPage), group, "GetByIdAsync", Press("Remove from group"), confirm),
            new("unfile a story", typeof(GroupPage), group, "GetByIdAsync", Press("×")),
            new("create a folder", typeof(GroupFolderManagementPage), group, "GetByIdAsync",
                cut => cut.Find("#new-folder-name").Input("A folder"), Press("Create Folder")),
            new("rename a folder", typeof(GroupFolderManagementPage), group, "GetByIdAsync", Press("Rename"), Press("Save")),
            new("move a folder", typeof(GroupFolderManagementPage), group, "GetByIdAsync", Press("↓")),
            new("delete a folder", typeof(GroupFolderManagementPage), group, "GetByIdAsync", Press("Delete"), Press("Delete folder")),
            new("add a story", typeof(SeriesCreateEditPage), series, "GetSeriesByIdAsync", choose("#series-add-story"), Press("Add")),
            new("remove a story", typeof(SeriesCreateEditPage), series, "GetSeriesByIdAsync", Press("Remove")),
            new("adopt", typeof(TagAdoptionDetailPage), new() { ["TagId"] = 7 }, "GetMyAdoptionPageAsync", Press("Adopt")),
            new("remove a vouch", typeof(ProfilePage), new() { ["UserId"] = 7, ["Tab"] = "lists" }, "GetProfileHeaderAsync",
                Raise<ProfileBanner>(b => b.OnRemoveVouch.InvokeAsync(9))),
            new("save a tag", typeof(TagDirectoryPage), [], "GetTagDirectoryAsync",
                cut => cut.Find("[title^='Edit ']").Click(), cut => cut.Find("form").Submit()),
            new("delete a tag", typeof(TagDirectoryPage), [], "GetTagDirectoryAsync", cut => cut.Find("[title^='Delete ']").Click(), confirm),
            new("save an arc", typeof(StoryArcManagerPanel), story, "GetArcsForStoryAsync", Press("Save")),
            new("delete an arc", typeof(StoryArcManagerPanel), story, "GetArcsForStoryAsync", Press("Delete")),
            new("delete a chapter", typeof(ChapterManagerPanel), story, "GetChapterListAsync", Press("Delete"), confirm),
            new("mark all read", typeof(NotificationsPage), [], "GetNotificationsAsync", Press("Mark all read")),
            new("reply", typeof(MessagesPage), thread, "GetConversationsAsync", Raise<MessageThread>(t => t.OnSendReply.InvokeAsync("<p>A reply</p>"))),
            new("archive", typeof(MessagesPage), thread, "GetConversationsAsync", Raise<MessageThread>(t => t.OnToggleArchive.InvokeAsync())),
            new("share a selection", typeof(SavedTagSelectionLoadFlyout), [], "GetMySelectionsAsync",
                Press("Load saved"), cut => cut.Find("[aria-label='More actions']").Click(), Press("Make public")),
            new("notify new authors", typeof(FanonAxisPage), fanon, "GetGroupsAsync", Press("Notify 100 new authors")),
            new("link a group", typeof(FanonAxisPage), fanon, "GetGroupCountAsync",
                change<FanonAxisPage>(p => p.Groups = [p.Groups![0] with { LinkedTargetTag = null }]), Press("Link to tag…"),
                type("[placeholder='New tag name']", "A name"), Press("Create “A name” and notify")),
            new("restore a dismissed tag", typeof(TagAdoptionsPage), [], "GetMyAdoptionIndexAsync",
                change<TagAdoptionsPage>(p => p.Summaries = [p.Summaries![0] with { IsDismissed = true }]), Press("Restore")),
            new("request an account's review", typeof(SettingsPage), [], "GetMyExternalAccountsAsync",
                Raise<ExternalAccountsSettingsForm>(f => f.OnSubmitAccount.InvokeAsync(new(1, "https://example.org/me", "me")))),
            new("request a link's review", typeof(StoryEditorPage), story, "GetStoryForEditAsync",
                Raise<StoryPropertiesForm>(f => f.OnRequestLinkVerification.InvokeAsync(71))),
            new("save a chapter", typeof(ChapterEditorPage), chapter, "GetChapterForEditAsync",
                change<ChapterEditorPage>(p => p.IsPublished = true), cut => cut.Find("form").Submit()),
            new("publish a chapter", typeof(ChapterEditorPage), chapter, "GetChapterForEditAsync", Press("Publish")),
            new("set as default", typeof(ChapterEditorPage), chapter, "GetChapterVersionsAsync", Press("Set as default")),
            new("add a version", typeof(ChapterEditorPage), chapter, "GetChapterVersionsAsync", Press("+ Add alternate version")),
            new("import a version", typeof(ChapterEditorPage), chapter, "GetChapterVersionsAsync",
                Raise<ChapterFileImport>(i => i.OnImported.InvokeAsync(new("A title", "<p>Text</p>", 1, []))), Press("Add as new version")),
        ];
    }

    [Theory]
    [MemberData(nameof(Cases), DisableDiscoveryEnumeration = true)]
    public async Task AFailedReload_SaysTheActionWentThrough_AndKeepsWhatWasShown(Case @case)
    {
        await FailsAsync(@case, new SessionExpiredException(), new SessionExpiredException().Message, signInLinks: 1);
        // The generic message's "try again" would have the accepted action taken a second time.
        await FailsAsync(@case, new InvalidOperationException("A fault."), "Reload the page", signInLinks: 0);
    }

    public static IEnumerable<object[]> ConfirmedByAToast() =>
        Cases().Cast<object[]>().Where(row => ((Case)row[0]).Action is "book" or "grant" or "assign an admin");

    // Once: where the reload fails, its message confirms the action instead.
    [Theory]
    [MemberData(nameof(ConfirmedByAToast), DisableDiscoveryEnumeration = true)]
    public async Task AnActionConfirmedByAToast_IsConfirmedOnce_WhenItsReloadSucceeds(Case @case)
    {
        await using AnswerDesk desk = new();
        List<string> toasts = ToastsShown(desk);
        IRenderedComponent<DynamicComponent> cut = desk.Open(@case.Component, @case.Parameters);
        await desk.SettleAsync();
        foreach (Action<IRenderedComponent<DynamicComponent>> step in @case.Act)
        {
            step(cut);
            await desk.SettleAsync();
        }

        toasts.Should().ContainSingle();
        cut.FindAll("[role='alert']").Should().BeEmpty();
    }

    private static List<string> ToastsShown(AnswerDesk desk)
    {
        List<string> toasts = [];
        desk.Services.GetRequiredService<IToastService>().OnShow += toast => toasts.Add(toast.Text);
        return toasts;
    }

    private static async Task FailsAsync(Case @case, Exception failure, string says, int signInLinks)
    {
        await using AnswerDesk desk = new();
        List<string> toasts = ToastsShown(desk);
        IRenderedComponent<DynamicComponent> cut = desk.Open(@case.Component, @case.Parameters);
        await desk.SettleAsync();
        foreach (Action<IRenderedComponent<DynamicComponent>> step in @case.Act[..^1])
        {
            step(cut);
            await desk.SettleAsync();
        }
        int rows = cut.FindAll("h1, li, tr").Count;

        desk.HoldNext(@case.Held, failure);
        @case.Act[^1](cut);
        await desk.SettleAsync();
        desk.Held.Should().Be(@case.Held, "the page reloads after the action");
        await desk.ReleaseAsync();

        cut.FindAll("[role='alert']").Where(a => a.TextContent.Contains("out of date")).Should().ContainSingle()
            .Which.TextContent.Should().Contain(says);
        cut.FindAll("[role='alert']").Should().ContainSingle("it confirms the action, and nothing else does");
        toasts.Should().BeEmpty();
        cut.SignInLinks().Should().Be(signInLinks);
        cut.Markup.Should().NotContain("Loading").And.NotContain("try again");
        cut.FindAll("h1, li, tr").Should().HaveCountGreaterThanOrEqualTo(rows);
    }

    [Fact]
    public async Task APostedComment_WhoseReloadFails_LeavesThePagerOnThePageShown()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CommentSection), new Route { ["GroupId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer });
        await desk.SettleAsync();
        Raise<PaginationControls>(p => p.OnPageChanged.InvokeAsync(2))(cut);
        await desk.SettleAsync();

        desk.HoldNext(nameof(ICommentReadService.GetGroupCommentsAsync), new SessionExpiredException());
        _ = cut.InvokeAsync(() => cut.FindComponents<CommentEditor>().Last().Instance.OnSave.InvokeAsync("<p>Posted</p>"));
        await desk.SettleAsync();
        await desk.ReleaseAsync();

        cut.FindComponent<PaginationControls>().Instance.CurrentPage.Should().Be(2);
    }

    [Fact]
    public async Task AnAddedArc_WhoseReloadFails_IsNotAddedAgainByTheNextSave()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(StoryArcManagerPanel), new Route { ["StoryId"] = 7 });
        await desk.SettleAsync();
        Press("+ Add arc")(cut);

        desk.HoldNext(nameof(IStoryArcReadService.GetArcsForStoryAsync), new SessionExpiredException());
        Press("Add")(cut);
        await desk.SettleAsync();
        await desk.ReleaseAsync();
        cut.FindAll("button").Last(b => b.TextContent.Trim() == "Save").Click();
        await desk.SettleAsync();

        desk.Calls.Select(c => c[..c.IndexOf('(')]).Where(c => c.EndsWith("ArcAsync")).Should().Equal("CreateArcAsync", "UpdateArcAsync");
    }

    [Fact]
    public async Task AReadItLater_WhosePageCannotReReadTheMarks_SaysItWasSaved()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(RecommendationSection), new Route
        {
            ["StoryId"] = 7,
            ["CurrentUserId"] = AnswerDesk.Viewer,
            ["OnReadItLaterSaved"] = EventCallback.Factory.Create(this, () => throw new InvalidOperationException("A fault.")),
        });
        await desk.SettleAsync();
        RecommendationSection section = cut.FindComponent<RecommendationSection>().Instance;
        section.Recs = [section.Recs![0] with { Status = RecommendationStatusEnum.Approved }];
        cut.FindComponent<RecommendationSection>().Render();

        Raise<RecommendationCard>(c => c.OnReadItLater.InvokeAsync(c.Rec.RecommendationId))(cut);
        await desk.SettleAsync();

        desk.Calls.Should().Contain(c => c.StartsWith(nameof(IUserStoryInteractionWriteService.SetReadItLaterFromRecommendationAsync)));
        cut.Find("[role='alert']").TextContent.Should().Contain("saved to Read It Later").And.NotContain("try again");
    }

    [Fact]
    public async Task ACreatedChapter_WhoseNumberCannotBeRead_IsSaidToBeCreated_AndCannotBeCreatedAgain()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ChapterEditorPage), new Route { ["StoryId"] = 7 });
        await desk.SettleAsync();

        desk.HoldNext(nameof(IChapterReadService.GetChapterListAsync), new SessionExpiredException());
        cut.Find("form").Submit();
        await desk.SettleAsync();
        await desk.ReleaseAsync();

        desk.Calls.Should().ContainSingle(c => c.StartsWith("CreateChapterAsync("));
        cut.Find("[role='alert']").TextContent.Should().Contain("The chapter was created").And.Contain(new SessionExpiredException().Message);
        cut.SignInLinks().Should().Be(1);
        cut.FindAll("form").Should().BeEmpty("a second Create would add the chapter again");
        cut.Find("a[href='/story/7/edit']").TextContent.Should().Contain("Back to the story", "it lists the chapter");
        desk.JSInterop.Invocations["canalaveDeviceStore.clear"].Should().ContainSingle("the backup would offer the same text for a new chapter");
    }

    [Fact]
    public async Task AUsersPageLeftOutOfDate_SaysSoUntilAnAcceptedActionHasReadItAgain()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModUsersPage), new Route { ["UserId"] = 7 });
        await desk.SettleAsync();
        Press("Restore auto-approve")(cut);
        cut.Find("#auto-approve-reason").Change("A reason");
        desk.RefuseNext(nameof(IModerationReadService.GetUserModerationHistoryAsync), new SessionExpiredException());
        Press("Confirm")(cut);
        await desk.SettleAsync();
        Action<IRenderedComponent<DynamicComponent>> warn = Raise<AccountActionPanel>(p => p.OnConfirm.InvokeAsync(new("A reason", null)));

        Press("Warn")(cut);
        desk.RefuseNext(nameof(IModerationWriteService.ApplyAccountActionToUserAsync), new SessionExpiredException());
        warn(cut);
        await desk.SettleAsync();
        cut.FindAll("[role='alert']").Should().HaveCount(2, "nothing has been read again")
            .And.ContainSingle(a => a.TextContent.Contains("out of date"));

        warn(cut);
        await desk.SettleAsync();
        cut.FindAll("[role='alert']").Should().BeEmpty();
    }

    public static TheoryData<Case> Likes() =>
    [
        new("like", typeof(CommentSection), new() { ["GroupId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer }, "GetGroupCommentsAsync",
            Raise<CommentItem>(c => c.OnDelete.InvokeAsync(c.Comment.CommentId)), Raise<ConfirmDialog>(d => d.OnConfirm.InvokeAsync()),
            Raise<CommentItem>(c => c.OnToggleLike.InvokeAsync(c.Comment.CommentId))),
        new("like", typeof(RecommendationSection), new() { ["StoryId"] = 7, ["StoryAuthorId"] = 99, ["CurrentUserId"] = AnswerDesk.Viewer }, "GetForStoryAsync",
            Cards(RecommendationStatusEnum.Approved), Raise<RecommendationCard>(c => c.OnDelete.InvokeAsync(c.Rec.RecommendationId)), Raise<ConfirmDialog>(d => d.OnConfirm.InvokeAsync()),
            Raise<RecommendationCard>(c => c.OnLike.InvokeAsync(c.Rec.RecommendationId))),
    ];

    // A like reads nothing again. The delete before it is accepted or refused, and the reload after it fails.
    [Theory]
    [MemberData(nameof(Likes), DisableDiscoveryEnumeration = true)]
    public async Task ALike_LeavesTheWordThatTheSectionIsOutOfDate(Case @case)
    {
        foreach (bool refused in new[] { false, true })
        {
            await using AnswerDesk desk = new();
            IRenderedComponent<DynamicComponent> cut = desk.Open(@case.Component, @case.Parameters);
            await desk.SettleAsync();
            foreach (Action<IRenderedComponent<DynamicComponent>> step in @case.Act[..^2]) step(cut);
            if (refused) desk.RefuseNext(@case.Component == typeof(CommentSection) ? "DeleteCommentAsync" : "DeleteAsync", new KeyNotFoundException());
            desk.HoldNext(@case.Held, new InvalidOperationException("A fault."));
            @case.Act[^2](cut);
            await desk.SettleAsync();
            await desk.ReleaseAsync();

            @case.Act[^1](cut);
            await desk.SettleAsync();

            desk.Calls.Should().Contain(c => c.StartsWith("ToggleLikeAsync("));
            cut.Find("[role='alert']").TextContent.Should().Contain("out of date").And.NotContain(ExceptionPresenter.NotFoundMessage)
                .And.NotContain("try again", "it would read as the like's own refusal");
        }
    }

    [Fact]
    public async Task AFanonGroupLinkedAgain_LeavesNoRefusalOfItsNotification()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(FanonAxisPage), new Route { ["AxisSlug"] = "characters" });
        await desk.SettleAsync();
        desk.RefuseNext(nameof(IFanonWriteService.NotifyNewAuthorsAsync), new KeyNotFoundException());
        Press("Notify 100 new authors")(cut);
        await desk.SettleAsync();
        cut.FindAll("[role='alert']").Should().ContainSingle();
        // The link is gone, as the refusal says.
        FanonAxisPage page = cut.FindComponent<FanonAxisPage>().Instance;
        page.Groups = [page.Groups![0] with { LinkedTargetTag = null }];
        cut.FindComponent<FanonAxisPage>().Render();

        Press("Link to tag…")(cut);
        cut.Find("[placeholder='New tag name']").Change("A name");
        Press("Create “A name” and notify")(cut);
        await desk.SettleAsync();

        desk.Calls.Should().Contain(c => c.StartsWith(nameof(IFanonWriteService.LinkGroupAsync)));
        cut.FindAll("[role='alert']").Should().BeEmpty();
    }

    // The second action is answered while the first one's reload is still on its way, and its refusal shows in the same place.
    [Fact]
    public Task AReloadThatSucceeds_LeavesTheRefusalOfAStoryAddedMeanwhile() =>
        LeavesTheLaterRefusalAsync(typeof(GroupPage), new() { ["GroupId"] = 7 }, "GetByIdAsync", "AddStoryAsync",
            first: Raise<StoryTitlePicker>(p => p.OnStorySelected.InvokeAsync(new(1, "A story", "author"))),
            second: Raise<StoryTitlePicker>(p => p.OnStorySelected.InvokeAsync(new(2, "Another", "author"))), before: Press("+ Add Story"));

    [Fact]
    public Task ARefreshedConversationList_LeavesTheRefusalOfTheOlderMessagesAskedForMeanwhile() =>
        LeavesTheLaterRefusalAsync(typeof(MessagesPage), new() { ["ConversationId"] = 7 }, "GetConversationsAsync", "GetConversationThreadAsync",
            first: Raise<MessageThread>(t => t.OnSendReply.InvokeAsync("<p>A reply</p>")),
            second: Raise<MessageThread>(t => t.OnLoadOlderMessages.InvokeAsync()));

    public sealed record Overlap(Type Component, Route Parameters, string Refused, string Accepted, string Read, string Typed,
        Action<IRenderedComponent<DynamicComponent>>[] Before, Action<IRenderedComponent<DynamicComponent>> First,
        Action<IRenderedComponent<DynamicComponent>> Second, Action<IRenderedComponent<DynamicComponent>> Third)
    {
        public override string ToString() => $"{Component.Name} {Refused} {Accepted}";
    }

    public static TheoryData<Overlap> Overlaps()
    {
        Route comments = new() { ["GroupId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer };
        Route recs = new() { ["StoryId"] = 7, ["StoryAuthorId"] = AnswerDesk.Viewer, ["CurrentUserId"] = AnswerDesk.Viewer };
        Action<IRenderedComponent<DynamicComponent>> highlight(int nth) =>
            RaiseNth<RecommendationCard>(nth, c => c.OnToggleHighlight.InvokeAsync(c.Rec.RecommendationId));
        Action<IRenderedComponent<DynamicComponent>> delete(int nth) => cut =>
        {
            RaiseNth<CommentItem>(nth, c => c.OnDelete.InvokeAsync(c.Comment.CommentId))(cut);
            Raise<ConfirmDialog>(d => d.OnConfirm.InvokeAsync())(cut);
        };
        Action<IRenderedComponent<DynamicComponent>> share(int nth) => cut =>
        {
            cut.FindAll("[aria-label='More actions']")[nth].Click();
            Press("Make public")(cut);
        };
        Action<IRenderedComponent<DynamicComponent>>[] act = [TwoToClaim, Press("Act"), cut => cut.Find("#action-notes").Change("typed")];
        const string notes = "#action-notes";

        return
        [
            new(typeof(RecommendationSection), recs, "RequestRevisionAsync", "SetHighlightedByAuthorAsync", "GetForStoryAsync", "textarea",
                [Cards(RecommendationStatusEnum.Approved), Raise<RecommendationCard>(c => c.OnRequestRevision.InvokeAsync(c.Rec.RecommendationId)),
                    cut => cut.Find("textarea").Input("typed")],
                Press("Send revision request"), highlight(0), highlight(1)),
            new(typeof(CommentSection), comments, "EditCommentAsync", "DeleteCommentAsync", "GetGroupCommentsAsync", "[aria-label='Cancel']",
                [Raise<CommentItem>(c => c.OnEdit.InvokeAsync(c.Comment.CommentId))],
                Raise<CommentItem>(c => c.OnEditSave.InvokeAsync("<p>typed</p>")), delete(0), delete(1)),
            new(typeof(ModReportsPage), [], "ResolveNoActionAsync", "ClaimReportAsync", "GetReportQueueAsync", notes,
                act, Press("No action"), PressNth("Claim", 0), PressNth("Claim", 1)),
            new(typeof(ModReportsPage), [], "ClaimReportAsync", "ResolveNoActionAsync", "GetReportQueueAsync", "table",
                act, PressNth("Claim", 0), PressNth("Claim", 1), Press("No action")),
            new(typeof(SavedTagSelectionLoadFlyout), [], "UpdateAsync", "UpdateAsync", "GetMySelectionsAsync", "textarea",
                [Press("Load saved"), cut => cut.Find("[aria-label='More actions']").Click(), Press("Rename / edit note"),
                    cut => cut.Find("textarea").Input("typed")],
                Press("Save"), share(1), share(0)),
        ];
    }

    // All three are clicked before any is answered. The first is refused, the second accepted while its reload fails,
    // and the third is accepted and read again.
    [Theory]
    [MemberData(nameof(Overlaps), DisableDiscoveryEnumeration = true)]
    public async Task ARefusal_OutlastsTheReloadsOfTheActionsAcceptedAfterIt(Overlap overlap)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(overlap.Component, overlap.Parameters);
        await desk.SettleAsync();
        foreach (Action<IRenderedComponent<DynamicComponent>> step in overlap.Before)
        {
            step(cut);
            await desk.SettleAsync();
        }
        string alerts() => string.Join(' ', cut.FindAll("[role='alert']").Select(a => a.TextContent));

        desk.RefuseNext(overlap.Refused, new InvalidOperationException("A fault."));
        overlap.First(cut);
        desk.RefuseNext(overlap.Read, new SessionExpiredException());
        overlap.Second(cut);
        desk.HoldNext(overlap.Accepted);
        overlap.Third(cut);
        await desk.SettleAsync();
        desk.Held.Should().Be(overlap.Accepted);
        alerts().Should().Contain(ExceptionPresenter.GenericMessage).And.Contain("out of date");
        cut.SignInLinks().Should().Be(1, "the reload's session had expired, not the action's");

        await desk.ReleaseAsync();

        alerts().Should().Contain(ExceptionPresenter.GenericMessage).And.NotContain("out of date", "it has been read again");
        cut.SignInLinks().Should().Be(0);
        cut.FindAll(overlap.Typed).Should().ContainSingle("what was refused is still open")
            .Which.GetAttribute("value").Should().BeOneOf("typed", null);
    }

    [Fact]
    public async Task ARefusedAdminAssignment_KeepsItsMessage_WhenALeaveIsAcceptedAfterIt()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(GroupPage), new Route { ["GroupId"] = 7 });
        await desk.SettleAsync();
        desk.RefuseNext(nameof(IModerationWriteService.AssignGroupAdminAsync), new KeyNotFoundException());
        await AssignAnAdminAsync(desk, cut);
        desk.HoldNext(nameof(IGroupWriteService.LeaveAsync));
        Press("Leave")(cut);
        await desk.SettleAsync();
        cut.Find("[role='alert']").TextContent.Should().Contain(ExceptionPresenter.NotFoundMessage);

        await desk.ReleaseAsync();

        cut.Find("[role='alert']").TextContent.Should().Contain(ExceptionPresenter.NotFoundMessage);
        AnswerDesk.Move(cut, new Route { ["GroupId"] = 8 });
        await desk.SettleAsync();
        cut.FindAll("[role='alert']").Should().BeEmpty("it was the other group's");
    }

    [Fact]
    public async Task ARefusedAdminAssignment_TakesItsMessageAlong_WhenAnotherIsSent()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(GroupPage), new Route { ["GroupId"] = 7 });
        await desk.SettleAsync();
        desk.RefuseNext(nameof(IModerationWriteService.AssignGroupAdminAsync), new KeyNotFoundException());
        await AssignAnAdminAsync(desk, cut);
        await desk.SettleAsync();
        cut.Find("[role='alert']").TextContent.Should().Contain(ExceptionPresenter.NotFoundMessage);

        desk.HoldNext(nameof(IModerationWriteService.AssignGroupAdminAsync));
        await AssignAnAdminAsync(desk, cut);
        await desk.SettleAsync();

        desk.Held.Should().NotBeNull();
        cut.FindAll("[role='alert']").Should().BeEmpty("it was the one before's");
    }

    [Fact]
    public async Task AGroupLeftOutOfDateByAnAssignment_SaysSo_UntilTheNextOnesRefusalHasReadItAgain()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(GroupPage), new Route { ["GroupId"] = 7 });
        await desk.SettleAsync();
        desk.RefuseNext(nameof(IGroupReadService.GetByIdAsync), new InvalidOperationException("A fault."));
        await AssignAnAdminAsync(desk, cut);
        await desk.SettleAsync();
        desk.HoldNext(nameof(IModerationWriteService.AssignGroupAdminAsync), new KeyNotFoundException());
        await AssignAnAdminAsync(desk, cut);
        await desk.SettleAsync();
        cut.FindAll("[role='alert']").Should().ContainSingle().Which.TextContent.Should().Contain("out of date");

        await desk.ReleaseAsync();

        cut.FindAll("[role='alert']").Should().ContainSingle().Which.TextContent.Should().Contain(ExceptionPresenter.NotFoundMessage);
    }

    /// <summary>Sends an assignment from the rescue panel of a group left with no admin, still to be answered.</summary>
    private static async Task AssignAnAdminAsync(AnswerDesk desk, IRenderedComponent<DynamicComponent> cut)
    {
        GroupPage page = cut.FindComponent<GroupPage>().Instance;
        page.Group = page.Group! with { AdminCount = 0 };
        cut.FindComponent<GroupPage>().Render();
        await desk.SettleAsync();
        cut.Find("select[id^='group-rescue-member']").Change(cut.Find("select[id^='group-rescue-member'] option:last-child").GetAttribute("value"));
        cut.Find("textarea[id^='group-rescue-notes']").Input("Asked by mail");
        Press("Assign as admin")(cut);
    }

    [Fact]
    public async Task AnAccountsReview_IsConfirmedOnce_WhetherItsAccountsCanBeReadAgainOrNot()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SettingsPage), new Route());
        await desk.SettleAsync();
        Action<IRenderedComponent<DynamicComponent>> request =
            Raise<ExternalAccountsSettingsForm>(f => f.OnSubmitAccount.InvokeAsync(new(1, "https://example.org/me", "me")));

        desk.RefuseNext(nameof(IExternalVerificationReadService.GetMyExternalAccountsAsync), new InvalidOperationException("A fault."));
        request(cut);
        await desk.SettleAsync();
        cut.FindAll("[role='alert']").Should().ContainSingle().Which.TextContent.Should().Contain("Your request was sent");

        request(cut);
        await desk.SettleAsync();
        cut.FindAll("[role='alert']").Should().ContainSingle().Which.TextContent.Should().Contain("Verification requested");
    }

    // The text left in the box would otherwise be sent again: the other messages say nothing of the reply.
    [Fact]
    public async Task ASentReply_WhoseBoxCannotBeEmptied_SaysSo_BesideARefusalAndAListOutOfDate()
    {
        await using AnswerDesk desk = new();
        desk.JSInterop.SetupVoid("canalaveEditor.loadHtml", _ => true).SetException(new InvalidOperationException("A fault."));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(MessagesPage), new Route { ["ConversationId"] = 7 });
        await desk.SettleAsync();
        desk.HoldNext(nameof(IMessagingReadService.GetConversationThreadAsync), new UnauthorizedAccessException());
        Raise<MessageThread>(t => t.OnLoadOlderMessages.InvokeAsync())(cut);
        desk.RefuseNext(nameof(IMessagingReadService.GetConversationsAsync), new SessionExpiredException());
        Raise<MessageThread>(t => t.OnSendReply.InvokeAsync("<p>A reply</p>"))(cut);
        await desk.SettleAsync();
        await desk.ReleaseAsync();

        string alerts = string.Join(' ', cut.FindAll("[role='alert']").Select(a => a.TextContent));
        alerts.Should().Contain("Your reply was sent, but its text is still in the box.")
            .And.Contain("out of date").And.Contain(ExceptionPresenter.PermissionMessage);
        cut.SignInLinks().Should().Be(1);
    }

    [Fact]
    public async Task AConversationListLeftOutOfDate_SaysSo_BesideARefusedArchivedTab_UntilItIsReadAgain()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(MessagesPage), new Route { ["ConversationId"] = 7 });
        await desk.SettleAsync();
        string alerts() => string.Join(' ', cut.FindAll("[role='alert']").Select(a => a.TextContent));
        Action<IRenderedComponent<DynamicComponent>> reply = Raise<MessageThread>(t => t.OnSendReply.InvokeAsync("<p>A reply</p>"));
        desk.HoldNext(nameof(IMessagingReadService.GetConversationsAsync), new InvalidOperationException("A fault."));
        reply(cut);
        await desk.SettleAsync();
        desk.RefuseNext(nameof(IMessagingReadService.GetConversationsAsync), new UnauthorizedAccessException());
        Press("Archived")(cut);
        await desk.SettleAsync();
        await desk.ReleaseAsync();
        alerts().Should().Contain(ExceptionPresenter.PermissionMessage).And.Contain("out of date");

        Press("Inbox")(cut);
        await desk.SettleAsync();
        alerts().Should().Contain("out of date", "the Inbox shows the list it had").And.NotContain(ExceptionPresenter.PermissionMessage);

        reply(cut);
        await desk.SettleAsync();
        alerts().Should().BeEmpty();
    }

    [Fact]
    public async Task AStoryRefusedByAGroup_LeavesThePickerOpen()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(GroupPage), new Route { ["GroupId"] = 7 });
        await desk.SettleAsync();
        Press("+ Add Story")(cut);
        Action<IRenderedComponent<DynamicComponent>> pick = Raise<StoryTitlePicker>(p => p.OnStorySelected.InvokeAsync(new(1, "A story", "author")));

        desk.RefuseNext(nameof(IGroupWriteService.AddStoryAsync), new UnauthorizedAccessException());
        pick(cut);
        await desk.SettleAsync();
        cut.Find("[role='alert']").TextContent.Should().Contain(ExceptionPresenter.PermissionMessage);
        cut.FindComponents<StoryTitlePicker>().Should().ContainSingle();

        pick(cut);
        await desk.SettleAsync();
        cut.FindAll("[role='alert']").Should().BeEmpty();
        cut.FindComponents<StoryTitlePicker>().Should().BeEmpty();
    }

    public static TheoryData<Case> Repeated()
    {
        Route comments = new() { ["GroupId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer };
        Route recs = new() { ["StoryId"] = 7, ["StoryAuthorId"] = AnswerDesk.Viewer, ["CurrentUserId"] = AnswerDesk.Viewer };
        Route readersRecs = new() { ["StoryId"] = 7, ["StoryAuthorId"] = 99, ["CurrentUserId"] = AnswerDesk.Viewer };
        return
        [
            new("press", typeof(RecommendationSection), recs, "SetHighlightedByAuthorAsync", Cards(RecommendationStatusEnum.Approved),
                Raise<RecommendationCard>(c => c.OnToggleHighlight.InvokeAsync(c.Rec.RecommendationId))),
            new("press", typeof(RecommendationSection), recs, "UnblockAsync", Cards(RecommendationStatusEnum.Rejected),
                Raise<RecommendationCard>(c => c.OnUnblock.InvokeAsync(c.Rec.RecommendationId))),
            new("press", typeof(RecommendationSection), recs, "RequestRevisionAsync",
                Raise<RecommendationCard>(c => c.OnRequestRevision.InvokeAsync(c.Rec.RecommendationId)), cut => cut.Find("textarea").Input("A note"),
                cut => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == "Send revision request").Click())),
            new("press", typeof(RecommendationSection), readersRecs, "SubmitAsync", Press("Recommend this story"),
                Raise<RecommendationEditor>(e => e.OnSave.InvokeAsync("<p>Read it</p>"))),
            new("press", typeof(ModReportsPage), [], "ClaimReportAsync", TwoToClaim, Press("Claim")),
            new("press", typeof(CommentSection), comments, "EditCommentAsync",
                Raise<CommentItem>(c => c.OnEdit.InvokeAsync(c.Comment.CommentId)), Raise<CommentItem>(c => c.OnEditSave.InvokeAsync("<p>Edited</p>"))),
            new("press", typeof(CommentSection), comments, "PostGroupCommentAsync",
                Raise<CommentEditor>(e => e.OnSave.InvokeAsync("<p>Posted</p>"))),
            new("press", typeof(MessagesPage), new() { ["ConversationId"] = 7 }, "GetConversationThreadAsync",
                Raise<MessageThread>(t => t.OnLoadOlderMessages.InvokeAsync())),
        ];
    }

    // Sent twice, the first could be refused and the second stored, and the first one's refusal would stay over it.
    [Theory]
    [MemberData(nameof(Repeated), DisableDiscoveryEnumeration = true)]
    public async Task APressRepeatedBeforeItsAnswer_IsSentOnce_AndGoesOutAgainOnceRefused(Case @case)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(@case.Component, @case.Parameters);
        await desk.SettleAsync();
        foreach (Action<IRenderedComponent<DynamicComponent>> step in @case.Act[..^1])
        {
            step(cut);
            await desk.SettleAsync();
        }
        int already = desk.Calls.Count;
        int sent() => desk.Calls.Skip(already).Count(c => c.StartsWith(@case.Held + "("));

        desk.HoldNext(@case.Held, new InvalidOperationException("A fault."));
        @case.Act[^1](cut);
        @case.Act[^1](cut);
        await desk.SettleAsync();
        sent().Should().Be(1);
        await desk.ReleaseAsync();
        cut.Find("[role='alert']").TextContent.Should().Contain(ExceptionPresenter.GenericMessage);

        @case.Act[^1](cut);
        await desk.SettleAsync();
        sent().Should().Be(2);
        cut.FindAll("[role='alert']").Should().BeEmpty();
    }

    // The text left in the box would otherwise be posted again: the only message shown would be another action's refusal.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APostedComment_WhoseBoxCannotBeEmptied_SaysItWasPosted_BesideALikeRefusedMeanwhile(bool afterIt)
    {
        await using AnswerDesk desk = new();
        desk.JSInterop.SetupVoid("canalaveEditor.loadHtml", _ => true).SetException(new InvalidOperationException("A fault."));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CommentSection), new Route { ["GroupId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer });
        await desk.SettleAsync();
        Action<IRenderedComponent<DynamicComponent>> post = Raise<CommentEditor>(e => e.OnSave.InvokeAsync("<p>Posted</p>"));
        Action<IRenderedComponent<DynamicComponent>> like = Raise<CommentItem>(c => c.OnToggleLike.InvokeAsync(c.Comment.CommentId));
        if (afterIt)
        {
            desk.HoldNext(nameof(ICommentWriteService.ToggleLikeAsync), new UnauthorizedAccessException());
            like(cut);
            post(cut);
        }
        else
        {
            desk.HoldNext(nameof(ICommentWriteService.PostGroupCommentAsync));
            post(cut);
            desk.RefuseNext(nameof(ICommentWriteService.ToggleLikeAsync), new UnauthorizedAccessException());
            like(cut);
        }
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        cut.Find("[role='alert']").TextContent.Should().Contain(ExceptionPresenter.PermissionMessage).And.Contain("Your comment was posted");
    }

    /// <summary>Gives every recommendation shown the status named.</summary>
    private static Action<IRenderedComponent<DynamicComponent>> Cards(RecommendationStatusEnum status) => cut =>
    {
        RecommendationSection section = cut.FindComponent<RecommendationSection>().Instance;
        section.Recs = [.. section.Recs!.Select(r => r with { Status = status })];
        cut.FindComponent<RecommendationSection>().Render();
    };

    /// <summary>Puts two reports nobody has claimed under the one the moderator is on.</summary>
    private static void TwoToClaim(IRenderedComponent<DynamicComponent> cut)
    {
        ModReportsPage page = cut.FindComponent<ModReportsPage>().Instance;
        ReportQueueItemDto open = page.Reports![1] with { Status = ReportStatusEnum.Open };
        page.Reports = [page.Reports[0], open, open with { ReportId = open.ReportId + 1 }];
        cut.FindComponent<ModReportsPage>().Render();
    }

    private static async Task LeavesTheLaterRefusalAsync(Type page, Route parameters, string reload, string refused,
        Action<IRenderedComponent<DynamicComponent>> first, Action<IRenderedComponent<DynamicComponent>> second,
        Action<IRenderedComponent<DynamicComponent>>? before = null)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, parameters);
        await desk.SettleAsync();
        before?.Invoke(cut);

        desk.HoldNext(reload);
        first(cut);
        await desk.SettleAsync();
        desk.Held.Should().Be(reload, "the page reloads after the action");
        desk.RefuseNext(refused, new UnauthorizedAccessException());
        second(cut);
        await desk.SettleAsync();
        await desk.ReleaseAsync();

        cut.Find("[role='alert']").TextContent.Should().Contain(ExceptionPresenter.PermissionMessage);
    }
}
