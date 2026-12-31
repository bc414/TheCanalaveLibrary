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
        Route recs = AuthorsRecs;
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
        Action<IRenderedComponent<DynamicComponent>> pickStory = Raise<StoryTitlePicker>(p => p.OnStorySelected.InvokeAsync(new(1, "A story", "author")));
        Action<IRenderedComponent<DynamicComponent>> pickUser = Raise<UserPicker>(p => p.OnUserSelected.InvokeAsync(new(9, "Someone", null, null, [])));
        Action<IRenderedComponent<DynamicComponent>> card(Func<RecommendationCard, EventCallback<RecommendationDto>> callback) =>
            Raise<RecommendationCard>(c => callback(c).InvokeAsync(c.Rec));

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
            new("save a poll", typeof(PollsPage), [], "GetSitePollsAsync", EditAPoll, SaveThePoll),
            new("archive a poll", typeof(PollsPage), [], "GetPollAsync", Press("Archive")),
            new("save a poll", typeof(BlogPostEditorPage), new() { ["BlogPostId"] = 7 }, "GetPollsForBlogPostAsync", EditAPoll, SaveThePoll),
            new("grant", typeof(ModSpotlightPage), [], "GetRecentGrantsAsync", pickUser, Press("Grant slot")),
            new("revoke", typeof(ModSpotlightPage), [], "GetRecentGrantsAsync", Press("Revoke")),
            new("book", typeof(SpotlightRedemptionPage), [], "GetMyBookingsAsync", PickASpotlight, Press("Book the spotlight")),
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
                Raise<CommentItem>(c => c.OnDelete.InvokeAsync(c.Comment)), confirm),
            new("request a revision", typeof(RecommendationSection), recs, "GetForStoryAsync",
                card(c => c.OnRequestRevision), cut => cut.Find("textarea").Input("A note"), Press("Send revision request")),
            new("remove", typeof(RecommendationSection), recs, "GetForStoryAsync", card(c => c.OnRemove), confirm),
            new("leave", typeof(GroupPage), group, "GetByIdAsync", Press("Leave")),
            new("leave", typeof(GroupPage), group, "GetByGroupAsync", Press("Leave")),
            new("assign an admin", typeof(GroupPage), group, "GetByIdAsync",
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
            new("follow", typeof(ProfilePage), new() { ["UserId"] = 7, ["Tab"] = "lists" }, "GetProfileHeaderAsync", Press("Follow")),
            new("follow", typeof(ProfilePage), new() { ["UserId"] = 7, ["Tab"] = "lists" }, "GetRelationshipStateAsync", Press("Follow")),
            new("save a tag", typeof(TagDirectoryPage), [], "GetTagDirectoryAsync",
                cut => cut.Find("[title^='Edit ']").Click(), cut => cut.Find("form").Submit()),
            new("delete a tag", typeof(TagDirectoryPage), [], "GetTagDirectoryAsync", cut => cut.Find("[title^='Delete ']").Click(), confirm),
            new("save an arc", typeof(StoryArcManagerPanel), story, "GetArcsForStoryAsync", Press("Save")),
            new("delete an arc", typeof(StoryArcManagerPanel), story, "GetArcsForStoryAsync", Press("Delete"), confirm),
            new("delete a chapter", typeof(ChapterManagerPanel), story, "GetChapterListAsync", Press("Delete"), confirm),
            new("mark all read", typeof(NotificationsPage), [], "GetFeedAsync", Press("Mark all read")),
            new("reply", typeof(MessagesPage), thread, "GetConversationsAsync", Raise<MessageThread>(t => t.OnSendReply.InvokeAsync("<p>A reply</p>"))),
            new("archive", typeof(MessagesPage), thread, "GetConversationsAsync", Raise<MessageThread>(t => t.OnToggleArchive.InvokeAsync(true))),
            new("share a selection", typeof(SavedTagSelectionLoadFlyout), [], "GetMySelectionsAsync",
                Press("Load saved"), cut => cut.Find("[aria-label='More actions']").Click(), Press("Make public")),
            new("notify new authors", typeof(FanonAxisPage), fanon, "GetGroupsAsync", Press("Notify 100 new authors")),
            new("link a group", typeof(FanonAxisPage), fanon, "GetGroupCountAsync",
                change<FanonAxisPage>(p => p.Groups = [p.Groups![0] with { LinkedTargetTag = null }]), Press("Link to tag…"),
                type("[placeholder='New tag name']", "A name"), Press("Create “A name” and notify")),
            new("restore a dismissed tag", typeof(TagAdoptionsPage), [], "GetMyAdoptionIndexAsync",
                change<TagAdoptionsPage>(p => p.Summaries = [p.Summaries![0] with { IsDismissed = true }]), Press("Restore")),
            new("request an account's review", typeof(SettingsPage), [], "GetMyExternalAccountsAsync",
                Raise<ExternalAccountsSettingsForm>(f => f.OnSubmitAccount.InvokeAsync(new(1, "https://example.org/me", "me", null)))),
            new("request a link's review", typeof(StoryEditorPage), story, "GetStoryForEditAsync",
                Raise<StoryPropertiesForm>(f => f.OnRequestLinkVerification.InvokeAsync((71, null)))),
            new("save a chapter", typeof(ChapterEditorPage), chapter, "GetChapterForEditAsync",
                change<ChapterEditorPage>(p => p.EditSource = p.EditSource! with { IsPublished = true }), cut => cut.Find("form").Submit()),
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
    public async Task AnAdoption_WhoseReloadFails_IsConfirmedByItsResultAlone_AndADismissalByTheAlert()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(TagAdoptionDetailPage), new Route { ["TagId"] = 7 });
        await desk.SettleAsync();

        desk.RefuseNext(nameof(IFanonReadService.GetMyAdoptionPageAsync), new InvalidOperationException("A fault."));
        Press("Adopt")(cut);
        await desk.SettleAsync();
        cut.Markup.Should().Contain("Adopted on");
        cut.Find("[role='alert']").TextContent.Should().Contain("What this page shows is out of date");

        desk.RefuseNext(nameof(IFanonReadService.GetMyAdoptionPageAsync), new InvalidOperationException("A fault."));
        Press("Not my character/setting — dismiss (reversible)")(cut);
        await desk.SettleAsync();
        cut.Find("[role='alert']").TextContent.Should().Contain("Your action went through");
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the moderator goes back to the look-up before the action is answered
    public async Task TheReportedUsers_ThatCouldNotBeReadAgain_SaySo_UntilAnActionHasReadThemAgain(bool leftBefore)
    {
        await using AnswerDesk desk = new();
        Route user = new() { ["UserId"] = 7 }, lookUp = new() { ["UserId"] = null };
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModUsersPage), user);
        await desk.SettleAsync();
        Action<IRenderedComponent<DynamicComponent>> warn = Raise<AccountActionPanel>(p => p.OnConfirm.InvokeAsync(new("A reason", null)));
        async Task moveAsync(Route to)
        {
            AnswerDesk.Move(cut, to);
            await desk.SettleAsync();
        }

        Press("Warn")(cut);
        desk.HoldNext(nameof(IModerationWriteService.ApplyAccountActionToUserAsync));
        desk.RefuseNext(nameof(IModerationReadService.GetReportQueueAsync), new InvalidOperationException("A fault."));
        warn(cut);
        if (leftBefore) await moveAsync(lookUp);
        await desk.ReleaseAsync();
        if (!leftBefore) await moveAsync(lookUp);
        cut.Find("[role='alert']").TextContent.Should().Contain("Your action went through").And.Contain("Reload the page");
        cut.FindAll("tbody tr").Should().NotBeEmpty("they stay as they were read");
        desk.Log.Entries.Should().ContainSingle(e => e.Exception is InvalidOperationException);

        await moveAsync(user);
        cut.FindAll("[role='alert']").Should().BeEmpty("the account has been read since");
        Press("Warn")(cut);
        warn(cut);
        await desk.SettleAsync();
        await moveAsync(lookUp);
        cut.FindAll("[role='alert']").Should().BeEmpty();
    }

    // The action is answered after a move to another user and back, while the account is still being read for that.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AUsersPageLeftAndComeBackToDuringAnAction_LeavesNothingLoading(bool accepted)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModUsersPage), new Route { ["UserId"] = 7 });
        await desk.SettleAsync();
        Press("Warn")(cut);
        if (!accepted) desk.RefuseNext(nameof(IModerationWriteService.ApplyAccountActionToUserAsync), new KeyNotFoundException());
        Raise<AccountActionPanel>(p => p.OnConfirm.InvokeAsync(new("A reason", null)))(cut);
        AnswerDesk.Move(cut, new Route { ["UserId"] = 8 });
        desk.HoldNext(nameof(IModerationReadService.GetUserModerationHistoryAsync));
        AnswerDesk.Move(cut, new Route { ["UserId"] = 7 });
        desk.RefuseNext(nameof(IModerationReadService.GetUserModerationHistoryAsync), new InvalidOperationException("A fault."));

        await desk.SettleAsync();
        cut.Markup.Contains("Loading").Should().Be(!accepted, "the move's own read is still on its way unless the reload took its place");
        await desk.ReleaseAsync();

        cut.Markup.Should().NotContain("Loading").And.NotContain("No user with id");
        cut.Find("[role='alert']").TextContent.Should().Contain(accepted ? "Your action went through" : "Your earlier action on");
        cut.FindAll("[data-testid='trust-line']").Should().HaveCount(accepted ? 0 : 1);
    }

    // The same move, and the reload after the action stops at the list.
    [Fact]
    public async Task TheReportedUsers_ThatCouldNotBeReadAgain_LeaveTheAccountReadForTheMoveBack()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModUsersPage), new Route { ["UserId"] = 7 });
        await desk.SettleAsync();
        Press("Warn")(cut);
        desk.RefuseNext(nameof(IModerationReadService.GetReportQueueAsync), new InvalidOperationException("A fault."));
        Raise<AccountActionPanel>(p => p.OnConfirm.InvokeAsync(new("A reason", null)))(cut);
        AnswerDesk.Move(cut, new Route { ["UserId"] = 8 });
        desk.HoldNext(nameof(IModerationReadService.GetUserModerationHistoryAsync));
        AnswerDesk.Move(cut, new Route { ["UserId"] = 7 });
        await desk.SettleAsync();
        cut.Markup.Should().Contain("Loading");

        await desk.ReleaseAsync();

        cut.FindAll("[data-testid='trust-line']").Should().ContainSingle();
        cut.FindAll("[role='alert']").Should().BeEmpty("the account has been read since");
        AnswerDesk.Move(cut, new Route { ["UserId"] = null });
        cut.Find("[role='alert']").TextContent.Should().Contain("Your action went through");
    }

    public static TheoryData<Case> Refused() =>
    [
        new("a warning", typeof(ModUsersPage), new() { ["UserId"] = 7 }, "GetUserModerationHistoryAsync",
            cut => Press("Warn")(cut), Raise<AccountActionPanel>(p => p.OnConfirm.InvokeAsync(new("A reason", null)))),
        new("an approval", typeof(ModSubmissionsPage), [], "GetPendingSubmissionsAsync", Press("Approve")),
        new("a revoke", typeof(ModSpotlightPage), [], "GetRecentGrantsAsync", Press("Revoke")),
        new("a booking", typeof(SpotlightRedemptionPage), [], "GetMyBookingsAsync", PickASpotlight, Press("Book the spotlight")),
        new("a poll's edit", typeof(PollsPage), [], "GetSitePollsAsync", EditAPoll, SaveThePoll),
        new("a poll's edit", typeof(BlogPostEditorPage), new() { ["BlogPostId"] = 7 }, "GetPollsForBlogPostAsync", EditAPoll, SaveThePoll),
        new("an archived poll", typeof(PollsPage), [], "GetPollAsync", Press("Archive")),
        new("a folder's move", typeof(GroupFolderManagementPage), new() { ["GroupId"] = 7 }, "GetByIdAsync", Press("↓")),
        new("a series' removal", typeof(SeriesCreateEditPage), new() { ["SeriesId"] = 7 }, "GetSeriesByIdAsync", Press("Remove")),
        new("an Author's Pick", typeof(RecommendationSection), AuthorsRecs, "GetForStoryAsync", Cards(RecommendationStatusEnum.Approved), Highlight(0)),
        new("a selection's sharing", typeof(SavedTagSelectionLoadFlyout), [], "GetMySelectionsAsync", Press("Load saved"), Share(0)),
        new("a selection's copy", typeof(ProfilePage), OnTheSelectionsTab, "GetPublicSelectionsByUserAsync", Press("Add to my filters")),
        new("a story's status", typeof(StoryEditorPage), new() { ["StoryId"] = 7 }, "GetStoryForEditAsync",
            Raise<StoryLifecyclePanel>(p => p.OnTransition.InvokeAsync((StoryStatusEnum.PendingApproval, StoryStatusEnum.Draft, null)))),
        new("a link's review", typeof(StoryEditorPage), new() { ["StoryId"] = 7 }, "GetMyExternalAccountsAsync", RequestReview(71)),
        new("a default version", typeof(ChapterEditorPage), OnAChapter, "GetChapterForEditAsync", Press("Set as default")),
    ];

    private static Route OnTheSelectionsTab => new() { ["UserId"] = 7, ["Tab"] = "tag-selections" };
    private static Route OnAChapter => new() { ["StoryId"] = 7, ["ChapterNumber"] = 1, ["VersionOrder"] = 1 };

    /// <summary>Asks for the review of one of a story's links, 71 or 72.</summary>
    private static Action<IRenderedComponent<DynamicComponent>> RequestReview(int linkId) =>
        Raise<StoryPropertiesForm>(f => f.OnRequestLinkVerification.InvokeAsync((linkId, null)));

    private static Action<IRenderedComponent<DynamicComponent>> RemoveAVouch(int userId) => Raise<ProfileBanner>(b => b.OnRemoveVouch.InvokeAsync(userId));

    private static readonly Action<IRenderedComponent<DynamicComponent>> RequestAnAccount =
        Raise<ExternalAccountsSettingsForm>(f => f.OnSubmitAccount.InvokeAsync(new(1, "https://example.org/me", "me", null)));

    private static readonly Action<IRenderedComponent<DynamicComponent>> RemoveAReveal =
        Raise<RevealManagementList>(l => l.OnRemove.InvokeAsync(l.Items[0]));

    [Theory]
    [MemberData(nameof(Refused), DisableDiscoveryEnumeration = true)]
    public async Task ARefusal_WhoseReloadFails_IsNotSaidToBeTriedAgain(Case @case)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(@case.Component, @case.Parameters);
        await desk.SettleAsync();
        foreach (Action<IRenderedComponent<DynamicComponent>> step in @case.Act[..^1]) step(cut);
        await desk.SettleAsync();

        Exception refusal = @case.Component.Name switch
        {
            string name when name.Contains("Spotlight") => new SpotlightValidationException("Refused."),
            nameof(PollsPage) or nameof(BlogPostEditorPage) => new PollValidationException("Refused."),
            nameof(GroupFolderManagementPage) => new GroupValidationException(["Refused."]),
            nameof(SeriesCreateEditPage) => new SeriesValidationException(["Refused."]),
            nameof(RecommendationSection) => new RecommendationValidationException(["Refused."]),
            nameof(SavedTagSelectionLoadFlyout) => new KeyNotFoundException(), // the one refusal it reads again after
            nameof(ProfilePage) => new SavedTagSelectionValidationException(["Refused."]),
            nameof(StoryEditorPage) when @case.Action == "a story's status" => new StoryValidationException(["Refused."]),
            nameof(StoryEditorPage) => new ExternalVerificationValidationException(["Refused."]),
            nameof(ChapterEditorPage) => new ChapterValidationException(["Refused."]),
            _ => new ModerationValidationException(["Refused."]),
        };
        desk.HoldCall(1, refusal);
        @case.Act[^1](cut);
        desk.RefuseNext(@case.Held, new InvalidOperationException("A fault."));
        await desk.ReleaseAsync();

        string.Join(' ', cut.FindAll("[role='alert']").Select(a => a.TextContent)).Should().Contain(ExceptionPresenter.GetUserMessage(refusal))
            .And.Contain("Reload the page").And.NotContain("try again").And.NotContain("went through");
    }

    internal static readonly Action<IRenderedComponent<DynamicComponent>> EditAPoll = Raise<PollView>(p => p.OnEditRequested.InvokeAsync(p.Poll));
    private static readonly Action<IRenderedComponent<DynamicComponent>> SaveThePoll = Raise<PollEditorForm>(p => p.OnSubmit.InvokeAsync());

    /// <summary>A story's recommendations as its author sees them.</summary>
    internal static Route AuthorsRecs => new() { ["StoryId"] = 7, ["StoryAuthorId"] = AnswerDesk.Viewer, ["CurrentUserId"] = AnswerDesk.Viewer };

    internal static Action<IRenderedComponent<DynamicComponent>> Highlight(int nth) =>
        RaiseNth<RecommendationCard>(nth, c => c.OnToggleHighlight.InvokeAsync((c.Rec.RecommendationId, !c.Rec.IsHighlightedByAuthor)));

    /// <summary>Makes a saved tag selection public.</summary>
    private static Action<IRenderedComponent<DynamicComponent>> Share(int nth) => cut =>
    {
        cut.FindAll("[aria-label='More actions']")[nth].Click();
        Press("Make public")(cut);
    };

    /// <summary>Picks a story and a week, as before a booking.</summary>
    private static void PickASpotlight(IRenderedComponent<DynamicComponent> cut)
    {
        Raise<StoryTitlePicker>(p => p.OnStorySelected.InvokeAsync(new(1, "A story", "author")))(cut);
        cut.Find("input[name='spotlight-block']").Change(true);
    }

    public static TheoryData<Case> Likes() =>
    [
        new("like", typeof(CommentSection), new() { ["GroupId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer }, "GetGroupCommentsAsync",
            Raise<CommentItem>(c => c.OnDelete.InvokeAsync(c.Comment)), Raise<ConfirmDialog>(d => d.OnConfirm.InvokeAsync()),
            Raise<CommentItem>(c => c.OnToggleLike.InvokeAsync((c.Comment.CommentId, !c.Comment.IsLikedByCurrentUser)))),
        new("like", typeof(RecommendationSection), new() { ["StoryId"] = 7, ["StoryAuthorId"] = 99, ["CurrentUserId"] = AnswerDesk.Viewer }, "GetForStoryAsync",
            Cards(RecommendationStatusEnum.Approved), Raise<RecommendationCard>(c => c.OnDelete.InvokeAsync(c.Rec.RecommendationId)), Raise<ConfirmDialog>(d => d.OnConfirm.InvokeAsync()),
            Raise<RecommendationCard>(c => c.OnLike.InvokeAsync((c.Rec.RecommendationId, !c.Rec.IsLikedByCurrentUser)))),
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

            desk.Calls.Should().Contain(c => c.StartsWith("SetLikeAsync("));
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

    // The reload after the refusal took the word away as it began, and failed.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FanonGroupsLeftOutOfDate_AreSaidToBe_AfterARefusalWhoseReloadFailsToo_UntilTheyAreReadOrLeft(bool left)
    {
        const string notify = "Notify 100 new authors";
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(FanonAxisPage), new Route { ["AxisSlug"] = "characters" });
        await desk.SettleAsync();
        string alerts() => string.Join(' ', cut.FindAll("[role='alert']").Select(a => a.TextContent));
        desk.RefuseNext(nameof(IFanonReadService.GetGroupsAsync), new InvalidOperationException("A fault."));
        PressNth(notify, 0)(cut);
        await desk.SettleAsync();
        alerts().Should().Contain("the groups below are out of date");

        desk.HoldNext(nameof(IFanonWriteService.NotifyNewAuthorsAsync), new KeyNotFoundException());
        PressNth(notify, 1)(cut);
        desk.RefuseNext(nameof(IFanonReadService.GetGroupsAsync), new InvalidOperationException("A fault."));
        await desk.ReleaseAsync();
        alerts().Should().Contain("the groups below are out of date").And.Contain(ExceptionPresenter.NotFoundMessage);

        if (left)
        {
            desk.RefuseNext(nameof(IFanonReadService.GetGroupsAsync), new InvalidOperationException("A fault."));
            AnswerDesk.Move(cut, new Route { ["AxisSlug"] = "settings" });
        }
        else
        {
            PressNth(notify, 1)(cut);
        }
        await desk.SettleAsync();
        alerts().Should().NotContain("out of date");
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

    [Fact]
    public Task AReloadThatFails_LeavesTheRefusalOfATagRestoredMeanwhile() =>
        LeavesTheLaterRefusalAsync(typeof(TagAdoptionsPage), [], "GetMyAdoptionIndexAsync", "SetDismissedAsync",
            first: PressNth("Restore", 0), second: PressNth("Restore", 1), before: DismissTheTags, reloadFails: true);

    [Fact]
    public Task AQueueThatCannotBeReadAgain_LeavesTheRefusalOfTheOtherQueuesActionMeanwhile() =>
        LeavesTheLaterRefusalAsync(typeof(ModSubmissionsPage), [], "GetPendingLinkVerificationsAsync", "ApproveAccountVerificationAsync",
            first: PressNth("Approve", 2), second: PressNth("Approve", 0), before: Press("Imports"), reloadFails: true); // below the two accounts

    [Fact]
    public Task AFeedThatCannotBeReadAgain_LeavesTheRefusalOfANotificationMarkedMeanwhile() =>
        LeavesTheLaterRefusalAsync(typeof(NotificationsPage), [], "GetFeedAsync", "MarkAsReadAsync",
            first: Press("Mark all read"), second: Raise<NotificationItem>(n => n.OnActivate.InvokeAsync()), reloadFails: true);

    public sealed record Overlap(Type Component, Route Parameters, string Refused, string Accepted, string Read, string Typed,
        Action<IRenderedComponent<DynamicComponent>>[] Before, Action<IRenderedComponent<DynamicComponent>> First,
        Action<IRenderedComponent<DynamicComponent>> Second, Action<IRenderedComponent<DynamicComponent>> Third)
    {
        public override string ToString() => $"{Component.Name} {Refused} {Accepted}";
    }

    public static TheoryData<Overlap> Overlaps()
    {
        Route comments = new() { ["GroupId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer };
        Action<IRenderedComponent<DynamicComponent>> delete(int nth) => cut =>
        {
            RaiseNth<CommentItem>(nth, c => c.OnDelete.InvokeAsync(c.Comment))(cut);
            Raise<ConfirmDialog>(d => d.OnConfirm.InvokeAsync())(cut);
        };
        Action<IRenderedComponent<DynamicComponent>>[] act = [TwoToClaim, Press("Act"), cut => cut.Find("#action-notes").Change("typed")];
        const string notes = "#action-notes";

        return
        [
            new(typeof(RecommendationSection), AuthorsRecs, "RequestRevisionAsync", "SetHighlightedByAuthorAsync", "GetForStoryAsync", "textarea",
                [Cards(RecommendationStatusEnum.Approved), Raise<RecommendationCard>(c => c.OnRequestRevision.InvokeAsync(c.Rec)),
                    cut => cut.Find("textarea").Input("typed")],
                Press("Send revision request"), Highlight(0), Highlight(1)),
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
                Press("Save"), Share(1), Share(0)),
            new(typeof(MyListsPage), [], "CreateListAsync", "DeleteListAsync", "GetMyListsAsync", "[aria-label='New list name']",
                [cut => cut.Find("[aria-label='New list name']").Input("typed")], Press("Create list"), DeleteAList(0), DeleteAList(1)),
            new(typeof(CustomListPage), new() { ["ListId"] = 7 }, "RenameListAsync", "RemoveStoryAsync", "GetListDetailAsync", "[aria-label='List name']",
                [Press("Rename"), cut => cut.Find("[aria-label='List name']").Input("typed")],
                Press("Save"), PressNth("✕ Remove", 0), PressNth("✕ Remove", 1)),
            new(typeof(GroupPage), new() { ["GroupId"] = 7 }, "AddStoryAsync", "UnassignStoryFromFolderAsync", "GetByIdAsync", "[aria-labelledby='group-add-story-label']",
                [Press("+ Add Story")], Raise<StoryTitlePicker>(p => p.OnStorySelected.InvokeAsync(new(1, "A story", "author"))),
                Press("Leave"), Press("×")),
            new(typeof(TagAdoptionDetailPage), new() { ["TagId"] = 7 }, "SetDismissedAsync", "AdoptAsync", "GetMyAdoptionPageAsync", "h1",
                [], Press("Not my character/setting — dismiss (reversible)"), PressNth("Adopt", 0), PressNth("Adopt", 1)),
            new(typeof(ProfilePage), new() { ["UserId"] = 7, ["Tab"] = "lists" }, "RemoveVouchAsync", "RemoveVouchAsync", "GetProfileHeaderAsync",
                "[aria-label='Profile tabs']", [], RemoveAVouch(8), RemoveAVouch(9), RemoveAVouch(10)),
            new(typeof(StoryEditorPage), new() { ["StoryId"] = 7 }, "RemoveCoverArtAsync", "RequestLinkVerificationAsync", "GetStoryForEditAsync", "#story-title",
                [cut => cut.Find("#story-title").Change("typed")], Raise<StoryPropertiesForm>(f => f.OnRemoveCover.InvokeAsync()), RequestReview(71), RequestReview(72)),
            new(typeof(ChapterEditorPage), OnAChapter, "UpdateChapterContentAsync", "AddAlternateVersionAsync", "GetChapterForEditAsync", "#chapter-title",
                [cut => cut.Find("#chapter-title").Change("typed"), Raise<ChapterFileImport>(i => i.OnImported.InvokeAsync(new("A title", "<p>Text</p>", 1, [])))],
                Press("Publish"), Press("Add as new version"), Press("+ Add alternate version")),
        ];
    }

    private static Action<IRenderedComponent<DynamicComponent>> DeleteAList(int nth) => cut =>
    {
        cut.FindAll("[aria-label^='Delete list ']")[nth].Click();
        Raise<ConfirmDialog>(d => d.OnConfirm.InvokeAsync())(cut);
    };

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

    // Only a request reads the accounts again, and the settings page takes the next one once the last is answered.
    [Fact]
    public async Task ARefusedReveal_OutlastsTheReloadOfARequestAcceptedAfterIt_WhetherOrNotThatFails()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SettingsPage), new Route());
        await desk.SettleAsync();
        string alerts() => string.Join(' ', cut.FindAll("[role='alert']").Select(a => a.TextContent));

        desk.RefuseNext("RemoveAsync", new InvalidOperationException("A fault."));
        RemoveAReveal(cut);
        desk.RefuseNext("GetMyExternalAccountsAsync", new SessionExpiredException());
        RequestAnAccount(cut);
        await desk.SettleAsync();
        alerts().Should().Contain(ExceptionPresenter.GenericMessage).And.Contain("out of date");
        cut.SignInLinks().Should().Be(1, "the reload's session had expired, not the action's");

        desk.RefuseNext("RemoveAsync", new InvalidOperationException("A fault."));
        RemoveAReveal(cut);
        RequestAnAccount(cut);
        await desk.SettleAsync();
        alerts().Should().Contain(ExceptionPresenter.GenericMessage).And.Contain("Verification requested")
            .And.NotContain("out of date", "they have been read again");
        cut.SignInLinks().Should().Be(0);
    }

    [Fact]
    public async Task ARefusedAdminAssignment_KeepsItsMessage_WhenALeaveIsAcceptedAfterIt()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(GroupPage), new Route { ["GroupId"] = 7 });
        await desk.SettleAsync();
        desk.RefuseNext(nameof(IModerationWriteService.AssignGroupAdminAsync), new KeyNotFoundException());
        AssignAnAdmin(cut);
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
        AssignAnAdmin(cut);
        await desk.SettleAsync();
        cut.Find("[role='alert']").TextContent.Should().Contain(ExceptionPresenter.NotFoundMessage);

        desk.HoldNext(nameof(IModerationWriteService.AssignGroupAdminAsync));
        AssignAnAdmin(cut);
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
        AssignAnAdmin(cut);
        await desk.SettleAsync();
        desk.HoldNext(nameof(IModerationWriteService.AssignGroupAdminAsync), new KeyNotFoundException());
        AssignAnAdmin(cut);
        await desk.SettleAsync();
        cut.FindAll("[role='alert']").Should().ContainSingle().Which.TextContent.Should().Contain("out of date");

        await desk.ReleaseAsync();

        cut.FindAll("[role='alert']").Should().ContainSingle().Which.TextContent.Should().Contain(ExceptionPresenter.NotFoundMessage);
    }

    // Neither the panel nor the comments are made again while the group is.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAdminAssignment_LeavesWhatIsTypedOnTheGroupsPage(bool refused)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(GroupPage), new Route { ["GroupId"] = 7 });
        await desk.SettleAsync();
        CommentSection comments = cut.FindComponent<CommentSection>().Instance;
        if (refused) desk.RefuseNext(nameof(IModerationWriteService.AssignGroupAdminAsync), new KeyNotFoundException());
        desk.HoldNext(nameof(IGroupReadService.GetByIdAsync));
        AssignAnAdmin(cut);
        await desk.SettleAsync();
        desk.Held.Should().NotBeNull();

        await desk.ReleaseAsync();

        cut.FindComponent<CommentSection>().Instance.Should().BeSameAs(comments);
        cut.Find("textarea[id^='group-rescue-notes']").GetAttribute("value").Should().Be(refused ? "Asked by mail" : "");
        cut.Find("select[id^='group-rescue-member']").GetAttribute("value").Should().Be(
            refused ? cut.Find("select[id^='group-rescue-member'] option:last-child").GetAttribute("value") : null);
    }

    [Fact]
    public async Task AnAdminAssignment_RefusedBecauseTheMemberLeft_KeepsTheNotesAlone()
    {
        FakeGroupWriteService groups = new() { Members = [new(21, "Ash", null, GroupRole.Member, default), new(22, "Dawn", null, GroupRole.Member, default)] };
        await using AnswerDesk desk = new(services => services.AddSingleton<IGroupReadService>(groups));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(GroupPage), new Route { ["GroupId"] = 7 });
        await desk.SettleAsync();
        desk.RefuseNext(nameof(IModerationWriteService.AssignGroupAdminAsync), new ModerationValidationException(["Not a member."]));
        AssignAnAdmin(cut);
        groups.Members = [groups.Members[0]];

        await desk.SettleAsync();

        cut.Find("[role='alert']").TextContent.Should().Contain("Not a member.");
        cut.Find("textarea[id^='group-rescue-notes']").GetAttribute("value").Should().Be("Asked by mail");
        cut.FindAll("select[id^='group-rescue-member'] option").Select(o => o.TextContent.Trim()).Should().Equal("Choose a member…", "Ash");
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Assign as admin").HasAttribute("disabled").Should().BeTrue("the one picked is gone");
    }

    // The desk's group has no admin, and its viewer is a moderator, here no member yet: one may join to take the group over.
    private static async Task<IRenderedComponent<DynamicComponent>> OpenAGroupToJoinAsync(AnswerDesk desk)
    {
        desk.Answers[nameof(IGroupReadService.GetCurrentUserRoleAsync)] = null;
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(GroupPage), new Route { ["GroupId"] = 7 });
        await desk.SettleAsync();
        return cut;
    }

    private static IEnumerable<string> MembersOffered(IRenderedComponent<DynamicComponent> cut) =>
        cut.FindAll("select[id^='group-rescue-member'] option").Skip(1).Select(o => o.TextContent.Trim());

    [Fact]
    public async Task AGroupReadAgain_OffersItsFirstMemberAsItsAdmin()
    {
        FakeGroupWriteService groups = new();
        await using AnswerDesk desk = new(services => services.AddSingleton<IGroupReadService>(groups));
        IRenderedComponent<DynamicComponent> cut = await OpenAGroupToJoinAsync(desk);
        cut.Markup.Should().Contain("This group has no members to choose from.");
        groups.Members = [new(21, "Ash", null, GroupRole.Member, default)];

        Press("Join Group")(cut);
        await desk.SettleAsync();

        MembersOffered(cut).Should().Equal("Ash");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AGroupReadAgain_KeepsTheNotesForItsAdmin_AndTheMemberPickedWhoHasNotLeft(bool left)
    {
        GroupMemberDto ash = new(21, "Ash", null, GroupRole.Member, default), dawn = ash with { UserId = 22, DisplayName = "Dawn" };
        FakeGroupWriteService groups = new() { Members = [ash, dawn] };
        await using AnswerDesk desk = new(services => services.AddSingleton<IGroupReadService>(groups));
        IRenderedComponent<DynamicComponent> cut = await OpenAGroupToJoinAsync(desk);
        cut.Find("select[id^='group-rescue-member']").Change("22");
        cut.Find("textarea[id^='group-rescue-notes']").Input("Asked by mail");
        groups.Members = [left ? ash : dawn, new(23, "Brock", null, GroupRole.Member, default)];

        Press("Join Group")(cut);
        await desk.SettleAsync();

        MembersOffered(cut).Should().Equal(left ? "Ash" : "Dawn", "Brock");
        cut.Find("select[id^='group-rescue-member']").GetAttribute("value").Should().Be(left ? null : "22");
        cut.Find("textarea[id^='group-rescue-notes']").GetAttribute("value").Should().Be("Asked by mail");
    }

    [Fact]
    public async Task AGroupWhoseLastMemberLeaves_KeepsTheNotesForItsAdmin_WithNobodyToPick()
    {
        FakeGroupWriteService groups = new() { Members = [new(21, "Ash", null, GroupRole.Member, default)] };
        await using AnswerDesk desk = new(services => services.AddSingleton<IGroupReadService>(groups));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(GroupPage), new Route { ["GroupId"] = 7 });
        await desk.SettleAsync();
        cut.Find("select[id^='group-rescue-member']").Change("21");
        cut.Find("textarea[id^='group-rescue-notes']").Input("Asked by mail");
        groups.Members = [];

        Press("Leave")(cut);
        await desk.SettleAsync();

        cut.Markup.Should().Contain("This group has no members to choose from.");
        cut.FindAll("select[id^='group-rescue-member']").Should().BeEmpty();
        cut.Find("textarea[id^='group-rescue-notes']").GetAttribute("value").Should().Be("Asked by mail");
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Assign as admin").HasAttribute("disabled").Should().BeTrue();

        cut.Find("textarea[id^='group-rescue-notes']").Input("");
        cut.FindAll("textarea[id^='group-rescue-notes']").Should().ContainSingle("it is emptied to be typed anew");
    }

    [Fact]
    public async Task AGroupReadAgain_WhoseMembersCannotBe_SaysSoInThePanel_AndKeepsThem_UntilTheyAreRead()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAGroupToJoinAsync(desk);
        string[] offered = [.. MembersOffered(cut)];
        cut.Find("textarea[id^='group-rescue-notes']").Input("Asked by mail");
        desk.RefuseNext(nameof(IGroupReadService.GetMembersAsync), new SessionExpiredException());

        Press("Join Group")(cut);
        await desk.SettleAsync();

        cut.FindComponent<GroupAdminRescuePanel>().Find("[role='alert']").TextContent.Should().Contain("The list of members is out of date.");
        cut.SignInLinks().Should().Be(1);
        MembersOffered(cut).Should().Equal(offered);
        cut.Find("textarea[id^='group-rescue-notes']").GetAttribute("value").Should().Be("Asked by mail");

        Press("Join Group")(cut);
        await desk.SettleAsync();
        cut.FindAll("[role='alert']").Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AGroupReadAgain_BeforeItsMembersWereRead_ShowsWhatTheLaterReadOfThemBrings(bool fault)
    {
        await using AnswerDesk desk = new();
        desk.HoldNext(nameof(IGroupReadService.GetMembersAsync));
        IRenderedComponent<DynamicComponent> cut = await OpenAGroupToJoinAsync(desk);
        cut.Markup.Should().Contain("Loading members");
        if (fault) desk.RefuseNext(nameof(IGroupReadService.GetMembersAsync), new TimeoutException());

        Press("Join Group")(cut);
        await desk.SettleAsync();
        await desk.ReleaseAsync();

        cut.Markup.Should().NotContain("Loading members");
        cut.FindAll("[data-error-boundary='group-rescue']").Should().HaveCount(fault ? 1 : 0);
        MembersOffered(cut).Any().Should().Be(!fault);
    }

    [Fact]
    public async Task ARefusedAdminAssignment_WhoseReloadFindsTheSessionEnded_OffersSignIn()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(GroupPage), new Route { ["GroupId"] = 7 });
        await desk.SettleAsync();
        desk.RefuseNext(nameof(IModerationWriteService.AssignGroupAdminAsync), new KeyNotFoundException());
        desk.HoldNext(nameof(IGroupReadService.GetByIdAsync), new SessionExpiredException());
        AssignAnAdmin(cut);
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        string.Join(' ', cut.FindAll("[role='alert']").Select(a => a.TextContent))
            .Should().Contain(ExceptionPresenter.NotFoundMessage).And.Contain(new SessionExpiredException().Message)
            .And.NotContain("Your action went through");
        cut.SignInLinks().Should().Be(1);
    }

    public sealed record Left(Type Component, Route Parameters, string Read, string Refused, Action<IRenderedComponent<DynamicComponent>> Accept,
        Action<IRenderedComponent<DynamicComponent>> Refuse, string ReadBy, Action<IRenderedComponent<DynamicComponent>> ReadAgain,
        Action<IRenderedComponent<DynamicComponent>>? Before = null, string Says = "out of date")
    {
        public override string ToString() => $"{Component.Name} {ReadBy}";
    }

    public static TheoryData<Left> LeftOutOfDate()
    {
        Route list = new() { ["ListId"] = 7 };
        Action<IRenderedComponent<DynamicComponent>> book = cut =>
        {
            PickASpotlight(cut);
            Press("Book the spotlight")(cut);
        };
        Action<IRenderedComponent<DynamicComponent>> savePoll = cut =>
        {
            EditAPoll(cut);
            SaveThePoll(cut);
        };
        return
        [
            new(typeof(MyListsPage), [], "GetMyListsAsync", "DeleteListAsync", DeleteAList(0), DeleteAList(1), "a delete", DeleteAList(1)),
            new(typeof(CustomListPage), list, "GetListStoryIdsAsync", "SetListVisibilityAsync", Press("✕ Remove"), Press("Make public"),
                "a sort", cut => cut.Find("#list-sort").Change("TitleAsc")),
            new(typeof(CustomListPage), list, "GetListStoryIdsAsync", "SetListVisibilityAsync", Press("✕ Remove"), Press("Make public"),
                "a page turn", Raise<StoryDeck>(d => d.OnPageChanged.InvokeAsync(2))),
            new(typeof(GroupPage), new() { ["GroupId"] = 7 }, "GetByIdAsync", "LeaveAsync", cut =>
            {
                Press("Remove from group")(cut);
                Press("Remove")(cut);
            }, Press("Leave"), "a leave", Press("Leave")),
            new(typeof(ModReportsPage), [], "GetReportQueueAsync", "ResolveNoActionAsync", Press("Claim"), cut =>
            {
                Press("Act")(cut);
                Press("No action")(cut);
            }, "the resolved box", cut => cut.Find("input[type=checkbox]").Change(true), TwoToClaim),
            new(typeof(TagAdoptionsPage), [], "GetMyAdoptionIndexAsync", "SetDismissedAsync", PressNth("Restore", 0), PressNth("Restore", 1),
                "a restored tag", PressNth("Restore", 1), DismissTheTags),
            new(typeof(TagAdoptionDetailPage), new() { ["TagId"] = 7 }, "GetMyAdoptionPageAsync", "SetDismissedAsync", Press("Adopt"),
                Press("Not my character/setting — dismiss (reversible)"), "an adoption", Press("Adopt")),
            new(typeof(MyAcknowledgmentsPage), [], "GetManageDataForUserAsync", "RevokeAsync", Press("Accept"), Press("Revoke"), "a revoke", Press("Revoke")),
            new(typeof(MyStoryLineagesPage), [], "GetManageDataForUserAsync", "DeleteLineageAsync", Press("Approve"), Press("Remove"), "a removal", Press("Remove")),
            new(typeof(ModSubmissionsPage), [], "GetPendingSubmissionsAsync", "ApproveStoryAsync", Press("Approve"), Press("Approve"), "an approval", Press("Approve")),
            new(typeof(ModSpotlightPage), [], "GetRecentGrantsAsync", "RevokeSlotAsync", Press("Revoke"), Press("Revoke"), "a revoke", Press("Revoke")),
            new(typeof(SpotlightRedemptionPage), [], "GetMyBookingsAsync", "RedeemSlotAsync", book, book, "a booking", Press("Book the spotlight")),
            new(typeof(PollsPage), [], "GetSitePollsAsync", "UpdatePollAsync", savePoll, savePoll, "a saved poll", SaveThePoll),
            new(typeof(PollsPage), [], "GetPollAsync", "SetSitePollArchivedAsync", Press("Archive"), Press("Archive"), "an archived poll", Press("Archive")),
            new(typeof(BlogPostEditorPage), new() { ["BlogPostId"] = 7 }, "GetPollsForBlogPostAsync", "UpdatePollAsync", savePoll, savePoll,
                "a saved poll", SaveThePoll),
            new(typeof(GroupFolderManagementPage), new() { ["GroupId"] = 7 }, "GetByIdAsync", "SwapFoldersAsync", Press("↓"), Press("↓"), "a move", Press("↓")),
            new(typeof(SeriesCreateEditPage), new() { ["SeriesId"] = 7 }, "GetSeriesByIdAsync", "RemoveStoryAsync", Press("Remove"), Press("Remove"),
                "a removal", Press("Remove")),
            new(typeof(RecommendationSection), AuthorsRecs, "GetForStoryAsync", "SetHighlightedByAuthorAsync", Highlight(0), Highlight(1),
                "an Author's Pick", Highlight(1), Cards(RecommendationStatusEnum.Approved), "but the recommendations above are out of date"),
            new(typeof(NotificationsPage), [], "GetFeedAsync", "MarkAsReadAsync", Press("Mark all read"),
                Raise<NotificationItem>(n => n.OnActivate.InvokeAsync()), "the other view", Press("By category")),
            new(typeof(SavedTagSelectionLoadFlyout), [], "GetMySelectionsAsync", "UpdateAsync", Share(0), Share(1),
                "a sort", cut => cut.Find("select").Change("2"), Press("Load saved"), "but the selections below are out of date"),
            new(typeof(ProfilePage), new() { ["UserId"] = 7, ["Tab"] = "lists" }, "GetProfileHeaderAsync", "RemoveVouchAsync", RemoveAVouch(8), RemoveAVouch(9),
                "a removal", RemoveAVouch(9), Says: "but what is shown above the tabs is out of date"),
            new(typeof(SettingsPage), [], "GetMyExternalAccountsAsync", "RemoveAsync", RequestAnAccount, RemoveAReveal, "a request", RequestAnAccount,
                Says: "Your request was sent, but the accounts below are out of date"),
            new(typeof(StoryEditorPage), new() { ["StoryId"] = 7 }, "GetStoryForEditAsync", "RemoveCoverArtAsync", RequestReview(71),
                Raise<StoryPropertiesForm>(f => f.OnRemoveCover.InvokeAsync()), "a request", RequestReview(72), Says: "but the links shown here are out of date"),
            new(typeof(ChapterEditorPage), OnAChapter, "GetChapterForEditAsync", "UpdateChapterContentAsync", Press("Set as default"), cut =>
                {
                    cut.Find("#chapter-title").Change("Typed");
                    Press("Publish")(cut);
                }, "a publish", Press("Publish"), Says: "but the chapter number and versions shown on this page are out of date"),
        ];
    }

    [Fact]
    public async Task ASeriesLeftOutOfDate_SaysSo_ThoughAMoveThatReadsNothingAgainIsAccepted()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SeriesCreateEditPage), new Route { ["SeriesId"] = 7 });
        await desk.SettleAsync();
        desk.RefuseNext(nameof(ISeriesReadService.GetSeriesByIdAsync), new InvalidOperationException("A fault."));
        Press("Remove")(cut);
        await desk.SettleAsync();
        string[] titles() => [.. cut.FindAll("ol li span.flex-1").Select(s => s.TextContent)];
        string[] before = titles();

        Press("↓")(cut);
        await desk.SettleAsync();

        titles().Should().Equal(before.Reverse());
        cut.Find("[role='alert']").TextContent.Should().Contain("out of date");
    }

    [Theory]
    [InlineData(typeof(GroupFolderManagementPage), "GroupId", "↓", "This group doesn't exist or isn't visible to you.")]
    [InlineData(typeof(SeriesCreateEditPage), "SeriesId", "Remove", "This series is gone")]
    public async Task APageWhoseSubjectIsGoneAfterARefusal_SaysSo_BesideTheRefusal(Type page, string id, string button, string said)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, new Route { [id] = 7 });
        await desk.SettleAsync();
        desk.HoldCall(1, page == typeof(SeriesCreateEditPage) ? new SeriesValidationException(["Refused."]) : new GroupValidationException(["Refused."]));
        desk.NothingThere = true;

        Press(button)(cut);
        await desk.ReleaseAsync();

        cut.Find("[role='alert']").TextContent.Should().Contain("Refused.");
        cut.Markup.Should().Contain(said);
        if (page == typeof(GroupFolderManagementPage)) cut.FindAll("button, select, input").Should().BeEmpty("nothing is offered on a group that is gone");
        desk.NotFounds.Should().Be(0);
    }

    // A vouch's removal is accepted whether or not the vouch was there, so also once the account is gone.
    [Fact]
    public async Task AProfileFoundGoneByARemovalsReload_SaysSoInPlace_AndAMoveToOneAnswersNotFound()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ProfilePage), new Route { ["UserId"] = 7, ["Tab"] = "lists" });
        await desk.SettleAsync();
        desk.NothingThere = true;

        RemoveAVouch(8)(cut);
        await desk.SettleAsync();

        cut.Markup.Should().Contain("This profile doesn't exist.");
        desk.NotFounds.Should().Be(0);

        AnswerDesk.Move(cut, new Route { ["UserId"] = 8, ["Tab"] = "lists" });
        await desk.SettleAsync();
        desk.NotFounds.Should().Be(1);
    }

    // The save is accepted first, and the other poll's action while the polls are read again, which may still answer
    // with that poll as it was.
    [Theory]
    [InlineData(typeof(PollsPage), nameof(IPollReadService.GetSitePollsAsync))]
    [InlineData(typeof(BlogPostEditorPage), nameof(IPollReadService.GetPollsForBlogPostAsync))]
    public async Task APollChangedWhileThePollsAreReadAgain_HasThemReadOnceMore(Type page, string read)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, page == typeof(PollsPage) ? [] : new Route { ["BlogPostId"] = 7 });
        await desk.SettleAsync();
        int already = desk.Calls.Count(c => c.StartsWith(read));

        desk.HoldNext(read);
        EditAPoll(cut);
        SaveThePoll(cut);
        DeleteTheOtherPoll(cut);
        await desk.SettleAsync();
        await desk.ReleaseAsync();

        desk.Calls.Count(c => c.StartsWith(read)).Should().Be(already + 2, "the first answer may be older than the action");
        cut.Markup.Should().NotContain("Loading");
        cut.FindAll("[role='alert']").Should().BeEmpty();
    }

    // A poll is closed or archived, and a rename saved after that, or of the other poll before it, has the polls read again
    // while the first one's own read is still on its way. Nothing tells which of the two answers is the older.
    [Theory]
    [InlineData(typeof(PollsPage), "Archive", true, true)]
    [InlineData(typeof(PollsPage), "Archive", true, false)]
    [InlineData(typeof(PollsPage), "Close now", true, false)]
    [InlineData(typeof(PollsPage), "Close now", false, true)]
    [InlineData(typeof(PollsPage), "Close now", false, false)]
    [InlineData(typeof(BlogPostEditorPage), "Close now", true, true)]
    [InlineData(typeof(BlogPostEditorPage), "Close now", true, false)]
    [InlineData(typeof(BlogPostEditorPage), "Close now", false, true)]
    [InlineData(typeof(BlogPostEditorPage), "Close now", false, false)]
    [InlineData(typeof(PollsPage), "Archive", true, true, true)]
    public async Task APollsOwnRead_AnsweredAfterThePolls_LeavesNoOlderPollShown(
        Type page, string button, bool renamedAfter, bool ownReadFails, bool pollsNotReadOnceMore = false)
    {
        PollDto poll(int id) => new(id, $"Poll {id}", null, DateTime.UtcNow.AddDays(-1), null, false, PollResultsVisibility.Always,
            PollAnonymityMode.Public, AnswerDesk.Viewer, "viewer", false, null, PollStatus.Open, true, false, [], false, 0,
            [new PollOptionResultDto(id * 10, "Sinnoh", 0, 0, []), new PollOptionResultDto((id * 10) + 1, "Johto", 1, 0, [])]);
        static PollDto read(PollDto p) => p with { Options = [.. p.Options] }; // no two answers share an object
        List<PollDto> stored = [poll(7), poll(8)];
        Task change(object? id, Func<PollDto, PollDto> to)
        {
            stored = [.. stored.Select(p => p.PollId == (int)id! ? to(p) : p)];
            return Task.CompletedTask;
        }
        TaskCompletionSource listGiven = new(), ownGiven = new();
        bool opened = false;
        async Task<PollDto[]> list()
        {
            if (pollsNotReadOnceMore && listGiven.Task.IsCompleted) throw new InvalidOperationException("A fault.");
            PollDto[] answer = [.. stored.Select(read)];
            if (opened) await listGiven.Task;
            return answer;
        }
        async Task<PollDto?> own(object? id)
        {
            PollDto answer = read(stored.Single(p => p.PollId == (int)id!));
            await ownGiven.Task;
            return ownReadFails ? throw new InvalidOperationException("A fault.") : answer;
        }
        IPollWriteService polls = ScriptedProxy.Create<IPollWriteService>(out ScriptedProxy script);
        script
            .On(nameof(IPollReadService.GetSitePollsAsync), _ => list())
            .On(nameof(IPollReadService.GetPollsForBlogPostAsync), _ => list())
            .On(nameof(IPollReadService.GetPollAsync), args => own(args[0]))
            .On(nameof(IPollWriteService.ClosePollAsync), args => change(args[0], p => p with { Status = PollStatus.Closed }))
            .On(nameof(IPollWriteService.SetSitePollArchivedAsync), args => change(args[0], p => p with { IsArchived = true }))
            .On(nameof(IPollWriteService.UpdatePollAsync), args => change(args[0], p => p with { PollName = "Renamed" }));
        await using AnswerDesk desk = new(services => services.AddSingleton(polls));
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, page == typeof(PollsPage) ? [] : new Route { ["BlogPostId"] = 7 });
        await desk.SettleAsync();
        opened = true;
        void press()
        {
            Press(button)(cut);
            if (button == "Close now") Press("Close poll")(cut);
        }

        if (renamedAfter) press();
        RaiseNth<PollView>(renamedAfter ? 0 : 1, p => p.OnEditRequested.InvokeAsync(p.Poll))(cut);
        SaveThePoll(cut);
        if (!renamedAfter) press();
        await cut.InvokeAsync(listGiven.SetResult);
        await cut.InvokeAsync(ownGiven.SetResult);

        cut.FindComponents<PollView>().Select(v => v.Instance.Poll).Should().BeEquivalentTo(stored);
        cut.FindAll("[role='alert']").Should().HaveCount(pollsNotReadOnceMore ? 1 : 0);
    }

    [Theory]
    [InlineData(typeof(PollsPage), nameof(IPollReadService.GetSitePollsAsync), false)]
    [InlineData(typeof(PollsPage), nameof(IPollReadService.GetSitePollsAsync), true)]
    [InlineData(typeof(BlogPostEditorPage), nameof(IPollReadService.GetPollsForBlogPostAsync), true)]
    public async Task APollRefusedWhileThePollsAreReadAgain_KeepsItsRefusal(Type page, string read, bool notReadAgain)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, page == typeof(PollsPage) ? [] : new Route { ["BlogPostId"] = 7 });
        await desk.SettleAsync();
        int already = desk.Calls.Count(c => c.StartsWith(read));
        desk.HoldNext(read);
        EditAPoll(cut);
        SaveThePoll(cut);
        await desk.SettleAsync();
        desk.RefuseNext(nameof(IPollWriteService.DeletePollAsync), new PollValidationException("Refused."));
        DeleteTheOtherPoll(cut);
        if (notReadAgain) desk.RefuseNext(nameof(IPollReadService.GetPollAsync), new InvalidOperationException("A fault."));
        await desk.SettleAsync();
        cut.Find("[role='alert']").TextContent.Should().Contain("Refused.");

        await desk.ReleaseAsync();

        cut.Find("[role='alert']").TextContent.Should().Contain("Refused.").And.NotContain("out of date");
        desk.Calls.Count(c => c.StartsWith(read)).Should().Be(already + 2, "the first answer may be older than the refusal");
    }

    private static void DeleteTheOtherPoll(IRenderedComponent<DynamicComponent> cut) =>
        _ = cut.InvokeAsync(() => cut.FindComponents<PollView>()[1].FindComponent<ConfirmDialog>().Instance.OnConfirm.InvokeAsync());

    [Theory]
    [InlineData(typeof(PollsPage), nameof(IPollReadService.GetSitePollsAsync), false)]
    [InlineData(typeof(PollsPage), nameof(IPollReadService.GetSitePollsAsync), true)]
    [InlineData(typeof(BlogPostEditorPage), nameof(IPollReadService.GetPollsForBlogPostAsync), false)]
    [InlineData(typeof(BlogPostEditorPage), nameof(IPollReadService.GetPollsForBlogPostAsync), true)]
    public async Task PollsReadOnceMoreInVain_AreSaidToFollowAnAction_OnlyWhereOneWentThrough(Type page, string read, bool saved)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, page == typeof(PollsPage) ? [] : new Route { ["BlogPostId"] = 7 });
        await desk.SettleAsync();
        desk.HoldNext(read);
        EditAPoll(cut);
        if (!saved) desk.RefuseNext(nameof(IPollWriteService.UpdatePollAsync), new PollValidationException("Refused."));
        SaveThePoll(cut);
        desk.RefuseNext(nameof(IPollWriteService.DeletePollAsync), new PollValidationException("Refused."));
        DeleteTheOtherPoll(cut);
        desk.RefuseNext(read, new InvalidOperationException("A fault."));
        await desk.SettleAsync();
        await desk.ReleaseAsync();

        cut.Markup.Should().Contain("this page shows is out of date");
        cut.Markup.Contains("went through").Should().Be(saved);
    }

    // As the polls page can be used before they are there.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APollCreatedBeforeThePollsAreRead_IsNotTakenOffByTheFirstReadsLateAnswer(bool reloadFails)
    {
        await using AnswerDesk desk = new();
        const string read = nameof(IPollReadService.GetSitePollsAsync);
        desk.HoldNext(read, reloadFails ? null : new InvalidOperationException("A fault."));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(PollsPage), new Route());
        Press("New Site Poll")(cut);
        if (reloadFails) desk.RefuseNext(read, new InvalidOperationException("Another."));
        Press("Create Poll")(cut);
        await desk.SettleAsync();
        string shown = AnswerDesk.Shows(cut);
        cut.FindComponents<PollView>().Should().HaveCount(reloadFails ? 0 : 2);

        await desk.ReleaseAsync();

        AnswerDesk.Shows(cut).Should().Be(shown, "a later read has been asked for");
        shown.Should().NotContain("Loading").And.NotContain("No polls right now");
        shown.Contains("Your action went through").Should().Be(reloadFails);
    }

    // A recommendation can be written before the others are there, too.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARecommendationSubmittedBeforeTheOthersAreRead_IsNotTakenOffByTheFirstReadsLateAnswer(bool reloadFails)
    {
        await using AnswerDesk desk = new();
        const string read = nameof(IRecommendationReadService.GetForStoryAsync);
        desk.HoldNext(read, reloadFails ? null : new InvalidOperationException("A fault."));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(RecommendationSection), new Route(AuthorsRecs) { ["StoryAuthorId"] = 99 });
        Press("Recommend this story")(cut);
        if (reloadFails) desk.RefuseNext(read, new InvalidOperationException("Another."));
        Raise<RecommendationEditor>(e => e.OnSave.InvokeAsync("<p>Read it</p>"))(cut);
        await desk.SettleAsync();
        string shown = AnswerDesk.Shows(cut);
        cut.FindComponents<RecommendationCard>().Should().HaveCount(reloadFails ? 0 : 2);

        await desk.ReleaseAsync();

        AnswerDesk.Shows(cut).Should().Be(shown, "a later read has been asked for");
        shown.Should().NotContain("Loading").And.NotContain("No recommendations yet");
        shown.Contains("Your action went through").Should().Be(reloadFails);
    }

    public sealed record Unread(string Name, Type Component, Route Parameters, string Read, Action<IRenderedComponent<DynamicComponent>> Reload,
        Action<IRenderedComponent<DynamicComponent>> Save, Action<IRenderedComponent<DynamicComponent>>? Before = null)
    {
        public override string ToString() => $"{Component.Name} {Name}";
    }

    public static TheoryData<Unread> ShownWithoutARead() =>
    [
        new("a like", typeof(RecommendationSection), AuthorsRecs, "GetForStoryAsync", Highlight(0),
            RaiseNth<RecommendationCard>(1, c => c.OnLike.InvokeAsync((c.Rec.RecommendationId, !c.Rec.IsLikedByCurrentUser))), Cards(RecommendationStatusEnum.Approved)),
        new("a Hidden Gem", typeof(RecommendationSection), AuthorsRecs, "GetForStoryAsync", Highlight(0),
            RaiseNth<RecommendationCard>(1, c => c.OnToggleHiddenGem.InvokeAsync((c.Rec.RecommendationId, !c.Rec.IsHiddenGem))),
            Cards(RecommendationStatusEnum.Approved, own: true)),
        new("a notification marked read", typeof(NotificationsPage), [], "GetFeedAsync", Press("Mark all read"),
            Raise<NotificationItem>(n => n.OnActivate.InvokeAsync())),
    ];

    [Theory]
    [MemberData(nameof(ShownWithoutARead), DisableDiscoveryEnumeration = true)]
    public async Task AChangeShownWithoutARead_WhileAReloadIsOnItsWay_HasItReadOnceMore(Unread change)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(change.Component, change.Parameters);
        await desk.SettleAsync();
        change.Before?.Invoke(cut);
        int already = desk.Calls.Count(c => c.StartsWith(change.Read));
        desk.HoldNext(change.Read);
        change.Reload(cut);
        await desk.SettleAsync();
        change.Save(cut);
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        desk.Calls.Count(c => c.StartsWith(change.Read)).Should().Be(already + 2, "the first answer may be older than the save");
    }

    [Fact]
    public async Task ARecommendationsEditBox_StaysAsItIs_WhileTheOthersAreReadAgain()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(RecommendationSection), AuthorsRecs);
        await desk.SettleAsync();
        Cards(RecommendationStatusEnum.Approved)(cut);
        RecommendationSection section = cut.FindComponent<RecommendationSection>().Instance;
        section.Recs![0] = section.Recs[0] with { IsOwnRecommendation = true };
        cut.FindComponent<RecommendationSection>().Render();
        Raise<RecommendationCard>(c => c.OnEdit.InvokeAsync(c.Rec.RecommendationId))(cut);
        RecommendationEditor typedIn = cut.FindComponent<RecommendationEditor>().Instance;

        desk.HoldNext(nameof(IRecommendationReadService.GetForStoryAsync));
        Highlight(1)(cut);
        await desk.SettleAsync();
        cut.FindComponent<RecommendationEditor>().Instance.Should().BeSameAs(typedIn);
        await desk.ReleaseAsync();

        cut.FindComponent<RecommendationEditor>().Instance.Should().BeSameAs(typedIn, "what is typed in it is the editor's own");
    }

    [Fact]
    public async Task AStorysMarksLeftOutOfDateByAReadItLater_SaySo_WhateverIsPressedAfterIt_UntilTheyAreReadAgain()
    {
        await using AnswerDesk desk = new();
        bool fails = true;
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(RecommendationSection), new Route(AuthorsRecs)
        {
            ["OnReadItLaterSaved"] = EventCallback.Factory.Create(this, () => fails ? throw new InvalidOperationException("A fault.") : Task.CompletedTask),
        });
        await desk.SettleAsync();
        Cards(RecommendationStatusEnum.Approved)(cut);
        async Task<string> alertsAfterAsync(Func<RecommendationCard, Task> press)
        {
            Raise(press)(cut);
            await desk.SettleAsync();
            return string.Join(' ', cut.FindAll("[role='alert']").Select(a => a.TextContent));
        }
        const string said = "saved to Read It Later, but its buttons on this page are out of date";

        Task<string> alertsAfterReadItLaterAsync() => alertsAfterAsync(c => c.OnReadItLater.InvokeAsync(c.Rec.RecommendationId));

        (await alertsAfterReadItLaterAsync()).Should().Contain(said);
        (await alertsAfterAsync(c => c.OnLike.InvokeAsync((c.Rec.RecommendationId, !c.Rec.IsLikedByCurrentUser)))).Should()
            .Contain(said, "a like reads the marks no more than it did");
        desk.RefuseNext(nameof(IUserStoryInteractionWriteService.SetReadItLaterFromRecommendationAsync), new SessionExpiredException());
        (await alertsAfterReadItLaterAsync()).Should().Contain(said).And.Contain(new SessionExpiredException().Message);

        fails = false;
        (await alertsAfterReadItLaterAsync()).Should().BeEmpty();
    }

    // The view is asked for before the marks are answered, and the reload after them only then.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AViewAskedForWhileAllAreMarkedRead_IsTheOneShown_UnlessTheReloadFails(bool reloadFails)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(NotificationsPage), new Route());
        await desk.SettleAsync();
        string? selected = cut.FindButton("By date").ClassName;
        desk.HoldNext(nameof(INotificationWriteService.MarkAllAsReadAsync));
        Press("Mark all read")(cut);
        Press("By category")(cut);
        if (reloadFails) desk.RefuseNext(nameof(INotificationReadService.GetFeedAsync), new InvalidOperationException("A fault."));

        await desk.ReleaseAsync();

        cut.FindButton(reloadFails ? "By date" : "By category").ClassName.Should().Be(selected);
        cut.FindAll("details").Any().Should().Be(!reloadFails, "the feed shown is the one the controls name");
        cut.Markup.Contains("Your action went through").Should().Be(reloadFails);
    }

    // An action refused for an expired session reads nothing again.
    [Theory]
    [MemberData(nameof(LeftOutOfDate), DisableDiscoveryEnumeration = true)]
    public async Task APageLeftOutOfDate_SaysSo_WhateverIsRefusedAfterIt_UntilAnyReadOfItSucceeds(Left left)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(left.Component, left.Parameters);
        await desk.SettleAsync();
        left.Before?.Invoke(cut);
        await desk.SettleAsync();
        string alerts() => string.Join(' ', cut.FindAll("[role='alert']").Select(a => a.TextContent));

        desk.RefuseNext(left.Read, new InvalidOperationException("A fault."));
        left.Accept(cut);
        await desk.SettleAsync();
        alerts().Should().Contain(left.Says);
        desk.RefuseNext(left.Refused, new SessionExpiredException());
        left.Refuse(cut);
        await desk.SettleAsync();
        alerts().Should().Contain("out of date", "nothing has been read again").And.Contain(new SessionExpiredException().Message);

        left.ReadAgain(cut);
        await desk.SettleAsync();
        alerts().Should().NotContain("out of date");
    }

    // A copy reads nothing again, so an accepted one after the refused one leaves the cards as old as they were.
    [Fact]
    public async Task AProfilesSelectionsLeftOutOfDate_AreSaidToBe_AfterAnotherIsCopied_UntilTheTabIsOpenedAnew()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ProfilePage), OnTheSelectionsTab);
        await desk.SettleAsync();
        desk.HoldCall(1, new SavedTagSelectionValidationException(["Refused."]));
        PressNth("Add to my filters", 0)(cut);
        desk.RefuseNext(nameof(ISavedTagSelectionReadService.GetPublicSelectionsByUserAsync), new SessionExpiredException());
        await desk.ReleaseAsync();
        cut.FindAll("[role='alert']").Should().ContainSingle().Which.TextContent.Should().Contain("Refused.");

        PressNth("Add to my filters", 1)(cut);
        await desk.SettleAsync();

        cut.FindAll("[role='alert']").Should().ContainSingle().Which.TextContent.Should()
            .Contain("What this page shows is out of date").And.NotContain("Refused.");
        cut.SignInLinks().Should().Be(1);

        AnswerDesk.Move(cut, new Route { ["UserId"] = 7, ["Tab"] = "lists" });
        await desk.SettleAsync();
        AnswerDesk.Move(cut, OnTheSelectionsTab);
        await desk.SettleAsync();
        cut.FindAll("[role='alert']").Should().BeEmpty();
    }

    // The header's count is of the stories the list held when it was last read.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AListsPageTurn_ReadsItsHeaderAgain_OnlyWhereARemovalsReloadHasNot(bool removed)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CustomListPage), new Route { ["ListId"] = 7 });
        await desk.SettleAsync();
        if (removed)
        {
            desk.RefuseNext(nameof(ICustomListReadService.GetListStoryIdsAsync), new InvalidOperationException("A fault."));
            Press("✕ Remove")(cut);
            await desk.SettleAsync();
        }
        int already = desk.Calls.Count;

        Raise<StoryDeck>(d => d.OnPageChanged.InvokeAsync(2))(cut);
        await desk.SettleAsync();

        string[] header = [nameof(ICustomListReadService.GetListDetailAsync), nameof(ICustomListReadService.GetListStoryIdsAsync)];
        desk.Calls.Skip(already).Select(c => c[..c.IndexOf('(')]).Should().Equal(
            [.. removed ? header : [], nameof(IStoryReadService.GetListingsByIdsAsync), nameof(IUserStoryInteractionReadService.GetStatesByStoryIdsAsync)]);
    }

    // Claimed, and the claim's reload fails while the box's own read is still on its way.
    [Fact]
    public async Task TheResolvedBox_OvertakenByAClaimWhoseReloadFails_GoesBackToTheQueueShown()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModReportsPage), new Route());
        await desk.SettleAsync();
        TwoToClaim(cut);
        Press("Claim")(cut);
        desk.HoldNext(nameof(IModerationReadService.GetReportQueueAsync));
        cut.Find("input[type=checkbox]").Change(true);
        desk.RefuseNext(nameof(IModerationReadService.GetReportQueueAsync), new InvalidOperationException("A fault."));
        await desk.SettleAsync();

        cut.Find("[role='alert']").TextContent.Should().Contain("Your action went through");
        cut.Find("input[type=checkbox]").HasAttribute("checked").Should().BeFalse();
        cut.FindAll("table").Should().ContainSingle("nothing more is on its way");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheResolvedBoxsFailedRead_StandsBesideAClaimsRefusal_AndGoesOnceAnAcceptedOnesReloadHasWorked(bool accepted)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModReportsPage), new Route());
        await desk.SettleAsync();
        TwoToClaim(cut);
        desk.HoldNext(accepted ? nameof(IModerationWriteService.ClaimReportAsync) : nameof(IModerationReadService.GetReportQueueAsync),
            accepted ? null : new SessionExpiredException());
        desk.RefuseNext(accepted ? nameof(IModerationReadService.GetReportQueueAsync) : nameof(IModerationWriteService.ClaimReportAsync),
            accepted ? new SessionExpiredException() : new KeyNotFoundException());
        Press("Claim")(cut);
        cut.Find("input[type=checkbox]").Change(true);
        await desk.SettleAsync();
        string alerts() => string.Join(' ', cut.FindAll("[role='alert']").Select(a => a.TextContent));
        alerts().Should().Contain(accepted ? new SessionExpiredException().Message : ExceptionPresenter.NotFoundMessage);

        await desk.ReleaseAsync();

        if (accepted)
            alerts().Should().BeEmpty("the queue has been read again");
        else
            alerts().Should().Contain(ExceptionPresenter.NotFoundMessage).And.Contain(new SessionExpiredException().Message);
        cut.SignInLinks().Should().Be(accepted ? 0 : 1);
    }

    // The word on the accepted action would read as the refused one's.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AGroupLeftOutOfDate_SaysSoWhereTheActionWasAccepted_ThoughOneInAnotherSectionIsRefused(bool meanwhile)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(GroupPage), new Route { ["GroupId"] = 7 });
        await desk.SettleAsync();
        desk.HoldNext(nameof(IGroupReadService.GetByIdAsync), new InvalidOperationException("A fault."));
        Press("Remove from group")(cut);
        Press("Remove")(cut);
        await desk.SettleAsync();
        if (!meanwhile) await desk.ReleaseAsync();

        async Task refuseInFoldersAsync()
        {
            desk.HoldNext(nameof(IGroupWriteService.UnassignStoryFromFolderAsync), new KeyNotFoundException());
            desk.RefuseNext(nameof(IGroupReadService.GetByIdAsync), new InvalidOperationException("A fault."));
            Press("×")(cut);
            await desk.ReleaseAsync();
        }
        await refuseInFoldersAsync();

        cut.FindAll("[role='alert']").Should().HaveCount(2).And.ContainSingle(a => a.TextContent.Contains("Your action went through"));
        cut.Find("aside [role='alert']").TextContent.Should().Contain(ExceptionPresenter.NotFoundMessage).And.NotContain("out of date");

        Press("Leave")(cut);
        await desk.SettleAsync();
        await refuseInFoldersAsync();
        cut.Find("aside [role='alert']").TextContent.Should().Contain("What this page shows is out of date", "it has been read since the accepted ones");
    }

    // Each section of these two pages has alerts of its own, and any action taken in one reads the whole page again.
    [Theory]
    [InlineData(typeof(MyAcknowledgmentsPage), "Accept", "Revoke", nameof(IStoryAcknowledgmentWriteService.RevokeAsync))]
    [InlineData(typeof(MyStoryLineagesPage), "Remove", "Approve", nameof(IStoryLineageWriteService.ApproveLineageAsync))]
    public async Task APageOfSectionsLeftOutOfDate_SaysSoWhereTheActionWasAccepted_ThoughOneInAnotherSectionIsRefused(
        Type page, string accepts, string refuses, string refused)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, new Route());
        await desk.SettleAsync();
        async Task pressAsync(string button, bool reloadFails)
        {
            if (reloadFails) desk.RefuseNext("GetManageDataForUserAsync", new InvalidOperationException("A fault."));
            Press(button)(cut);
            await desk.SettleAsync();
        }
        async Task refuseAsync()
        {
            desk.HoldNext(refused, new KeyNotFoundException());
            await pressAsync(refuses, reloadFails: true);
            await desk.ReleaseAsync();
        }
        string alertsBy(string button) => string.Join(' ', cut.FindAll("section")
            .Single(s => s.QuerySelectorAll("button").Any(b => b.TextContent.Trim() == button)).QuerySelectorAll("[role='alert']").Select(a => a.TextContent));

        await pressAsync(accepts, reloadFails: true);
        await refuseAsync();
        alertsBy(accepts).Should().Contain("Your action went through").And.NotContain(ExceptionPresenter.NotFoundMessage);
        alertsBy(refuses).Should().Contain(ExceptionPresenter.NotFoundMessage).And.NotContain("out of date");

        await pressAsync(accepts, reloadFails: false);
        alertsBy(accepts).Should().BeEmpty("the page has been read again");
        alertsBy(refuses).Should().Contain(ExceptionPresenter.NotFoundMessage);

        await refuseAsync();
        alertsBy(accepts).Should().BeEmpty();
        alertsBy(refuses).Should().Contain("What this page shows is out of date", "nothing has been accepted since it was read")
            .And.NotContain("try again", "it would read as the refused action's");
    }

    [Fact]
    public async Task AListMadeBeforeTheListsAreRead_WhoseReloadFails_LeavesNothingLoading()
    {
        await using AnswerDesk desk = new();
        desk.HoldNext(nameof(ICustomListReadService.GetMyListsAsync));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(MyListsPage), new Route());
        cut.Find("[aria-label='New list name']").Input("A list");
        desk.RefuseNext(nameof(ICustomListReadService.GetMyListsAsync), new InvalidOperationException("A fault."));
        Press("Create list")(cut);
        await desk.SettleAsync();

        cut.Find("[role='alert']").TextContent.Should().Contain("Your action went through");
        cut.Markup.Should().NotContain("Loading");
    }

    /// <summary>Sends an assignment from the group's rescue panel, still to be answered.</summary>
    private static void AssignAnAdmin(IRenderedComponent<DynamicComponent> cut)
    {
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
            Raise<ExternalAccountsSettingsForm>(f => f.OnSubmitAccount.InvokeAsync(new(1, "https://example.org/me", "me", null)));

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
        Route recs = AuthorsRecs;
        Route readersRecs = new() { ["StoryId"] = 7, ["StoryAuthorId"] = 99, ["CurrentUserId"] = AnswerDesk.Viewer };
        return
        [
            new("press", typeof(RecommendationSection), recs, "SetHighlightedByAuthorAsync", Cards(RecommendationStatusEnum.Approved),
                Raise<RecommendationCard>(c => c.OnToggleHighlight.InvokeAsync((c.Rec.RecommendationId, !c.Rec.IsHighlightedByAuthor)))),
            new("press", typeof(RecommendationSection), recs, "UnblockAsync", Cards(RecommendationStatusEnum.Rejected),
                Raise<RecommendationCard>(c => c.OnUnblock.InvokeAsync(c.Rec.RecommendationId))),
            new("press", typeof(RecommendationSection), recs, "RequestRevisionAsync",
                Raise<RecommendationCard>(c => c.OnRequestRevision.InvokeAsync(c.Rec)), cut => cut.Find("textarea").Input("A note"),
                cut => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == "Send revision request").Click())),
            new("press", typeof(RecommendationSection), readersRecs, "SubmitAsync", Press("Recommend this story"),
                Raise<RecommendationEditor>(e => e.OnSave.InvokeAsync("<p>Read it</p>"))),
            new("press", typeof(ModReportsPage), [], "ClaimReportAsync", TwoToClaim, Press("Claim")),
            new("press", typeof(CommentSection), comments, "EditCommentAsync",
                Raise<CommentItem>(c => c.OnEdit.InvokeAsync(c.Comment.CommentId)), Raise<CommentItem>(c => c.OnEditSave.InvokeAsync("<p>Edited</p>"))),
            new("press", typeof(CommentSection), comments, "PostGroupCommentAsync",
                Raise<CommentEditor>(e => e.OnSave.InvokeAsync("<p>Posted</p>"))),
            new("press", typeof(MessagesPage), new() { ["ConversationId"] = 7 }, "GetConversationThreadAsync", DateTheMessagesLater,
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
        Action<IRenderedComponent<DynamicComponent>> like = Raise<CommentItem>(c => c.OnToggleLike.InvokeAsync((c.Comment.CommentId, !c.Comment.IsLikedByCurrentUser)));
        if (afterIt)
        {
            desk.HoldNext(nameof(ICommentWriteService.SetLikeAsync), new UnauthorizedAccessException());
            like(cut);
            post(cut);
        }
        else
        {
            desk.HoldNext(nameof(ICommentWriteService.PostGroupCommentAsync));
            post(cut);
            desk.RefuseNext(nameof(ICommentWriteService.SetLikeAsync), new UnauthorizedAccessException());
            like(cut);
        }
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        cut.Find("[role='alert']").TextContent.Should().Contain(ExceptionPresenter.PermissionMessage).And.Contain("Your comment was posted");
    }

    /// <summary>Gives every recommendation shown the status named, or makes them the viewer's as well.</summary>
    internal static Action<IRenderedComponent<DynamicComponent>> Cards(RecommendationStatusEnum status, bool own = false) => cut =>
    {
        RecommendationSection section = cut.FindComponent<RecommendationSection>().Instance;
        section.Recs = [.. section.Recs!.Select(r => r with { Status = status, IsOwnRecommendation = own || r.IsOwnRecommendation })];
        cut.FindComponent<RecommendationSection>().Render();
    };

    /// <summary>Puts two reports nobody has claimed under the one the moderator is on.</summary>
    internal static void TwoToClaim(IRenderedComponent<DynamicComponent> cut)
    {
        ModReportsPage page = cut.FindComponent<ModReportsPage>().Instance;
        ReportQueueItemDto open = page.Reports![1] with { Status = ReportStatusEnum.Open };
        page.Reports = [page.Reports[0], open, open with { ReportId = open.ReportId + 1 }];
        cut.FindComponent<ModReportsPage>().Render();
    }

    /// <summary>Makes the messages shown newer than those of the next page, which the desk makes up with the same date.</summary>
    internal static void DateTheMessagesLater(IRenderedComponent<DynamicComponent> cut)
    {
        List<MessageDto> shown = (List<MessageDto>)cut.FindComponent<MessageThread>().Instance.Thread!.Messages;
        for (int i = 0; i < shown.Count; i++) shown[i] = shown[i] with { DateSent = shown[i].DateSent.AddDays(1) };
    }

    /// <summary>Has every tag shown be a dismissed one, whose adoption can be restored.</summary>
    private static void DismissTheTags(IRenderedComponent<DynamicComponent> cut)
    {
        TagAdoptionsPage page = cut.FindComponent<TagAdoptionsPage>().Instance;
        page.Summaries = [.. page.Summaries!.Select(s => s with { IsDismissed = true })];
        cut.FindComponent<TagAdoptionsPage>().Render();
    }

    private static async Task LeavesTheLaterRefusalAsync(Type page, Route parameters, string reload, string refused,
        Action<IRenderedComponent<DynamicComponent>> first, Action<IRenderedComponent<DynamicComponent>> second,
        Action<IRenderedComponent<DynamicComponent>>? before = null, bool reloadFails = false)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, parameters);
        await desk.SettleAsync();
        before?.Invoke(cut);

        desk.HoldNext(reload, reloadFails ? new InvalidOperationException("A fault.") : null);
        first(cut);
        await desk.SettleAsync();
        desk.Held.Should().Be(reload, "the page reloads after the action");
        desk.RefuseNext(refused, new UnauthorizedAccessException());
        second(cut);
        await desk.SettleAsync();
        await desk.ReleaseAsync();

        cut.Find("[role='alert']").TextContent.Should().Contain(ExceptionPresenter.PermissionMessage);
        cut.Markup.Contains("out of date").Should().Be(reloadFails);
    }
}
