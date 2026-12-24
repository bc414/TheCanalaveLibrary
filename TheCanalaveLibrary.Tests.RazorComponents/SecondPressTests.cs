using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.LateAnswerTests;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// A control that saves by itself, pressed again before its first press is answered, sends nothing more: the second
/// press's save once left the first one's refusal on screen over what it had saved, and made a second list, version or
/// copy. The next press after the answer saves, and takes the message away. Each case holds the first write back at the
/// <see cref="AnswerDesk"/> and refuses it last. Where two controls save the same thing, the save of either takes the
/// other's refusal away. Tier: RazorComponents (bUnit).
/// </summary>
public class SecondPressTests
{
    public sealed record Case(Type Component, Route Parameters, string Write, Action<IRenderedComponent<DynamicComponent>> Act,
        params Action<IRenderedComponent<DynamicComponent>>[] Before)
    {
        public override string ToString() => $"{Component.Name} {Write}";
    }

    internal static readonly RecommendationDto Rec = new(8, 5, new(42, "Writer", null, null, []), "<p>Read this.</p>", 0, false, false, 0,
        new(2026, 1, 1), IsLikedByCurrentUser: false, IsOwnRecommendation: true);

    private static Route Chapters => new()
    {
        ["StoryId"] = 7,
        ["CanMarkRead"] = true,
        ["Chapters"] = new ChapterListEntryDto[]
        {
            new(71, 1, "First", 100, true, new(2026, 1, 1), false, 0f, []),
            new(72, 2, "Second", 100, true, new(2026, 1, 1), false, 0f, []),
        },
    };

    private static readonly Action<IRenderedComponent<DynamicComponent>> MarkFirst = Click("[aria-label='Mark read or unread']");

    public static TheoryData<Case> Cases()
    {
        Route chapter = new() { ["StoryId"] = 7, ["ChapterNumber"] = 1, ["VersionOrder"] = 1 };
        Route story = new() { ["StoryId"] = 7 };
        Route recs = new() { ["StoryId"] = 7, ["StoryAuthorId"] = AnswerDesk.Viewer, ["CurrentUserId"] = AnswerDesk.Viewer };
        Route list = new() { ["ListId"] = 7 };
        Route adoption = new() { ["TagId"] = 7 };
        Route group = new() { ["GroupId"] = 7 };
        Route series = new() { ["SeriesId"] = 7 };
        Route thread = new() { ["ConversationId"] = 7 };
        Action<IRenderedComponent<DynamicComponent>> warn = Raise<AccountActionPanel>(p => p.OnConfirm.InvokeAsync(new("A reason", null)));
        Action<IRenderedComponent<DynamicComponent>> card(Func<RecommendationCard, EventCallback<int>> callback) =>
            Raise<RecommendationCard>(c => callback(c).InvokeAsync(c.Rec.RecommendationId));
        Action<IRenderedComponent<DynamicComponent>> oneRec = Change<RecommendationSection>(s => s.Recs = [Rec]);
        Action<IRenderedComponent<DynamicComponent>> pickStory =
            Raise<StoryTitlePicker>(p => p.OnStorySelected.InvokeAsync(new(1, "A story", "author")));

        return
        [
            new(typeof(ChapterList), Chapters, "SetChapterReadAsync", MarkFirst),
            new(typeof(ChapterList), Chapters, "SetAllChaptersReadAsync", Press("Mark all read")),
            new(typeof(ChapterEditorPage), chapter, "SetPublishedAsync", Press("Publish")),
            new(typeof(ChapterEditorPage), chapter, "SetPrimaryVersionAsync", Press("Set as default")),
            new(typeof(ChapterEditorPage), chapter, "AddAlternateVersionAsync", Press("+ Add alternate version")),
            new(typeof(ChapterEditorPage), chapter, "AddAlternateVersionAsync", Press("Add as new version"),
                Raise<ChapterFileImport>(i => i.OnImported.InvokeAsync(new("A title", "<p>Text</p>", 1, [])))),
            new(typeof(ChapterManagerPanel), story, "MoveChapterAsync", cut =>
            {
                cut.FindAll("[draggable]")[0].DragStart();
                cut.FindAll("[draggable]")[1].Drop();
            }, Change<ChapterManagerPanel>(p => p.Chapters = [.. p.Chapters!.Select((c, i) => c with { ChapterNumber = i + 1 })])),
            new(typeof(RecommendationSection), recs, "SetHiddenGemAsync", card(c => c.OnToggleHiddenGem), oneRec),
            new(typeof(RecommendationSection), recs, "SetReadItLaterFromRecommendationAsync", card(c => c.OnReadItLater), oneRec),
            new(typeof(ReadItLaterRecommendationCard), new() { ["Rec"] = Rec, ["CurrentUserId"] = AnswerDesk.Viewer },
                "SetReadItLaterFromRecommendationAsync", card(c => c.OnReadItLater)),
            new(typeof(AddToCustomListMenu), story, "AddStoryAsync", Click("[aria-label^='Toggle list']"), Click("[aria-label='Add to list']")),
            new(typeof(AddToCustomListMenu), story, "CreateListAsync", Click("[aria-label='Create list and add story']"),
                Click("[aria-label='Add to list']"), Click("[aria-label='New list']"), Type("[aria-label='New list name']", "A list")),
            new(typeof(CustomListPage), list, "RenameListAsync", Press("Save"), Press("Rename")),
            new(typeof(CustomListPage), list, "SetListVisibilityAsync", Press("Make public")),
            new(typeof(CustomListPage), list, "AddStoryAsync", pickStory),
            new(typeof(CustomListPage), list, "RemoveStoryAsync", Press("✕ Remove")),
            new(typeof(CustomListPage), list, "CloneListAsync", Press("Clone to my lists"),
                Change<CustomListPage>(p => p.Detail = p.Detail! with { OwnerUserId = AnswerDesk.Viewer + 1 })),
            new(typeof(MyListsPage), [], "CreateListAsync", Press("Create list"), Type("[aria-label='New list name']", "A list")),
            new(typeof(FanonAxisPage), new() { ["AxisSlug"] = "characters" }, "NotifyNewAuthorsAsync", Press("Notify 100 new authors")),
            new(typeof(FanonAxisPage), new() { ["AxisSlug"] = "characters" }, "LinkGroupAsync", Press("Create “A name” and notify"),
                Change<FanonAxisPage>(p => p.Groups = [p.Groups![0] with { LinkedTargetTag = null }]), Press("Link to tag…"),
                cut => cut.Find("[placeholder='New tag name']").Change("A name")),
            new(typeof(TagAdoptionDetailPage), adoption, "AdoptAsync", Press("Adopt")),
            new(typeof(TagAdoptionDetailPage), adoption, "AdoptAllAsync", Press("Adopt on all 2 stories")),
            new(typeof(TagAdoptionDetailPage), adoption, "SetDismissedAsync", Press("Not my character/setting — dismiss (reversible)")),
            new(typeof(TagAdoptionsPage), [], "SetDismissedAsync", Press("Restore"),
                Change<TagAdoptionsPage>(p => p.Summaries = [p.Summaries![0] with { IsDismissed = true }])),
            new(typeof(GroupPage), group, "LeaveAsync", Press("Leave")),
            new(typeof(GroupPage), group, "AddStoryAsync", cut =>
            {
                if (cut.FindComponents<StoryTitlePicker>().Count == 0) Press("+ Add Story")(cut); // a pick closes it
                pickStory(cut);
            }),
            new(typeof(GroupPage), group, "UnassignStoryFromFolderAsync", Press("×")),
            new(typeof(ModUsersPage), new() { ["UserId"] = 7 }, "SetCanAutoApproveAsync", Press("Confirm"), Press("Restore auto-approve"),
                cut => cut.Find("#auto-approve-reason").Change("A reason")),
            new(typeof(NotificationBell), [], "MarkAllAsReadAsync", Press("Mark all read"), Click("[aria-label$='notifications']")),
            new(typeof(NotificationBell), [], "MarkAsReadAsync", Raise<NotificationItem>(n => n.OnActivate.InvokeAsync()), Click("[aria-label$='notifications']")),
            new(typeof(NotificationsPage), [], "MarkAllAsReadAsync", Press("Mark all read")),
            new(typeof(NotificationsPage), [], "MarkAsReadAsync", Raise<NotificationItem>(n => n.OnActivate.InvokeAsync())),
            new(typeof(ProfilePage), new() { ["UserId"] = 7, ["Tab"] = "lists" }, "RemoveVouchAsync", Raise<ProfileBanner>(b => b.OnRemoveVouch.InvokeAsync(9))),
            new(typeof(ProfilePage), new() { ["UserId"] = 7, ["Tab"] = "tag-selections" }, "CopyPublicSelectionAsync", Press("Add to my filters")),
            new(typeof(StoryArcManagerPanel), story, "UpdateArcAsync", Press("Save")),
            new(typeof(StoryArcManagerPanel), story, "DeleteArcAsync", Press("Delete")),
            new(typeof(StoryArcManagerPanel), story, "CreateArcAsync", Press("Add"), Press("+ Add arc")),
            new(typeof(StoryEditorPage), story, "RequestLinkVerificationAsync", Raise<StoryPropertiesForm>(f => f.OnRequestLinkVerification.InvokeAsync(71))),
            new(typeof(BlogPostEditorPage), new() { ["BlogPostId"] = 7 }, "UpdateBlogPostAsync", SubmitBlogPost),
            new(typeof(SiteAnnouncementEditorPage), new() { ["BlogPostId"] = 7 }, "UpdateSiteBlogPostAsync", SubmitAnnouncement),
            new(typeof(ChapterEditorPage), chapter, "UpdateChapterContentAsync", SubmitChapter),
            new(typeof(GroupFolderManagementPage), group, "CreateFolderAsync", PressSave("Create Folder"), Type("#new-folder-name", "A folder")),
            new(typeof(GroupFolderManagementPage), group, "RenameFolderAsync", Press("Save"), Press("Rename")),
            new(typeof(MessagesPage), thread, "SendMessageAsync", Raise<MessageThread>(t => t.OnSendReply.InvokeAsync("<p>A reply</p>"))),
            new(typeof(MessagesPage), thread, "SetArchivedAsync", Raise<MessageThread>(t => t.OnToggleArchive.InvokeAsync())),
            new(typeof(MessagesPage), thread, "StartConversationAsync",
                Raise<ComposeConversationModal>(m => m.OnSubmit.InvokeAsync(("Someone", "A subject", "<p>Text</p>"))), Press("New")),
            new(typeof(ModReportsPage), [], "ResolveNoActionAsync", Press("No action"), Press("Act")),
            new(typeof(ModReportsPage), [], "ResolveWithRemovalAsync", Press("Hide content"),
                Change<ModReportsPage>(p => p.Reports = [p.Reports![0] with { EntityType = ReportedEntityType.Story }]), Press("Act"), cut => cut.Find("#action-notes").Change("A reason")),
            new(typeof(ModReportsPage), [], "ApplyAccountActionAsync", warn, Press("Act"), Press("Warn user")),
            new(typeof(ModUsersPage), new() { ["UserId"] = 7 }, "ApplyAccountActionToUserAsync", warn, Press("Warn")),
            new(typeof(ReportDialog), [], "SubmitReportAsync", PressSave("Submit Report"),
                Raise<ReportDialog>(d => d.OpenAsync(ReportedEntityType.Story, 7)), Choose("#report-reason")),
            new(typeof(SeriesCreateEditPage), series, "UpdateSeriesAsync", PressSave("Save Changes")),
            new(typeof(SeriesCreateEditPage), series, "AddStoryAsync", Press("Add"), Choose("#series-add-story")),
            new(typeof(SeriesCreateEditPage), series, "RemoveStoryAsync", Press("Remove")),
            new(typeof(SavedTagSelectionLoadFlyout), [], "UpdateAsync", FromItsMenu("Make public"), Press("Load saved")),
            new(typeof(SavedTagSelectionLoadFlyout), [], "UpdateAsync", FromItsMenu("Overwrite tags with current"), Press("Load saved")),
            new(typeof(SavedTagSelectionLoadFlyout), [], "UpdateAsync", Press("Save"), Press("Load saved"), FromItsMenu("Rename / edit note")),
            new(typeof(SavedTagSelectionSaveDialog), new() { ["IncludedTagIds"] = new[] { 1 } }, "CreateAsync", PressSave("Save"),
                Press("Save current…"), Type("#stsd-nickname", "A name")),
            new(typeof(TagDirectoryPage), [], "UpdateTagAsync", cut => cut.Find("form").Submit(), Click("[title^='Edit ']")),
            new(typeof(GroupPage), group, "RemoveStoryAsync", Confirm(Press("Remove from group"))),
            new(typeof(GroupFolderManagementPage), group, "DeleteFolderAsync", Confirm(Press("Delete"))),
            new(typeof(MyListsPage), [], "DeleteListAsync", Confirm(Press("Delete"))),
            new(typeof(SavedTagSelectionLoadFlyout), [], "DeleteAsync", Confirm(FromItsMenu("Delete")), Press("Load saved")),
        ];
    }

    /// <summary>What a second press would store twice, and whose answer takes the page or the button with it.</summary>
    public static TheoryData<Case> Creates() =>
    [
        new(typeof(BlogPostEditorPage), [], "CreateProfileBlogPostAsync", SubmitBlogPost),
        new(typeof(SiteAnnouncementEditorPage), [], "CreateSiteBlogPostAsync", SubmitAnnouncement),
        new(typeof(GroupBlogPostEditorPage), new() { ["GroupId"] = 7 }, "CreateGroupBlogPostAsync", SubmitBlogPost),
        new(typeof(ChapterEditorPage), new() { ["StoryId"] = 0 }, "CreateChapterAsync", SubmitChapter), // the story that lists the chapter the desk makes
        new(typeof(StoryEditorPage), [], "CreateStoryAsync", Raise<StoryPropertiesForm>(f => f.OnValidSubmit.InvokeAsync())),
        new(typeof(GroupCreateEditPage), [], "CreateGroupAsync", PressSave("Create Group")),
        new(typeof(SeriesCreateEditPage), [], "CreateSeriesAsync", PressSave("Create Series")),
        new(typeof(SelectionAdoptButton), new() { ["SelectionId"] = 7 }, "CopyPublicSelectionAsync", Click("button")),
    ];

    private static readonly Action<IRenderedComponent<DynamicComponent>> SubmitBlogPost = Raise<BlogPostPropertiesForm>(f => f.OnValidSubmit.InvokeAsync());
    private static readonly Action<IRenderedComponent<DynamicComponent>> SubmitAnnouncement = Raise<SiteAnnouncementPropertiesForm>(f => f.OnValidSubmit.InvokeAsync());
    private static readonly Action<IRenderedComponent<DynamicComponent>> SubmitChapter = Raise<ChapterPropertiesForm>(f => f.OnValidSubmit.InvokeAsync());

    /// <summary>A button that says something else while its save is on its way.</summary>
    private static Action<IRenderedComponent<DynamicComponent>> PressSave(string text) =>
        cut => cut.FindAll("button").First(b => b.TextContent.Trim() is var says && (says == text || says.EndsWith("ing…"))).Click();

    private static Action<IRenderedComponent<DynamicComponent>> Choose(string css) =>
        cut => cut.Find(css).Change(cut.Find(css).QuerySelectorAll("option").Last().GetAttribute("value"));

    private static Action<IRenderedComponent<DynamicComponent>> FromItsMenu(string action) => cut =>
    {
        if (cut.FindAll("button").All(b => b.TextContent.Trim() != action)) Click("[aria-label='More actions']")(cut);
        AsStillEnabled(cut);
        Press(action)(cut);
    };

    /// <summary>Opens the dialog, unless it is open, and presses its Confirm.</summary>
    private static Action<IRenderedComponent<DynamicComponent>> Confirm(Action<IRenderedComponent<DynamicComponent>> open) => cut =>
    {
        IRenderedComponent<ConfirmDialog>? dialog() => cut.FindComponents<ConfirmDialog>().FirstOrDefault(d => d.Instance.IsOpen);
        if (dialog() is null) open(cut);
        dialog()!.FindAll("button").Last().Click();
    };

    /// <summary>As the browser of a circuit still has the buttons just after a press.</summary>
    private static void AsStillEnabled(IRenderedComponent<DynamicComponent> cut)
    {
        foreach (IElement waiting in cut.FindAll("button[disabled]")) waiting.RemoveAttribute("disabled");
    }

    [Theory]
    [MemberData(nameof(Cases), DisableDiscoveryEnumeration = true)]
    [MemberData(nameof(Creates), DisableDiscoveryEnumeration = true)]
    public async Task ASecondPress_BeforeTheFirstIsRefused_SendsNothing_AndTheNextOneClearsTheMessage(Case @case)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(@case.Component, @case.Parameters);
        await desk.SettleAsync();
        foreach (Action<IRenderedComponent<DynamicComponent>> step in @case.Before)
        {
            step(cut);
            await desk.SettleAsync();
        }
        int sent() => desk.Calls.Count(c => c.StartsWith($"{@case.Write}("));

        desk.HoldNext(@case.Write, new SessionExpiredException());
        @case.Act(cut);
        await desk.SettleAsync();
        desk.Held.Should().Be(@case.Write, "the press asks for it");
        AsStillEnabled(cut);
        @case.Act(cut);
        await desk.SettleAsync();
        sent().Should().Be(1, "the first press is still on its way");
        await desk.ReleaseAsync();
        cut.FindAll("[role='alert']").Should().ContainSingle("nothing is saved").Which.TextContent.Should().Contain(new SessionExpiredException().Message);

        @case.Act(cut);
        await desk.SettleAsync();
        sent().Should().Be(2);
        cut.FindAll("[role='alert']").Should().BeEmpty("it is saved now");
    }

    // A page is still there to be pressed until the browser has left it, and a button until the browser has the answer.
    [Theory]
    [MemberData(nameof(Creates), DisableDiscoveryEnumeration = true)]
    public async Task APressAfterTheCreateWasAccepted_CreatesNothingMore(Case @case)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(@case.Component, @case.Parameters);
        await desk.SettleAsync();
        foreach (Action<IRenderedComponent<DynamicComponent>> step in @case.Before)
        {
            step(cut);
            await desk.SettleAsync();
        }
        @case.Act(cut);
        await desk.SettleAsync();

        AsStillEnabled(cut);
        @case.Act(cut);
        await desk.SettleAsync();

        desk.Calls.Should().ContainSingle(c => c.StartsWith($"{@case.Write}("));
        cut.FindAll("[role='alert']").Should().BeEmpty();
    }

    [Fact]
    public async Task ATagsForm_OpenedWhileTheDirectoryIsReadAgain_CanBeSent()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(TagDirectoryPage), new Route());
        await desk.SettleAsync();
        Press("+ New Tag")(cut);
        desk.HoldNext("GetTagDirectoryAsync");
        cut.Find("form").Submit();
        await desk.SettleAsync();
        desk.Held.Should().NotBeNull("the save was accepted");

        Press("+ New Tag")(cut);

        cut.Find("form button[type=submit]").HasAttribute("disabled").Should().BeFalse("the last tag's save is answered");
    }

    // One press's save covers what the other's was about, so neither is taken while the other is on its way.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AChaptersMark_AndMarkAll_WaitForEachOther(bool allFirst) =>
        WaitsAsync(typeof(ChapterList), Chapters, ("SetChapterReadAsync", MarkFirst), ("SetAllChaptersReadAsync", Press("Mark all read")), allFirst);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AStorysAdoption_AndAdoptAll_WaitForEachOther(bool allFirst) =>
        WaitsAsync(typeof(TagAdoptionDetailPage), new() { ["TagId"] = 7 },
            ("AdoptAsync", Press("Adopt")), ("AdoptAllAsync", Press("Adopt on all 2 stories")), allFirst);

    private static async Task WaitsAsync(Type component, Route parameters, (string Write, Action<IRenderedComponent<DynamicComponent>> Act) one,
        (string Write, Action<IRenderedComponent<DynamicComponent>> Act) all, bool allFirst)
    {
        (var first, var second) = allFirst ? (all, one) : (one, all);
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(component, parameters);
        await desk.SettleAsync();

        desk.HoldNext(first.Write, new SessionExpiredException());
        first.Act(cut);
        second.Act(cut);
        await desk.SettleAsync();
        desk.Calls.Should().NotContain(c => c.StartsWith($"{second.Write}("));

        await desk.ReleaseAsync();
        second.Act(cut);
        await desk.SettleAsync();
        desk.Calls.Should().Contain(c => c.StartsWith($"{second.Write}("));
        cut.FindAll("[role='alert']").Should().BeEmpty();
    }

    // The story's own buttons save the mark a card's Read It Later does, and the host then hands it down.
    [Theory]
    [InlineData(typeof(ReadItLaterRecommendationCard), nameof(ReadItLaterRecommendationCard.IsReadItLaterSaved), true)]
    [InlineData(typeof(ReadItLaterRecommendationCard), nameof(ReadItLaterRecommendationCard.IsReadItLaterSaved), false)]
    [InlineData(typeof(RecommendationSection), nameof(RecommendationSection.StoryIsReadItLater), true)]
    [InlineData(typeof(RecommendationSection), nameof(RecommendationSection.StoryIsReadItLater), false)]
    public async Task ACardsRefusedReadItLater_SavedByTheStorysButtons_LeavesNoMessage(Type component, string saved, bool refusedFirst)
    {
        await using AnswerDesk desk = new();
        Route parameters = component == typeof(RecommendationSection)
            ? new() { ["StoryId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer }
            : new() { ["Rec"] = Rec, ["CurrentUserId"] = AnswerDesk.Viewer };
        IRenderedComponent<DynamicComponent> cut = desk.Open(component, parameters);
        await desk.SettleAsync();
        if (component == typeof(RecommendationSection)) Change<RecommendationSection>(s => s.Recs = [Rec])(cut);

        desk.HoldNext("SetReadItLaterFromRecommendationAsync", new SessionExpiredException());
        Click("[aria-label='Save this story to Read It Later']")(cut);
        if (refusedFirst)
        {
            await desk.ReleaseAsync();
            cut.FindAll("[role='alert']").Should().ContainSingle("nothing is saved");
        }
        AnswerDesk.Move(cut, new Route(parameters) { [saved] = true });
        if (!refusedFirst) await desk.ReleaseAsync();
        cut.FindAll("[role='alert']").Should().BeEmpty("the story is saved");

        AnswerDesk.Move(cut, new Route(parameters) { [saved] = false });
        cut.FindAll("[role='alert']").Should().BeEmpty("the story was taken off again since");
    }

    // Each of the three can take a story out of a folder.
    [Theory]
    [InlineData("AssignStoryToFolderAsync", "UnassignStoryFromFolderAsync")]
    [InlineData("UnassignStoryFromFolderAsync", "AssignStoryToFolderAsync")]
    [InlineData("UnassignStoryFromFolderAsync", "RemoveStoryAsync")]
    [InlineData("RemoveStoryAsync", "UnassignStoryFromFolderAsync")]
    public async Task AGroupsRefusedFiling_LeavesNoMessage_OnceAnotherControlHasFiledTheStory(string refused, string accepted)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(GroupPage), new Route { ["GroupId"] = 7 });
        await desk.SettleAsync();
        async Task pressAsync(string write)
        {
            if (write == "AssignStoryToFolderAsync") Refile(cut);
            else if (write == "UnassignStoryFromFolderAsync") Press("×")(cut);
            else
            {
                Press("Remove from group")(cut);
                Press("Remove")(cut);
            }
            await desk.SettleAsync();
            desk.Calls.Should().Contain(c => c.StartsWith($"{write}("));
        }

        desk.RefuseNext(refused, new SessionExpiredException());
        await pressAsync(refused);
        cut.FindAll("[role='alert']").Should().ContainSingle();

        await pressAsync(accepted);
        cut.FindAll("[role='alert']").Should().BeEmpty();
    }

    [Theory]
    [InlineData("AssignStoryToFolderAsync")]
    [InlineData("UnassignStoryFromFolderAsync")]
    [InlineData("RemoveStoryAsync")]
    public async Task AStorysFilingControls_WaitForEachOther(string first)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(GroupPage), new Route { ["GroupId"] = 7 });
        await desk.SettleAsync();
        // The desk's stories and the group's rows of them do not match, so the page takes the first story's row for 0.
        Change<GroupPage>(p => p.Group = p.Group! with { FolderTree = [p.Group.FolderTree[0] with { Stories = [new(0, p.Stories![0].StoryId)] }] })(cut);
        IElement[] controls() => [cut.Find("select[aria-label^='Move ']"), cut.FindAll("button").First(b => b.TextContent.Trim() == "Remove from group"),
            cut.FindAll("button").First(b => b.TextContent.Trim() == "×")];

        desk.HoldNext(first, new SessionExpiredException());
        (first switch
        {
            "AssignStoryToFolderAsync" => Refile,
            "UnassignStoryFromFolderAsync" => Press("×"),
            _ => Confirm(Press("Remove from group")),
        })(cut);
        await desk.SettleAsync();
        desk.Held.Should().NotBeNull();
        controls().Should().OnlyContain(c => c.HasAttribute("disabled"));

        await desk.ReleaseAsync();
        controls().Should().NotContain(c => c.HasAttribute("disabled"));
        cut.FindAll("[role='alert']").Should().ContainSingle();
    }

    private static void Refile(IRenderedComponent<DynamicComponent> cut)
    {
        IElement menu = cut.Find("select[aria-label^='Move ']");
        menu.Change(menu.QuerySelectorAll("option").Last().GetAttribute("value"));
    }

    internal static Action<IRenderedComponent<DynamicComponent>> Click(string css) => cut => cut.Find(css).Click();

    internal static Action<IRenderedComponent<DynamicComponent>> Type(string css, string text) => cut => cut.Find(css).Input(text);

    /// <summary>Puts the component in a state the desk's made-up data does not hold.</summary>
    internal static Action<IRenderedComponent<DynamicComponent>> Change<T>(Action<T> to) where T : IComponent => cut =>
    {
        to(cut.FindComponent<T>().Instance);
        cut.FindComponent<T>().Render();
    };
}
