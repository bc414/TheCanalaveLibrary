using System.Reflection;
using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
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
        /// <summary>What the page says once it is saved, where it says so.</summary>
        public string? Saved { get; init; }

        public override string ToString() => $"{Component.Name} {Write}";
    }

    internal static readonly RecommendationDto Rec = new(8, 5, new(42, "Writer", null, null, []), "<p>Read this.</p>", 0, false, false, 0,
        new(2026, 1, 1), IsLikedByCurrentUser: false, IsOwnRecommendation: true);

    internal static Route Chapters => new()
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
    private static readonly Action<IRenderedComponent<DynamicComponent>> GiveReason = cut => cut.Find("textarea").Change("A reason");
    private static readonly Action<IRenderedComponent<DynamicComponent>> PickUser =
        Raise<UserPicker>(p => p.OnUserSelected.InvokeAsync(new(42, "Someone", null, null, [])));
    private static readonly Action<IRenderedComponent<DynamicComponent>> AsAnothersList =
        Change<CustomListPage>(p => p.Detail = p.Detail! with { OwnerUserId = AnswerDesk.Viewer + 1 });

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
        Action<IRenderedComponent<DynamicComponent>> numbered =
            Change<ChapterManagerPanel>(p => p.Chapters = [.. p.Chapters!.Select((c, i) => c with { ChapterNumber = i + 1 })]);

        return
        [
            new(typeof(SettingsPage), [], "RemoveAsync", Raise<RevealManagementList>(l => l.OnRemove.InvokeAsync(l.Items[0])))
                { Saved = "Removed. It will ask again next time." },
            new(typeof(SettingsPage), [], "UpdateProfileAsync", Raise<ProfileSettingsForm>(f => f.OnSaveProfile.InvokeAsync(new("A tagline", null))))
                { Saved = "Profile saved." },
            new(typeof(SettingsPage), [], "UploadProfilePictureAsync", Raise<ProfileSettingsForm>(f => f.OnPictureSelected.InvokeAsync(new Picture())))
                { Saved = "Profile picture updated." },
            new(typeof(SettingsPage), [], "UpdateReaderSettingsAsync", Raise<ReaderSettingsForm>(f => f.OnSave.InvokeAsync(f.Initial)))
                { Saved = "Reader preferences saved." },
            new(typeof(SettingsPage), [], "UpdatePrivacySettingsAsync", Raise<PrivacySettingsForm>(f => f.OnSave.InvokeAsync(f.Initial)))
                { Saved = "Privacy settings saved." },
            new(typeof(SettingsPage), [], "UpdateAuthorSettingsAsync", Raise<AuthorSettingsForm>(f => f.OnSave.InvokeAsync(f.Initial)))
                { Saved = "Author preferences saved." },
            new(typeof(SettingsPage), [], "UpdateAppearanceAsync", Raise<AppearanceSettingsForm>(f => f.OnSave.InvokeAsync(new(1, true))))
                { Saved = "Appearance saved." },
            new(typeof(SettingsPage), [], "SetDisplayOrderAsync", Raise<BadgeSettingsForm>(f => f.OnSave.InvokeAsync(new([], []))))
                { Saved = "Badge display saved." },
            new(typeof(SettingsPage), [], "SubmitAccountForVerificationAsync",
                Raise<ExternalAccountsSettingsForm>(f => f.OnSubmitAccount.InvokeAsync(new(1, "https://example.org/me", "me", null))))
                { Saved = "Verification requested — a moderator will review it soon." },
            new(typeof(ModSubmissionsPage), [], "ApproveStoryAsync", Press("Approve")),
            new(typeof(ModSubmissionsPage), [], "RejectStoryAsync", Press("Confirm reject"), Press("Reject"), GiveReason),
            new(typeof(ModSubmissionsPage), [], "ApproveAccountVerificationAsync", Press("Approve"), Press("Imports")),
            new(typeof(ModSubmissionsPage), [], "RejectAccountVerificationAsync", Press("Confirm reject"), Press("Imports"), Press("Reject"), GiveReason),
            new(typeof(ModSubmissionsPage), [], "ApproveLinkVerificationAsync", PressNth("Approve", 2), Press("Imports")),
            new(typeof(ModSubmissionsPage), [], "RejectLinkVerificationAsync", Press("Confirm reject"), Press("Imports"), PressNth("Reject", 2), GiveReason),
            new(typeof(MyAcknowledgmentsPage), [], "RequestAcknowledgmentAsync", PressSave("Send Credit"), Choose("#ack-story"), Choose("#ack-role"), PickUser),
            new(typeof(MyAcknowledgmentsPage), [], "AcceptAsync", Press("Accept")),
            new(typeof(MyAcknowledgmentsPage), [], "DeclineAsync", Press("Decline")),
            new(typeof(MyAcknowledgmentsPage), [], "RevokeAsync", Press("Revoke")),
            new(typeof(MyStoryLineagesPage), [], "RequestLineageAsync", PressSave("Request Link"), Choose("#lineage-source-story"), Choose("#lineage-type"), pickStory),
            new(typeof(MyStoryLineagesPage), [], "ApproveLineageAsync", Press("Approve")),
            new(typeof(MyStoryLineagesPage), [], "RejectLineageAsync", Press("Reject")),
            new(typeof(MyStoryLineagesPage), [], "DeleteLineageAsync", Press("Remove")),
            new(typeof(GroupAdminRescuePanel), group, "AssignGroupAdminAsync", Press("Assign as admin"),
                Choose("select"), cut => cut.Find("textarea").Input("Asked by mail")),
            new(typeof(ChapterList), Chapters, "SetChapterReadAsync", MarkFirst),
            new(typeof(ChapterList), Chapters, "SetAllChaptersReadAsync", Confirm(Press("Mark all read"))),
            new(typeof(ChapterEditorPage), chapter, "SetPublishedAsync", Press("Publish")),
            new(typeof(ChapterEditorPage), chapter, "SetPrimaryVersionAsync", Press("Set as default")),
            new(typeof(ChapterEditorPage), chapter, "AddAlternateVersionAsync", Press("+ Add alternate version")),
            new(typeof(ChapterEditorPage), chapter, "AddAlternateVersionAsync", Press("Add as new version"),
                Raise<ChapterFileImport>(i => i.OnImported.InvokeAsync(new("A title", "<p>Text</p>", 1, [])))),
            new(typeof(ChapterManagerPanel), story, "MoveChapterAsync", cut =>
            {
                cut.FindAll("[draggable]")[0].DragStart();
                cut.FindAll("[draggable]")[1].Drop();
            }, numbered),
            new(typeof(ChapterManagerPanel), story, "MoveChapterAsync", Click("[aria-label^='Move '][aria-label$=' down']"), numbered),
            new(typeof(RecommendationSection), recs, "SetHiddenGemAsync", Click("[aria-label='Designate as Hidden Gem']"), oneRec),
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
            new(typeof(CustomListPage), list, "CloneListAsync", Press("Clone to my lists"), AsAnothersList),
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
            new(typeof(StoryArcManagerPanel), story, "DeleteArcAsync", Confirm(Press("Delete"))),
            new(typeof(StoryArcManagerPanel), story, "CreateArcAsync", Press("Add"), Press("+ Add arc")),
            new(typeof(StoryEditorPage), story, "RequestLinkVerificationAsync", Raise<StoryPropertiesForm>(f => f.OnRequestLinkVerification.InvokeAsync((71, null)))),
            new(typeof(BlogPostEditorPage), new() { ["BlogPostId"] = 7 }, "UpdateBlogPostAsync", SubmitBlogPost) { Saved = SavedNotice.Saved },
            new(typeof(SiteAnnouncementEditorPage), new() { ["BlogPostId"] = 7 }, "UpdateSiteBlogPostAsync", SubmitAnnouncement) { Saved = SavedNotice.Saved },
            new(typeof(ChapterEditorPage), chapter, "UpdateChapterContentAsync", SubmitChapter),
            new(typeof(GroupFolderManagementPage), group, "CreateFolderAsync", PressSave("Create Folder"), Type("#new-folder-name", "A folder")),
            new(typeof(GroupFolderManagementPage), group, "RenameFolderAsync", Press("Save"), Press("Rename")),
            new(typeof(MessagesPage), thread, "SendMessageAsync", Raise<MessageThread>(t => t.OnSendReply.InvokeAsync("<p>A reply</p>"))),
            new(typeof(MessagesPage), thread, "SetArchivedAsync", Raise<MessageThread>(t => t.OnToggleArchive.InvokeAsync(true))),
            new(typeof(MessagesPage), thread, "StartConversationAsync",
                Raise<ComposeConversationModal>(m => m.OnSubmit.InvokeAsync(("Someone", "A subject", "<p>Text</p>"))), Press("New")),
            new(typeof(ModReportsPage), [], "ResolveNoActionAsync", Press("No action"), Press("Act")),
            new(typeof(ModReportsPage), [], "ResolveWithRemovalAsync", Press("Hide content"),
                Change<ModReportsPage>(p => p.Reports = [p.Reports![0] with { EntityType = ReportedEntityType.Story }]), Press("Act"), cut => cut.Find("#action-notes").Change("A reason")),
            new(typeof(ModReportsPage), [], "ApplyAccountActionAsync", warn, Press("Act"), Press("Warn user")),
            new(typeof(ModUsersPage), new() { ["UserId"] = 7 }, "ApplyAccountActionToUserAsync", warn, Press("Warn")),
            new(typeof(ReportDialog), [], "SubmitReportAsync", PressSave("Submit Report"),
                Raise<ReportDialog>(d => d.OpenAsync(ReportedEntityType.Story, 7)), Choose("#report-reason")),
            new(typeof(SeriesCreateEditPage), series, "UpdateSeriesAsync", PressSave("Save Changes")) { Saved = SavedNotice.Saved },
            new(typeof(SeriesCreateEditPage), series, "AddStoryAsync", Press("Add"), Choose("#series-add-story")),
            new(typeof(SeriesCreateEditPage), series, "RemoveStoryAsync", Press("Remove")),
            new(typeof(SavedTagSelectionLoadFlyout), [], "UpdateAsync", FromItsMenu("Make public"), Press("Load saved")),
            new(typeof(SavedTagSelectionLoadFlyout), [], "UpdateAsync", Confirm(FromItsMenu("Overwrite tags with current")), Press("Load saved")),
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

    private sealed class Picture : IBrowserFile
    {
        public string Name => "me.png";
        public DateTimeOffset LastModified => default;
        public long Size => 1;
        public string ContentType => "image/png";
        public Stream OpenReadStream(long maxAllowedSize, CancellationToken cancellationToken) => new MemoryStream([1]);
    }

    private static readonly Action<IRenderedComponent<DynamicComponent>> SubmitBlogPost = Raise<BlogPostPropertiesForm>(f => f.OnValidSubmit.InvokeAsync());
    private static readonly Action<IRenderedComponent<DynamicComponent>> SubmitAnnouncement = Raise<SiteAnnouncementPropertiesForm>(f => f.OnValidSubmit.InvokeAsync());
    private static readonly Action<IRenderedComponent<DynamicComponent>> SubmitChapter = Raise<ChapterPropertiesForm>(f => f.OnValidSubmit.InvokeAsync());

    /// <summary>A button that says something else while its save is on its way.</summary>
    private static Action<IRenderedComponent<DynamicComponent>> PressSave(string text) =>
        cut => cut.FindAll("button").First(b => b.TextContent.Trim() is var says && (says == text || says.EndsWith("ing…"))).Click();

    internal static Action<IRenderedComponent<DynamicComponent>> Choose(string css) =>
        cut => cut.Find(css).Change(cut.Find(css).QuerySelectorAll("option").Last().GetAttribute("value"));

    internal static Action<IRenderedComponent<DynamicComponent>> FromItsMenu(string action) => cut =>
    {
        if (cut.FindAll("button").All(b => b.TextContent.Trim() != action)) Click("[aria-label='More actions']")(cut);
        AsStillEnabled(cut);
        Press(action)(cut);
    };

    /// <summary>Opens the dialog, unless it is open, and presses its Confirm.</summary>
    internal static Action<IRenderedComponent<DynamicComponent>> Confirm(Action<IRenderedComponent<DynamicComponent>> open) => cut =>
    {
        IRenderedComponent<ConfirmDialog>? dialog() => cut.FindComponents<ConfirmDialog>().FirstOrDefault(d => d.Instance.IsOpen);
        if (dialog() is null) open(cut);
        dialog()!.FindAll("button").Last().Click();
    };

    /// <summary>As the browser of a circuit still has the buttons just after a press.</summary>
    internal static void AsStillEnabled(IRenderedComponent<DynamicComponent> cut)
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
        cut.FindAll("[role='alert']").Select(a => a.TextContent.Trim()).Should().Equal(@case.Saved is null ? [] : [@case.Saved], "it is saved now");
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

    /// <summary>A write whose answer ends what its button was for.</summary>
    /// <param name="Handler">The button's: once the answer has taken the button away, the browser of a circuit still sends a
    /// press of it, for as long as the answer is on its way, and bUnit has no button left to press.</param>
    /// <param name="On">What the button hands it, from the component as it stands before the first press.</param>
    /// <param name="Then">What a method is answered with from the first press on, the write itself or the read after it.</param>
    public sealed record Ended(Type Component, Route Parameters, string Write, string Handler, Func<object, object?[]> On,
        (string Method, object? Answer)? Then, params Action<IRenderedComponent<DynamicComponent>>[] Before)
    {
        public override string ToString() => $"{Component.Name} {Handler} {Then?.Answer}";
    }

    public static TheoryData<Ended> Endeds()
    {
        static T of<T>(object component) => (T)component;
        static object?[] nothing(object component) => [];
        static object held(object component, string field) =>
            component.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(component)!;
        static object?[] firstArc(object component) => [((System.Collections.IList)held(component, "_rows"))[0]];
        static GroupDetailDto withFolders(params int[] ids) => new(7, "A group", null, GroupAudienceType.Standard, Rating.M, AnswerDesk.Viewer, null, 1,
            new(2026, 1, 1), [.. ids.Select(id => new GroupFolderDto(id, 7, null, $"Folder {id}", Rating.M, id, [], []))], [], 1);
        (string, object?) noCredits = ("GetManageDataForUserAsync", new StoryAcknowledgmentManageDto([], []));
        (string, object?) noLineage = ("GetManageDataForUserAsync", new StoryLineageManageDto([], []));
        (string, object?) noStories = ("GetPendingSubmissionsAsync", Array.Empty<StorySubmissionQueueItemDto>());
        (string, object?) noAccounts = ("GetPendingAccountVerificationsAsync", Array.Empty<PendingAccountVerificationDto>());
        (string, object?) noLinks = ("GetPendingLinkVerificationsAsync", Array.Empty<PendingLinkVerificationDto>());
        (string, object?) adopted = ("GetMyAdoptionPageAsync", new TagAdoptionPageDto(new TagChipDto { TagId = 7, TagName = "A tag" }, false, []));
        PollDto poll = new(7, "A poll", null, new(2026, 1, 1), null, false, PollResultsVisibility.Always, PollAnonymityMode.Public, 1, "author",
            false, 3, PollStatus.Open, true, true, [], false, 0, []);

        return
        [
            new(typeof(ModSubmissionsPage), [], "ApproveStoryAsync", "ApproveAsync", c => [of<ModSubmissionsPage>(c).Submissions![0]], noStories),
            new(typeof(ModSubmissionsPage), [], "RejectStoryAsync", "ConfirmRejectAsync", c => [of<ModSubmissionsPage>(c).Submissions![0].StoryId], noStories,
                Press("Reject"), GiveReason),
            new(typeof(ModSubmissionsPage), [], "ApproveAccountVerificationAsync", "ApproveAccountAsync",
                c => [of<ModSubmissionsPage>(c).PendingAccounts![0]], noAccounts, Press("Imports")),
            new(typeof(ModSubmissionsPage), [], "RejectAccountVerificationAsync", "ConfirmRejectAccountAsync",
                c => [of<ModSubmissionsPage>(c).PendingAccounts![0].UserExternalIdentityId], noAccounts, Press("Imports"), Press("Reject"), GiveReason),
            new(typeof(ModSubmissionsPage), [], "ApproveLinkVerificationAsync", "ApproveLinkAsync",
                c => [of<ModSubmissionsPage>(c).PendingLinks![0].StoryExternalLinkId], noLinks, Press("Imports")),
            new(typeof(ModSubmissionsPage), [], "RejectLinkVerificationAsync", "ConfirmRejectLinkAsync",
                c => [of<ModSubmissionsPage>(c).PendingLinks![0].StoryExternalLinkId], noLinks, Press("Imports"), PressNth("Reject", 2), GiveReason),
            new(typeof(MyAcknowledgmentsPage), [], "RequestAcknowledgmentAsync", "HandleRequestAsync", c => [of<MyAcknowledgmentsPage>(c).ManageData!], null,
                Choose("#ack-story"), Choose("#ack-role"), PickUser),
            new(typeof(MyAcknowledgmentsPage), [], "AcceptAsync", "HandleAcceptAsync", c => [of<MyAcknowledgmentsPage>(c).ManageData!.IncomingRequests[0]], noCredits),
            new(typeof(MyAcknowledgmentsPage), [], "DeclineAsync", "HandleDeclineAsync", c => [of<MyAcknowledgmentsPage>(c).ManageData!.IncomingRequests[0]], noCredits),
            new(typeof(MyAcknowledgmentsPage), [], "RevokeAsync", "HandleRevokeAsync", c => [of<MyAcknowledgmentsPage>(c).ManageData!.Outgoing[0]], noCredits),
            new(typeof(MyStoryLineagesPage), [], "RequestLineageAsync", "HandleRequestAsync", c => [of<MyStoryLineagesPage>(c).ManageData!], null,
                Choose("#lineage-source-story"), Choose("#lineage-type"),
                Raise<StoryTitlePicker>(p => p.OnStorySelected.InvokeAsync(new(1, "A story", "author")))),
            new(typeof(MyStoryLineagesPage), [], "ApproveLineageAsync", "HandleApproveAsync", c => [of<MyStoryLineagesPage>(c).ManageData!.IncomingRequests[0]], noLineage),
            new(typeof(MyStoryLineagesPage), [], "RejectLineageAsync", "HandleRejectAsync", c => [of<MyStoryLineagesPage>(c).ManageData!.IncomingRequests[0]], noLineage),
            new(typeof(MyStoryLineagesPage), [], "DeleteLineageAsync", "HandleRemoveAsync", c => [of<MyStoryLineagesPage>(c).ManageData!.Outgoing[0]], noLineage),
            new(typeof(GroupAdminRescuePanel), new() { ["GroupId"] = 7 }, "AssignGroupAdminAsync", "AssignAsync", nothing, null,
                Choose("select"), cut => cut.Find("textarea").Input("Asked by mail")),
            new(typeof(CustomListPage), new() { ["ListId"] = 7 }, "CloneListAsync", "CloneAsync", _ => [7], null, AsAnothersList),
            new(typeof(MyListsPage), [], "CreateListAsync", "CreateListAsync", nothing, null, Type("[aria-label='New list name']", "A list")),
            new(typeof(AddToCustomListMenuInner), new() { ["StoryId"] = 7 }, "CreateListAsync", "CreateAndAddAsync", nothing, null,
                Click("[aria-label='Add to list']"), Click("[aria-label='New list']"), Type("[aria-label='New list name']", "A list")),
            new(typeof(ProfilePage), new() { ["UserId"] = 7, ["Tab"] = "tag-selections" }, "CopyPublicSelectionAsync", "HandleCopyTagSelectionAsync",
                c => [7, of<ProfilePage>(c).TagSelectionItems![0].Id], null),
            new(typeof(MessagesPage), new() { ["ConversationId"] = 7 }, "StartConversationAsync", "HandleSubmitComposeAsync",
                _ => [("Someone", "A subject", "<p>Text</p>")], null, Press("New")),
            new(typeof(RecommendationSection), AcceptedActionReloadTests.AuthorsRecs, "UnblockAsync", "HandleUnblockAsync",
                c => [of<RecommendationSection>(c).Recs![0].RecommendationId],
                ("GetForStoryAsync", new List<RecommendationDto> { Rec with { Status = RecommendationStatusEnum.Approved } }),
                AcceptedActionReloadTests.Cards(RecommendationStatusEnum.Rejected)),
            new(typeof(StoryEditorPage), new() { ["StoryId"] = 7 }, "TransitionStatusAsync", "HandleTransitionAsync", _ => [(StoryStatusEnum.PendingApproval, StoryStatusEnum.Draft, (string?)null)],
                ("TransitionStatusAsync", StoryStatusEnum.PendingApproval)),
            new(typeof(StoryEditorPage), new() { ["StoryId"] = 7 }, "TransitionStatusAsync", "HandleTransitionAsync", _ => [(StoryStatusEnum.PendingApproval, StoryStatusEnum.Draft, (string?)null)],
                ("TransitionStatusAsync", StoryStatusEnum.InProgress)), // a trusted author's
            new(typeof(StoryEditorPage), new() { ["StoryId"] = 7 }, "RequestLinkVerificationAsync", "HandleRequestLinkVerification", _ => [(71, (string?)null)],
                ("GetStoryForEditAsync", new StoryEditDTO { ExternalLinks = [new() { StoryExternalLinkId = 71, VerificationRequested = true }] })),
            new(typeof(StoryArcManagerPanel), new() { ["StoryId"] = 7 }, "DeleteArcAsync", "DeleteRowAsync", firstArc, ("GetArcsForStoryAsync", Array.Empty<StoryArcDto>())),
            new(typeof(ModSpotlightPage), [], "RevokeSlotAsync", "RevokeAsync", c => [of<ModSpotlightPage>(c).RecentGrants![0].SlotId],
                ("GetRecentGrantsAsync", Array.Empty<SpotlightSlotAdminDto>())),
            new(typeof(PollView), new() { ["Poll"] = poll, ["CanManage"] = true }, "ClosePollAsync", "CloseAsync", nothing,
                ("GetPollAsync", poll with { Status = PollStatus.Closed })),
            new(typeof(TagAdoptionDetailPage), new() { ["TagId"] = 7 }, "AdoptAsync", "AdoptOneAsync", c => [7, of<TagAdoptionDetailPage>(c).Page!.Rows[0].StoryId], adopted),
            new(typeof(TagAdoptionDetailPage), new() { ["TagId"] = 7 }, "AdoptAllAsync", "AdoptAllAsync", _ => [7], adopted),
            new(typeof(SettingsPage), [], "SubmitAccountForVerificationAsync", "HandleSubmitExternalAccountAsync",
                _ => [new AddExternalAccountRequest(1, "https://example.org/me", "me", null)], ("GetMyExternalAccountsAsync", AnAccount(VerificationStatusEnum.Unverified))),
            new(typeof(SeriesCreateEditPage), new() { ["SeriesId"] = 7 }, "SwapStoriesAsync", "HandleSwapAsync",
                c => [held(c, "_opening"), of<SeriesCreateEditPage>(c).Members![0].StoryId, of<SeriesCreateEditPage>(c).Members![1].StoryId], null),
            new(typeof(GroupFolderManagementPage), new() { ["GroupId"] = 7 }, "SwapFoldersAsync", "HandleSwapAsync",
                c => [of<GroupFolderManagementPage>(c).Group!.FolderTree[0], of<GroupFolderManagementPage>(c).Group!.FolderTree[1]],
                ("GetByIdAsync", withFolders(2, 1, 3)), Change<GroupFolderManagementPage>(p => p.Group = withFolders(1, 2, 3))),
        ];
    }

    [Theory]
    [MemberData(nameof(Endeds), DisableDiscoveryEnumeration = true)]
    public async Task APressAfterItsAnswer_SendsNothing_AndLeavesWhatTheFirstOneDid(Ended ended)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(ended.Component, ended.Parameters);
        await desk.SettleAsync();
        foreach (Action<IRenderedComponent<DynamicComponent>> step in ended.Before)
        {
            step(cut);
            await desk.SettleAsync();
        }
        object component = cut.Instance.Instance!;
        Func<Task> pressAsync = Pressing(desk, cut, component, ended.Handler, ended.On(component));
        if (ended.Then is { } then) desk.Answers[then.Method] = then.Answer;

        await pressAsync();
        desk.Calls.Should().ContainSingle(c => c.StartsWith($"{ended.Write}("));
        string shown = AnswerDesk.Shows(cut);

        await pressAsync();
        desk.Calls.Should().ContainSingle(c => c.StartsWith($"{ended.Write}("));
        AnswerDesk.Shows(cut).Should().Be(shown);
        string[] confirmations = ["Submitted", "Published", "Verification requested"];
        cut.FindAll("[role='alert']").Where(a => !confirmations.Any(a.TextContent.Contains)).Should().BeEmpty();
    }

    /// <summary>A button that turns something on or off.</summary>
    /// <param name="Button">Its text or its label, before the first press.</param>
    /// <param name="Then">What a method is answered with once the first press has turned it, the write itself or the read after it.</param>
    public sealed record OnOff(Type Component, Route Parameters, string Button, (string Method, object? Answer)? Then,
        params Action<IRenderedComponent<DynamicComponent>>[] Before)
    {
        public override string ToString() => $"{Component.Name} {Button}";
    }

    public static TheoryData<OnOff> OnOffs()
    {
        Route member(bool follows) => new() { ["TargetUserId"] = 42, ["IsFollowing"] = follows, ["ReceiveAlerts"] = follows };
        Route comments = new() { ["GroupId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer };
        PollDto poll = new(7, "A poll", null, new(2026, 1, 1), null, false, PollResultsVisibility.Always, PollAnonymityMode.Public, 1, "author",
            false, 3, PollStatus.Open, true, true, [], false, 0, []);
        StoryCharacterRow character(int id) => new(new TagChipDto { TagId = id, TagName = $"Character {id}" }, new StoryCharacterDto { CharacterTagId = id });
        (string, object?) liked = ("SetLikeAsync", new LikeResultDto(1, true));
        Action<IRenderedComponent<DynamicComponent>> oneRec = Change<RecommendationSection>(s => s.Recs = [Rec]);

        return
        [
            new(typeof(FollowButton), member(follows: false), "Follow", null),
            new(typeof(FollowButton), member(follows: true), "Following", null),
            new(typeof(FollowButton), member(follows: true), "Disable alerts", null),
            new(typeof(CommentSection), comments, "Like comment", liked),
            new(typeof(RecommendationSection), AcceptedActionReloadTests.AuthorsRecs, "Like recommendation", liked, oneRec),
            new(typeof(RecommendationSection), AcceptedActionReloadTests.AuthorsRecs, "Designate as Hidden Gem", null, oneRec),
            new(typeof(RecommendationSection), AcceptedActionReloadTests.AuthorsRecs, "Add to Author's Picks",
                ("GetForStoryAsync", new List<RecommendationDto> { Rec with { IsHighlightedByAuthor = true } }), oneRec),
            new(typeof(BlogPostPage), new() { ["BlogPostId"] = 7 }, "♡ 100", liked),
            new(typeof(PollView), new() { ["Poll"] = poll, ["CanManage"] = true, ["ShowArchiveToggle"] = true }, "Archive",
                ("GetPollAsync", poll with { IsArchived = true })),
            new(typeof(CustomListPage), new() { ["ListId"] = 7 }, "Make public", null),
            new(typeof(ChapterList), Chapters, "Mark read or unread", null),
            new(typeof(PairingBuilder), new() { ["Characters"] = new[] { character(1), character(2) } }, "Character 1", null),
        ];
    }

    // The browser of a circuit shows the button as it was until it has the first press's answer.
    [Theory]
    [MemberData(nameof(OnOffs), DisableDiscoveryEnumeration = true)]
    public async Task AnOnOffButton_PressedAgainAsItWasDrawn_StaysAsTheFirstPressLeftIt(OnOff onOff)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(onOff.Component, onOff.Parameters);
        await desk.SettleAsync();
        foreach (Action<IRenderedComponent<DynamicComponent>> step in onOff.Before)
        {
            step(cut);
            await desk.SettleAsync();
        }
        string before = AnswerDesk.Shows(cut);
        Func<Task> press = cut.FindAll("button").First(b => onOff.Button == (b.GetAttribute("aria-label") ?? b.TextContent.Trim())).AsDrawn();
        if (onOff.Then is { } then) desk.Answers[then.Method] = then.Answer;

        _ = press();
        await desk.SettleAsync();
        string turned = AnswerDesk.Shows(cut);
        turned.Should().NotBe(before);
        int calls = desk.Calls.Count;

        _ = press();
        await desk.SettleAsync();
        AnswerDesk.Shows(cut).Should().Be(turned);
        desk.Calls.Skip(calls).Where(c => c.Contains("Async(")).Should().BeEmpty(); // an address is made up at every render
    }

    private static ExternalAccountDto[] AnAccount(VerificationStatusEnum status, string? reason = null) =>
        [new(1, "A site", "https://example.org/me", "me", status, reason)];

    // The page may have been open since before the moderator's answer. A request names the reason shown beside its button,
    // so the server refuses one over a reason not yet read, which then shows with what was typed.
    [Theory]
    [InlineData("me")]
    [InlineData("other")]
    public async Task AnAccountShownAsPending_ButRejectedSince_IsRequestedAgain_OnceItsReasonIsShown(string handle)
    {
        await using AnswerDesk desk = new();
        desk.Answers["GetMyExternalAccountsAsync"] = AnAccount(VerificationStatusEnum.Unverified);
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SettingsPage), new Route());
        await desk.SettleAsync();
        cut.Find("[aria-label$=' handle']").Change(handle);
        Func<Task> asDrawn() => cut.Find("[aria-label^='Request review for']").AsDrawn();
        async Task refusedAsync(Func<Task> press)
        {
            desk.RefuseNext("SubmitAccountForVerificationAsync", new ExternalVerificationValidationException(["Reviewed since."]));
            _ = press();
            await desk.SettleAsync();
            cut.Find("[role='alert']").TextContent.Should().Contain("Reviewed since.");
            cut.Markup.Should().Contain("Not confirmed — No code there.");
            cut.Find("[aria-label$=' handle']").GetAttribute("value").Should().Be(handle);
        }
        Func<Task> press = asDrawn();
        desk.Answers["GetMyExternalAccountsAsync"] = AnAccount(VerificationStatusEnum.Rejected, "No code there.");

        await refusedAsync(press);
        await refusedAsync(press); // made before the browser had the reason
        _ = asDrawn()();
        await desk.SettleAsync();

        desk.Arguments.OfType<AddExternalAccountRequest>().Select(r => (r.Handle, r.RejectionReasonShown))
            .Should().Equal((handle, null), (handle, null), (handle, "No code there."));
    }

    // Shown as pending, or as rejected where another tab has asked for the review anew.
    [Theory]
    [InlineData(VerificationStatusEnum.Unverified, 0)]
    [InlineData(VerificationStatusEnum.Rejected, 1)]
    public async Task AnAccountVerifiedSinceItWasShown_IsSaidToBeVerified(VerificationStatusEnum shown, int requests)
    {
        await using AnswerDesk desk = new();
        desk.Answers["GetMyExternalAccountsAsync"] = AnAccount(shown);
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SettingsPage), new Route());
        await desk.SettleAsync();

        desk.Answers["GetMyExternalAccountsAsync"] = AnAccount(VerificationStatusEnum.Verified);
        cut.Find("[aria-label^='Request review for']").Click();
        await desk.SettleAsync();

        desk.Calls.Count(c => c.StartsWith("SubmitAccountForVerificationAsync(")).Should().Be(requests);
        cut.FindAll("[role='alert']").Should().ContainSingle().Which.TextContent.Trim().Should().Be("Your A site account is already verified.");
    }

    // The reply's box goes with its answer, and what the browser is then asked for is not there: a fault in the log.
    [Fact]
    public async Task APressOnAReplysButton_OnceTheReplyIsPosted_ReadsNothing()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CommentSection), new Route { ["GroupId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer });
        await desk.SettleAsync();
        JSRuntimeInvocationHandler<string> read = desk.JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true);
        read.SetResult("<p>A reply</p>");
        Raise<CommentItem>(c => c.OnReply.InvokeAsync(c.Comment.CommentId))(cut);
        Func<Task> pressAsync = Pressing(desk, cut, cut.FindComponents<CommentEditor>().Single(e => e.Instance.SaveLabel == "Reply").Instance, "HandleSaveAsync");

        await pressAsync();
        cut.FindComponents<CommentEditor>().Should().ContainSingle("the reply's box is gone");
        await pressAsync();

        desk.Calls.Should().ContainSingle(c => c.StartsWith("PostGroupCommentAsync("));
        read.Invocations.Should().ContainSingle();
    }

    private static Func<Task> Pressing(AnswerDesk desk, IRenderedComponent<DynamicComponent> cut, object component, string handler, params object?[] on)
    {
        MethodInfo method = component.GetType().GetMethod(handler, BindingFlags.NonPublic | BindingFlags.Instance)!;
        EventCallback press = EventCallback.Factory.Create(component, () => (Task)method.Invoke(component, on)!);
        return async () =>
        {
            _ = cut.InvokeAsync(press.InvokeAsync);
            await desk.SettleAsync();
        };
    }

    // The copy opens in the page of the list it was made of, whose button the browser still has for a moment.
    [Fact]
    public async Task AListsCopy_OnceItIsOpen_IsNotClonedByAnotherPressOnTheList_WhichCanBeClonedAgain()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CustomListPage), new Route { ["ListId"] = 7 });
        await desk.SettleAsync();
        AsAnothersList(cut);
        CustomListDetailDto list = cut.FindComponent<CustomListPage>().Instance.Detail!;
        Func<Task> pressAsync = Pressing(desk, cut, cut.Instance.Instance!, "CloneAsync", 7);
        int cloned() => desk.Calls.Count(c => c.StartsWith("CloneListAsync("));
        await pressAsync();

        AnswerDesk.Move(cut, new Route { ["ListId"] = 8 });
        await pressAsync();
        await pressAsync();
        cloned().Should().Be(1);

        desk.Answers["GetListDetailAsync"] = list;
        AnswerDesk.Move(cut, new Route { ["ListId"] = 7 });
        await desk.SettleAsync();
        await pressAsync();
        cloned().Should().Be(2, "the viewer has come back to the list");
    }

    // Only once the browser has handed over the text does the page learn of the press.
    [Theory]
    [InlineData(typeof(CommentEditor), "OnSave", "Save")]
    [InlineData(typeof(MessageComposer), "OnSend", "Send")]
    [InlineData(typeof(RecommendationEditor), "OnSave", "Submit Recommendation")]
    public async Task APressWhileTheTextOfTheFirstIsRead_ReadsNothing_AndTheNextOneIsSent(Type editor, string callback, string button)
    {
        await using AnswerDesk desk = new();
        JSRuntimeInvocationHandler<string> read = desk.JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true);
        List<string> sent = [];
        IRenderedComponent<DynamicComponent> cut = desk.Open(editor, new Route { [callback] = EventCallback.Factory.Create<string>(this, sent.Add) });
        // On the dispatcher, where the recommendation's meter, which reads the text too, waits its turn.
        Task<int> pressAsync() => cut.InvokeAsync(() =>
        {
            int before = read.Invocations.Count;
            AsStillEnabled(cut);
            cut.Find($"[aria-label='{button}']").Click();
            return read.Invocations.Count - before;
        });

        (await pressAsync()).Should().Be(1);
        (await pressAsync()).Should().Be(0);
        read.SetResult("<p>A text</p>");
        cut.WaitForAssertion(() => sent.Should().Equal("<p>A text</p>"));

        await pressAsync();
        cut.WaitForAssertion(() => sent.Should().HaveCount(2));
    }

    // The box is empty once its text is sent, and a second click on it was refused for that, over what the first had sent.
    [Theory]
    [InlineData(typeof(CommentSection), "GroupId", "Post Comment", "PostGroupCommentAsync")]
    [InlineData(typeof(MessagesPage), "ConversationId", "Send Reply", "SendMessageAsync")]
    public async Task APressOnTheBoxThatASendHasEmptied_SendsNothing_UntilItHoldsATextAgain(Type component, string id, string button, string write)
    {
        await using AnswerDesk desk = new();
        Route parameters = new() { [id] = 7 };
        if (component == typeof(CommentSection)) parameters["CurrentUserId"] = AnswerDesk.Viewer;
        IRenderedComponent<DynamicComponent> cut = desk.Open(component, parameters);
        await desk.SettleAsync();
        async Task<int> sentAsync(string html)
        {
            desk.JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult(html);
            cut.Find($"[aria-label='{button}']").Click();
            await desk.SettleAsync();
            return desk.Calls.Count(c => c.StartsWith($"{write}("));
        }
        const string empty = "<p><br></p>";

        (await sentAsync(empty)).Should().Be(1, "nothing was sent before it, so its refusal is owed");
        (await sentAsync("<p>A text</p>")).Should().Be(2);
        (await sentAsync(empty)).Should().Be(2);
        (await sentAsync(empty)).Should().Be(2);
        (await sentAsync("<p>Another</p>")).Should().Be(3);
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
        WaitsAsync(typeof(ChapterList), Chapters, ("SetChapterReadAsync", MarkFirst), ("SetAllChaptersReadAsync", Confirm(Press("Mark all read"))), allFirst);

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
