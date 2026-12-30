using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.LateAnswerTests;
using static TheCanalaveLibrary.Tests.RazorComponents.SecondPressTests;
using Act = System.Action<Bunit.IRenderedComponent<Microsoft.AspNetCore.Components.DynamicComponent>>;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// On a circuit a page's button stays in the browser, and takes a press, until the answer to the click before is there: a
/// press that comes once something else is open is for what the button was drawn for, with what was typed there, and leaves
/// what was opened since as it is. `No action` on one report closed the next one, a folder's Save took the name in another
/// folder's box, and a new series' name was stored on the series the author had gone back to (2026-12-30). A press on a
/// component that has left the page is dropped, as Blazor does. The unit tests' <c>LatePressTests</c> finds a page's button
/// that names nothing, and their <c>UnkeyedRowTests</c> a row that would take the press on the one before it. Tier:
/// RazorComponents (bUnit).
/// </summary>
public class LatePressTests
{
    private const int Left = 6, Shown = 7;
    private const string Typed = "Typed";

    private static IElement Button(IRenderedComponent<IComponent> cut, string text, int nth = 0) =>
        cut.FindAll("button").Where(b => b.TextContent.Trim() == text || text.Length == 1 && b.TextContent.Trim().StartsWith(text)).ElementAt(nth);

    private static async Task<IRenderedComponent<DynamicComponent>> OpenAsync(AnswerDesk desk, Type page, Route? route = null, params Act[] steps)
    {
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, route ?? []);
        await desk.SettleAsync();
        foreach (Act step in steps)
        {
            step(cut);
            await desk.SettleAsync();
        }
        return cut;
    }

    private static async Task PressAsync(AnswerDesk desk, Func<Task> press)
    {
        _ = press();
        await desk.SettleAsync();
    }

    // ── The page has moved on to another address ────────────────────────────────────

    /// <param name="Button">What is pressed on the page that is left.</param>
    /// <param name="Before">What is typed or picked there first.</param>
    public sealed record Late(Type Page, Route Left, Route Shown, string Button, string Write, params Act[] Before)
    {
        public (string Method, object? Answer)? Given { get; init; }
        public override string ToString() => $"{Page.Name} {Write}";
    }

    public static TheoryData<Late> Lates()
    {
        static Route id(string parameter, int? value) => new() { [parameter] = value };
        static Route selections(int user) => new() { ["UserId"] = user, ["Tab"] = "tag-selections" };
        static Act change(string css) => cut => cut.Find(css).Change(Typed);
        Late page<T>(string parameter, string button, string write, params Act[] before) =>
            new(typeof(T), id(parameter, LatePressTests.Left), id(parameter, LatePressTests.Shown), button, write, before);
        Act rename = cut => { Button(cut, "Rename").Click(); cut.Find("[aria-label='List name']").Input(Typed); };
        Act pickAStory = cut => cut.Find("#series-add-story").Change(cut.FindAll("#series-add-story option")[1].GetAttribute("value"));

        return
        [
            page<BlogPostPage>("BlogPostId", "♡", "SetLikeAsync"),
            page<GroupPage>("GroupId", "Join Group", "JoinAsync") with { Given = ("GetCurrentUserRoleAsync", null) },
            page<GroupPage>("GroupId", "Leave", "LeaveAsync"),
            page<GroupPage>("GroupId", "×", "UnassignStoryFromFolderAsync"),
            page<TagAdoptionDetailPage>("TagId", "Adopt", "AdoptAsync"),
            page<TagAdoptionDetailPage>("TagId", "Adopt on all 2 stories", "AdoptAllAsync"),
            page<TagAdoptionDetailPage>("TagId", "Not my character/setting — dismiss (reversible)", "SetDismissedAsync"),
            page<CustomListPage>("ListId", "Save", "RenameListAsync", rename),
            page<CustomListPage>("ListId", "Make public", "SetListVisibilityAsync"),
            page<CustomListPage>("ListId", "Clone to my lists", "CloneListAsync",
                Change<CustomListPage>(p => p.Detail = p.Detail! with { OwnerUserId = AnswerDesk.Viewer + 1 })),
            page<SeriesCreateEditPage>("SeriesId", "Save Changes", "UpdateSeriesAsync", change("#series-name"), change("#series-description")),
            page<SeriesCreateEditPage>("SeriesId", "Remove", "RemoveStoryAsync"),
            page<SeriesCreateEditPage>("SeriesId", "↓", "SwapStoriesAsync"),
            page<SeriesCreateEditPage>("SeriesId", "Add", "AddStoryAsync", pickAStory),
            new(typeof(SeriesCreateEditPage), id("SeriesId", null), id("SeriesId", LatePressTests.Shown), "Create Series", "CreateSeriesAsync", change("#series-name")),
            page<GroupCreateEditPage>("GroupId", "Save Changes", "UpdateGroupAsync", change("#group-name"), change("#group-description")),
            new(typeof(GroupCreateEditPage), id("GroupId", null), id("GroupId", LatePressTests.Shown), "Create Group", "CreateGroupAsync",
                change("#group-name"), cut => cut.Find($"#audience-{GroupAudienceType.Mature}").Change("on")),
            new(typeof(GroupCreateEditPage), id("GroupId", LatePressTests.Left), id("GroupId", null), "Save Changes", "UpdateGroupAsync", change("#group-name")),
            new(typeof(ProfilePage), selections(LatePressTests.Left), selections(LatePressTests.Shown), "Add to my filters", "CopyPublicSelectionAsync"),
        ];
    }

    // The next page's read is on its way as the press comes, or has been answered.
    [Theory]
    [MemberData(nameof(Lates), DisableDiscoveryEnumeration = true)]
    public async Task APressThatComesOnceThePageHasMovedOn_IsCarriedOutOnWhatItWasFor_AndChangesNothingThere(Late late)
    {
        AnswerDesk newDesk()
        {
            AnswerDesk desk = new();
            if (late.Given is { } given) desk.Answers[given.Method] = given.Answer;
            return desk;
        }
        string sent(AnswerDesk desk) => string.Join('\n', desk.Calls.Where(c => c.StartsWith($"{late.Write}(")))
            + JsonSerializer.Serialize(desk.Arguments.Where(a => a?.GetType().Name.EndsWith("Dto") is true));

        await using AnswerDesk undisturbed = newDesk();
        string direct = AnswerDesk.Shows(await OpenAsync(undisturbed, late.Page, late.Shown));
        await using AnswerDesk inTime = newDesk();
        IRenderedComponent<DynamicComponent> stayed = await OpenAsync(inTime, late.Page, late.Left, late.Before);
        Button(stayed, late.Button).Click();
        await inTime.SettleAsync();
        inTime.Calls.Should().ContainSingle(c => c.StartsWith($"{late.Write}("));

        foreach (bool read in new[] { false, true })
            foreach (Exception? refusal in new Exception?[] { null, new KeyNotFoundException(), new InvalidOperationException("A fault.") })
            {
                await using AnswerDesk desk = newDesk();
                IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, late.Page, late.Left, late.Before);
                Func<Task> press = Button(cut, late.Button).AsDrawn();
                AnswerDesk.Move(cut, late.Shown);
                if (read) await desk.SettleAsync();
                if (refusal is not null) desk.RefuseNext(late.Write, refusal);

                await PressAsync(desk, press);

                sent(desk).Should().Be(sent(inTime), "it is what the button was drawn for");
                AnswerDesk.Shows(cut).Should().Be(direct);
                desk.Navigation.History.Should().BeEmpty();
                if (refusal is not null)
                    desk.Log.Entries.Should().Contain(e => ReferenceEquals(e.Exception, refusal), "no one is shown it, so the log is its only trace");
            }
    }

    // A second press on the button that is still in the browser would make another.
    [Theory]
    [InlineData(typeof(SeriesCreateEditPage), "SeriesId", "#series-name", "Create Series", "CreateSeriesAsync")]
    [InlineData(typeof(GroupCreateEditPage), "GroupId", "#group-name", "Create Group", "CreateGroupAsync")]
    public async Task ACreatePressedTwice_OnceThePageHasMovedOn_MakesOne(Type page, string id, string name, string button, string write)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, page, new() { [id] = null }, c => c.Find(name).Change(Typed));
        Func<Task> press = Button(cut, button).AsDrawn();
        AnswerDesk.Move(cut, new Route { [id] = Shown });
        await PressAsync(desk, press);

        await PressAsync(desk, press);

        desk.Calls.Should().ContainSingle(c => c.StartsWith($"{write}("));
    }

    [Theory]
    [InlineData(typeof(CustomListPage), "ListId", "Rename")]
    [InlineData(typeof(CustomListPage), "ListId", "Delete")]
    [InlineData(typeof(ModUsersPage), "UserId", "Warn")]
    [InlineData(typeof(ModUsersPage), "UserId", "Suspend")]
    [InlineData(typeof(ModUsersPage), "UserId", "Ban")]
    [InlineData(typeof(ModUsersPage), "UserId", "Restore auto-approve")]
    public async Task APressThatOnlyOpensSomething_OpensNothingOnThePageOpenedSince(Type page, string id, string button)
    {
        await using AnswerDesk undisturbed = new();
        string direct = AnswerDesk.Shows(await OpenAsync(undisturbed, page, new() { [id] = Shown }));

        foreach (bool read in new[] { false, true })
        {
            await using AnswerDesk desk = new();
            IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, page, new() { [id] = Left });
            Func<Task> press = Button(cut, button).AsDrawn();
            AnswerDesk.Move(cut, new Route { [id] = Shown });
            if (read) await desk.SettleAsync();

            await PressAsync(desk, press);

            AnswerDesk.Shows(cut).Should().Be(direct);
        }
    }

    // It would ask first, on a page that is gone.
    [Fact]
    public async Task TheOnlyAdminsLeave_OnceThePageHasMovedOn_IsRefusedWithAWord()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, typeof(GroupPage), new() { ["GroupId"] = Left },
            Change<GroupPage>(p => p.Group = p.Group! with { AdminCount = 1 }));
        string group = cut.FindComponent<GroupPage>().Instance.Group!.GroupName;
        Func<Task> press = Button(cut, "Leave").AsDrawn();
        AnswerDesk.Move(cut, new Route { ["GroupId"] = Shown });
        await desk.SettleAsync();

        await PressAsync(desk, press);

        desk.Calls.Should().NotContain(c => c.StartsWith("LeaveAsync("));
        cut.Find("[role=dialog] [role=alert]").TextContent.Should().Contain($"You have not left \"{group}\"");
    }

    [Fact]
    public async Task AnAdminsLeave_OnceTheOtherAdminHasLeft_AsksFirst()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, typeof(GroupPage), new() { ["GroupId"] = Shown },
            Change<GroupPage>(p => p.Group = p.Group! with { AdminCount = 2 }));
        Func<Task> press = Button(cut, "Leave").AsDrawn();
        Change<GroupPage>(p => p.Group = p.Group! with { AdminCount = 1 })(cut);

        await PressAsync(desk, press);

        desk.Calls.Should().NotContain(c => c.StartsWith("LeaveAsync("));
        Button(cut, "Leave group").Should().NotBeNull();
    }

    [Fact]
    public async Task ASpoilersReveal_OnceThePageHasMovedOn_UncoversNoOtherPost()
    {
        await using AnswerDesk desk = new();
        desk.Answers["GetByIdAsync"] = APost(Left);
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, typeof(BlogPostPage), new() { ["BlogPostId"] = Left });
        Func<Task> press = cut.Find("[aria-label='Reveal spoiler']").AsDrawn();
        desk.Answers["GetByIdAsync"] = APost(Shown);
        AnswerDesk.Move(cut, new Route { ["BlogPostId"] = Shown });
        await desk.SettleAsync();

        await PressAsync(desk, press);

        cut.FindAll("[aria-label='Reveal spoiler']").Should().ContainSingle();
    }

    private static BlogPostDto APost(int id) => new(id, 9, "Author", $"Post {id}", "<p>Text</p>", Rating.E, HasSpoilers: true, null, null,
        new(2026, 1, 1), new(2026, 1, 1), 0, false, true, BlogPostKind.Profile, false);

    [Theory]
    [InlineData(typeof(BlogPostPage), "Report post", ReportedEntityType.BlogPost)]
    [InlineData(typeof(ProfilePage), "Report user", ReportedEntityType.User)]
    [InlineData(typeof(StoryPage), "Report story", ReportedEntityType.Story)]
    [InlineData(typeof(ChapterReadingPage), "Report story", ReportedEntityType.Story)]
    public async Task AReport_OnceThePageHasMovedOn_IsAboutWhatItsButtonWasFor(Type page, string button, ReportedEntityType type)
    {
        await using AnswerDesk desk = new();
        Route route(int id)
        {
            if (page == typeof(BlogPostPage)) desk.Answers["GetByIdAsync"] = APost(id);
            if (page == typeof(StoryPage)) desk.Answers["GetStoryByIdAsync"] = new StoryDetailsDTO { StoryId = id, AuthorId = 9 };
            if (page == typeof(ChapterReadingPage))
                desk.Answers["GetChapterForReadingAsync"] = new ChapterReadingDto(id * 10, id, 1, "Title", "<p>Text</p>", null, null, 1, Rating.E, 9, "Author",
                    0, null, new(2026, 1, 1), true, null, null, Rating.E);
            return page == typeof(BlogPostPage) ? new() { ["BlogPostId"] = id }
                : page == typeof(ProfilePage) ? new() { ["UserId"] = id, ["Tab"] = "lists" }
                : page == typeof(StoryPage) ? new() { ["StoryId"] = id }
                : new() { ["StoryId"] = id, ["ChapterNumber"] = 1, ["VersionOrder"] = null };
        }
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, page, route(Left));
        Func<Task> press = Button(cut, button).AsDrawn();
        AnswerDesk.Move(cut, route(Shown));
        await desk.SettleAsync();

        await PressAsync(desk, press);

        SubmitReportRequest report = Submitted(desk, cut);
        (report.EntityType, report.EntityId).Should().Be((type, (long)Left));
    }

    // Fills in the report dialog that is open, and sends it.
    private static SubmitReportRequest Submitted(AnswerDesk desk, IRenderedComponent<DynamicComponent> cut)
    {
        cut.Find("#report-reason").Change(cut.FindAll("#report-reason option")[1].GetAttribute("value"));
        Button(cut, "Submit Report").Click();
        return desk.Arguments.OfType<SubmitReportRequest>().Single();
    }

    // ── The list has moved under the row that was pressed ───────────────────────────

    // The second row has taken the place of the first, which stands behind it or is gone.
    private static T[] Moved<T>(IReadOnlyList<T> rows, bool gone) => gone ? [rows[1]] : [rows[1], rows[0]];

    private static Func<Task> FirstRowsButton<T>(IRenderedComponent<DynamicComponent> cut) where T : IComponent => cut.FindComponent<T>().Find("button").AsDrawn();

    [Theory]
    [InlineData(typeof(ProfilePage), false)]
    [InlineData(typeof(ProfilePage), true)]
    [InlineData(typeof(GroupPage), false)]
    [InlineData(typeof(GroupPage), true)]
    public async Task APostsReport_OnceItsListHasMoved_IsAboutThatPostOrNone(Type page, bool gone)
    {
        await using AnswerDesk desk = new();
        bool isProfile = page == typeof(ProfilePage);
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, page, isProfile ? new() { ["UserId"] = 7, ["Tab"] = "blog" } : new() { ["GroupId"] = 7 });
        int first = cut.FindComponent<BlogPostCard>().Instance.Post.BlogPostId;
        Func<Task> press = FirstRowsButton<BlogPostCard>(cut);
        if (isProfile) Change<ProfilePage>(p => p.BlogPosts = Moved(p.BlogPosts!, gone))(cut);
        else Change<GroupPage>(p => p.BlogPosts = Moved(p.BlogPosts!, gone))(cut);

        await PressAsync(desk, press);

        if (gone) cut.FindAll("[role=dialog]").Should().BeEmpty();
        else Submitted(desk, cut).EntityId.Should().Be(first);
    }

    // The new message is the other one's, or the viewer's own, which has no Report.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMessagesReport_OnceTheThreadHasANewOne_IsAboutThatMessage(bool isOwn)
    {
        await using AnswerDesk desk = new();
        static MessageDto message(long id, bool isOwn) => new(id, 7, 9, "Someone", "/img/default-avatar.svg", "<p>Text</p>", new(2026, 1, 1), isOwn);
        List<long> reported = [];
        Route thread(params MessageDto[] shown) => new()
        {
            ["Thread"] = new ConversationThreadDto(7, "A subject", null, shown, shown.Length, false),
            ["OnReportMessage"] = EventCallback.Factory.Create<long>(this, reported.Add),
        };
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, typeof(MessageThread), thread(message(51, false)));
        Func<Task> press = FirstRowsButton<MessageItem>(cut);
        AnswerDesk.Move(cut, thread(message(52, isOwn), message(51, false)));

        await PressAsync(desk, press);

        reported.Should().Equal(51);
    }

    [Theory]
    [InlineData(typeof(NotificationBellInner), false)]
    [InlineData(typeof(NotificationBellInner), true)]
    [InlineData(typeof(NotificationsPage), false)]
    [InlineData(typeof(NotificationsPage), true)]
    public async Task ANotificationsPress_OnceItsListHasMoved_OpensThatOneOrNone(Type component, bool gone)
    {
        await using AnswerDesk desk = new();
        bool isBell = component == typeof(NotificationBellInner);
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, component, [], isBell ? [Click("[aria-label$='notifications']")] : []);
        NotificationDto[] shown = [.. cut.FindComponents<NotificationItem>().Select(n => n.Instance.Notification)];
        Func<Task> press = FirstRowsButton<NotificationItem>(cut);
        if (isBell)
        {
            desk.Answers["GetNotificationsAsync"] = Moved(shown, gone);
            desk.Navigation.NavigateTo("/elsewhere"); // each page opened reads the bell anew
            await desk.SettleAsync();
        }
        else Change<NotificationsPage>(p => p.Feed = p.Feed! with { Items = Moved(shown, gone) })(cut);
        cut.FindComponent<NotificationItem>().Instance.Notification.Should().Be(shown[1]);

        await PressAsync(desk, press);

        desk.Calls.Where(c => c.StartsWith("MarkAsReadAsync(")).Should().Equal(gone ? [] : [$"MarkAsReadAsync({shown[0].NotificationId})"]);
    }

    // ── Another panel of the same page has been opened ──────────────────────────────

    private static NoticeDialog? Notice(IRenderedComponent<IComponent> cut) =>
        cut.FindComponents<NoticeDialog>().FirstOrDefault(n => n.FindAll("[role=dialog]").Count > 0)?.Instance;

    /// <summary>Opens the first report's panel, types in it, and opens the second's as the browser still shows the first.</summary>
    private static async Task<(IRenderedComponent<DynamicComponent> Cut, Func<Task> Press, ReportQueueItemDto First)> ActOnTwoAsync(
        AnswerDesk desk, string button, string? notes = Typed)
    {
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, typeof(ModReportsPage), null,
            Change<ModReportsPage>(p => p.Reports = [.. p.Reports!.Select(r => r with { EntityType = ReportedEntityType.Story })]), Press("Act"));
        if (notes is not null) cut.Find("#action-notes").Change(notes);
        Func<Task> press = Button(cut, button).AsDrawn();
        PressNth("Act", 1)(cut);
        return (cut, press, cut.FindComponent<ModReportsPage>().Instance.Reports![0]);
    }

    [Theory]
    [InlineData("No action", "ResolveNoActionAsync")]
    [InlineData("Hide content", "ResolveWithRemovalAsync")]
    public async Task AReportsAction_PressedAsAnothersPanelOpens_ResolvesItsOwn_WithItsNotes(string button, string write)
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, Func<Task> press, ReportQueueItemDto first) = await ActOnTwoAsync(desk, button);
        string second = cut.Find("h2").TextContent;

        await PressAsync(desk, press);
        await PressAsync(desk, press); // answered, it is resolved

        desk.Calls.Should().ContainSingle(c => c.StartsWith($"{write}(")).Which.Should().StartWith($"{write}({first.ReportId}, {Typed}");
        cut.Find("h2").TextContent.Should().Be(second, "the other one's panel stays");
        cut.Find("#action-notes").GetAttribute("value").Should().BeNullOrEmpty();
        Notice(cut).Should().BeNull();
    }

    [Theory]
    [InlineData("No action", Typed, true)]
    [InlineData("Hide content", Typed, true)]
    [InlineData("Hide content", null, false)]
    public async Task AReportsRefusedAction_PressedAsAnothersPanelOpens_IsToldInANotice(string button, string? notes, bool sent)
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, Func<Task> press, ReportQueueItemDto first) = await ActOnTwoAsync(desk, button, notes);
        desk.RefuseNext(button == "No action" ? "ResolveNoActionAsync" : "ResolveWithRemovalAsync", new ModerationValidationException(["Refused."]));

        await PressAsync(desk, press);

        IElement notice = cut.Find("[role=dialog]");
        notice.TextContent.Should().Contain($"Your action on the report of \"{first.TargetLabel}\" was not taken. {(sent ? "Refused." : "A removal reason is required.")}");
        notice.QuerySelectorAll("[data-only-here]").Select(t => t.TextContent).Should().Equal(sent ? [Typed] : []);
        cut.Find("#action-notes").ParentElement!.ParentElement!.ParentElement!.QuerySelectorAll("[role=alert]").Should().BeEmpty("it is not that report's");
    }

    [Fact]
    public async Task AReportsWarn_PressedAsAnothersPanelOpens_OpensItsOwn()
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, Func<Task> press, ReportQueueItemDto first) = await ActOnTwoAsync(desk, "Warn user");

        await PressAsync(desk, press);
        cut.FindComponent<AccountActionPanel>().Instance.TargetLabel.Should().Be(first.TargetLabel);
        Raise<AccountActionPanel>(p => p.OnConfirm.InvokeAsync(new("A reason", null)))(cut);
        await desk.SettleAsync();

        desk.Calls.Should().ContainSingle(c => c.StartsWith("ApplyAccountActionAsync(")).Which.Should().StartWith($"ApplyAccountActionAsync({first.ReportId}, ");
    }

    [Fact]
    public async Task AReportsCancel_PressedAsAnothersPanelOpens_LeavesThatOneOpen()
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, Func<Task> press, _) = await ActOnTwoAsync(desk, "Cancel");

        await PressAsync(desk, press);

        cut.FindAll("#action-notes").Should().ContainSingle();
    }

    [Fact]
    public async Task AReportsAction_PressedOnceItsPanelWasCancelled_SendsNothing()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, typeof(ModReportsPage), null, Press("Act"));
        Func<Task> press = Button(cut, "No action").AsDrawn();
        Press("Cancel")(cut);

        await PressAsync(desk, press);

        desk.Calls.Should().NotContain(c => c.StartsWith("ResolveNoActionAsync("));
    }

    private static async Task<(IRenderedComponent<DynamicComponent> Cut, Func<Task> Press, GroupFolderDto First)> RenameTwoAsync(AnswerDesk desk, string button)
    {
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, typeof(GroupFolderManagementPage), new() { ["GroupId"] = Shown }, Press("Rename"));
        cut.Find("[aria-label^='Rename ']").Input(Typed);
        Func<Task> press = Button(cut, button).AsDrawn();
        Press("Rename")(cut); // the first folder's own has given way to its box
        return (cut, press, cut.FindComponent<GroupFolderManagementPage>().Instance.Group!.FolderTree[0]);
    }

    private const string FolderGone = "That folder no longer exists.";

    [Theory]
    [InlineData(null)]
    [InlineData("Refused.")]
    [InlineData(FolderGone)]
    public async Task AFoldersNewName_SavedAsAnothersBoxOpens_IsStoredOnItsOwn(string? refusal)
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, Func<Task> press, GroupFolderDto first) = await RenameTwoAsync(desk, "Save");
        string box() => cut.FindAll("[aria-label^='Rename ']").Single(e => e.LocalName == "input").GetAttribute("value")!;
        string second = box();
        if (refusal is not null) desk.RefuseNext("RenameFolderAsync", refusal == FolderGone ? new KeyNotFoundException() : new GroupValidationException([refusal]));

        await PressAsync(desk, press);

        desk.Calls.Should().ContainSingle(c => c.StartsWith("RenameFolderAsync(")).Which.Should().Be($"RenameFolderAsync({first.GroupFolderId}, {Typed})");
        box().Should().Be(second, "it is still to be saved").And.NotBe(first.Name);
        cut.FindAll("[role=alert]").Select(a => a.TextContent.Trim()).Should().Equal(
            refusal is not null ? [$"The new name of \"{first.Name}\" was not saved. {refusal}"] : []);
        cut.FindAll("[role=dialog] [data-only-here]").Select(t => t.TextContent).Should().Equal(refusal is not null ? [Typed] : []);
    }

    [Fact]
    public async Task AFoldersCancel_PressedAsAnothersBoxOpens_LeavesThatOneOpen()
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, Func<Task> press, _) = await RenameTwoAsync(desk, "Cancel");

        await PressAsync(desk, press);

        cut.FindAll("input[aria-label^='Rename ']").Should().ContainSingle();
    }

    /// <param name="One">Opens the panel whose Cancel is pressed.</param>
    /// <param name="Next">Opens the one that is open by then.</param>
    public sealed record Panel(Type Component, Route Parameters, Act One, Act Next, params Act[] Before)
    {
        public string Cancel { get; init; } = "Cancel";
        public override string ToString() => Component.Name;
    }

    public static TheoryData<Panel> Panels()
    {
        Act revise(int nth) => RaiseNth<RecommendationCard>(nth, c => c.OnRequestRevision.InvokeAsync(c.Rec));
        Func<Task> suspend = null!; // its button gives way to the first panel
        return
        [
            new(typeof(ModSubmissionsPage), [], Press("Reject"), PressNth("Reject", 1)),
            new(typeof(RecommendationSection), AcceptedActionReloadTests.AuthorsRecs, revise(0), revise(1),
                AcceptedActionReloadTests.Cards(RecommendationStatusEnum.Approved)),
            new(typeof(ModUsersPage), new() { ["UserId"] = Shown }, Press("Warn"), Press("Suspend")),
            new(typeof(ModReportsPage), [], cut => { suspend = Button(cut, "Suspend user").AsDrawn(); Press("Warn user")(cut); }, _ => suspend(), Press("Act")),
            new(typeof(SavedTagSelectionLoadFlyout), [], cut => OfSelection("Rename / edit note")(cut, 0), cut => OfSelection("Rename / edit note")(cut, 1),
                Press("Load saved")),
            new(typeof(DeepDiveTab), new() { ["RootUser"] = new UserCardDto(Shown, "Root", null, null, []), ["CurrentUserId"] = AnswerDesk.Viewer }, Node(0), Node(1))
                { Cancel = "✕" },
        ];
    }

    [Theory]
    [MemberData(nameof(Panels), DisableDiscoveryEnumeration = true)]
    public async Task ACancel_PressedAsAnotherPanelOpens_LeavesThatOneOpen(Panel panel)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, panel.Component, panel.Parameters, [.. panel.Before, panel.One]);
        string one = AnswerDesk.Shows(cut);
        Func<Task> press = Button(cut, panel.Cancel).AsDrawn();
        panel.Next(cut);
        await desk.SettleAsync();
        string next = typed();
        next.Should().NotBe(one);

        await PressAsync(desk, press);

        typed().Should().Be(next);

        // A row's own panel, closed by another's Cancel, goes from the page only once it is drawn again.
        string typed()
        {
            foreach (IElement box in cut.FindAll("textarea"))
                if (box.HasAttribute("blazor:oninput")) box.Input(Typed);
                else box.Change(Typed);
            return AnswerDesk.Shows(cut);
        }
    }

    [Theory]
    [InlineData(typeof(GroupFolderManagementPage), "GroupId", "[aria-label^='Rename ']", "RenameFolderAsync")]
    [InlineData(typeof(CustomListPage), "ListId", "[aria-label='List name']", "RenameListAsync")]
    public async Task ANewName_SavedOnceItsBoxWasCancelled_IsNotStored(Type page, string id, string name, string write)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, page, new() { [id] = Shown }, Press("Rename"));
        cut.Find(name).Input(Typed);
        Func<Task> press = Button(cut, "Save").AsDrawn();
        Press("Cancel")(cut);

        await PressAsync(desk, press);

        desk.Calls.Should().NotContain(c => c.StartsWith($"{write}("));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ANamesLink_PressedOnceItsPanelHasGone_IsMadeUnlessItWasCancelled(bool cancelled, bool another)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, typeof(FanonAxisPage), new() { ["AxisSlug"] = "characters" },
            Change<FanonAxisPage>(p => p.Groups = [.. p.Groups!.Select(g => g with { LinkedTargetTag = null })]), Press("Link to tag…"));
        List<FanonGroupDto> groups = cut.FindComponent<FanonAxisPage>().Instance.Groups!;
        FanonGroupDto first = groups[0];
        desk.Answers["GetGroupsAsync"] = groups;
        Raise<CanalaveTypeahead<TagChipDto>>(t => t.OnSelected.InvokeAsync(new() { TagId = 42, TagName = "Picked" }))(cut);
        Func<Task> press = Button(cut, "Link to “Picked” and notify").AsDrawn();
        if (cancelled) Press("Cancel")(cut);
        if (another) Press("Link to tag…")(cut);

        await PressAsync(desk, press);

        desk.Arguments.OfType<FanonLinkCreateDto>().Should().Equal(cancelled ? [] : [new(first.Name, first.BaseTag.TagId, 42)]);
        cut.FindAll("[placeholder='New tag name']").Should().HaveCount(another ? 1 : 0, "the other panel stays");
    }

    // ── A question about one thing has given way to the same question about another ─

    /// <param name="Ask">Opens the question about the first of two, or the second.</param>
    public sealed record Question(Type Component, Route Parameters, Action<IRenderedComponent<DynamicComponent>, int> Ask, string Answer, string Write)
    {
        public Act? Before { get; init; }
        public override string ToString() => $"{Component.Name} {Write}";
    }

    public static TheoryData<Question> Questions()
    {
        Route story = new() { ["StoryId"] = 7 };
        Action<IRenderedComponent<DynamicComponent>, int> nth(string button) => (cut, i) => Button(cut, button, i).Click();
        Action<IRenderedComponent<DynamicComponent>, int> raise<T>(Func<T, Task> callback) where T : IComponent => (cut, i) => RaiseNth(i, callback)(cut);

        return
        [
            new(typeof(GroupFolderManagementPage), new() { ["GroupId"] = 7 }, nth("Delete"), "Delete folder", "DeleteFolderAsync"),
            new(typeof(GroupPage), new() { ["GroupId"] = 7 }, nth("Remove from group"), "Remove", "RemoveStoryAsync")
            {
                Before = Change<GroupPage>(p => p.Stories = [.. p.Stories!.Select((s, i) => s with { StoryId = p.Group!.Stories[i].StoryId })]),
            },
            new(typeof(CommentSection), new() { ["GroupId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer },
                raise<CommentItem>(c => c.OnDelete.InvokeAsync(c.Comment)), "Delete", "DeleteCommentAsync"),
            new(typeof(RecommendationSection), AcceptedActionReloadTests.AuthorsRecs,
                raise<RecommendationCard>(c => c.OnRemove.InvokeAsync(c.Rec)), "Remove", "RemoveAsync")
                { Before = AcceptedActionReloadTests.Cards(RecommendationStatusEnum.Approved) },
            new(typeof(ChapterManagerPanel), story, nth("Delete"), "Delete", "DeleteChapterAsync"),
            new(typeof(StoryArcManagerPanel), story, nth("Delete"), "Delete", "DeleteArcAsync"),
            new(typeof(MyListsPage), [], nth("Delete"), "Delete", "DeleteListAsync"),
            new(typeof(TagDirectoryPage), [], raise<TagDirectorySection>(s => s.OnDeleteTag.InvokeAsync(s.Group.Nodes[0].Tag)), "Delete", "DeleteTagAsync"),
            new(typeof(SavedTagSelectionLoadFlyout), [], OfSelection("Delete"), "Delete", "DeleteAsync") { Before = Press("Load saved") },
            new(typeof(SavedTagSelectionLoadFlyout), [], OfSelection(Overwrite), "Overwrite", "UpdateAsync") { Before = Press("Load saved") },
        ];
    }

    private const string Overwrite = "Overwrite tags with current";

    // Presses the action in a saved tag selection's menu.
    private static Action<IRenderedComponent<DynamicComponent>, int> OfSelection(string action) => (cut, i) =>
    {
        cut.FindAll("[aria-label='More actions']")[i].Click();
        Press(action)(cut);
    };

    [Theory]
    [MemberData(nameof(Questions), DisableDiscoveryEnumeration = true)]
    public async Task AYesToTheQuestionAboutOneThing_IsNoneToTheNextOnes(Question question)
    {
        await using AnswerDesk undisturbed = new();
        IRenderedComponent<DynamicComponent> direct = await OpenAsync(undisturbed, question.Component, question.Parameters);
        question.Before?.Invoke(direct);
        await undisturbed.SettleAsync();
        int dialogs = direct.FindAll("[role=dialog]").Count; // the saved tag selections stand in one of their own
        question.Ask(direct, 1);
        await AnswerAsync(undisturbed, direct);

        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, question.Component, question.Parameters);
        question.Before?.Invoke(cut);
        await desk.SettleAsync();
        question.Ask(cut, 0);
        Func<Task> press = AnswerButton(cut).AsDrawn();
        question.Ask(cut, 1);

        await PressAsync(desk, press);
        desk.Calls.Should().NotContain(c => c.StartsWith($"{question.Write}("));

        await AnswerAsync(desk, cut);
        Sent(desk).Should().Equal(Sent(undisturbed), "the question left is about the second one");
        cut.FindAll("[role=dialog]").Should().HaveCount(dialogs);

        IElement AnswerButton(IRenderedComponent<DynamicComponent> of) =>
            of.FindAll("[role=dialog] button").Single(b => b.TextContent.Trim() == question.Answer);
        async Task AnswerAsync(AnswerDesk at, IRenderedComponent<DynamicComponent> of)
        {
            AnswerButton(of).Click();
            await at.SettleAsync();
        }
        string[] Sent(AnswerDesk at) => [.. at.Calls.Where(c => c.StartsWith($"{question.Write}("))];
    }

    [Theory]
    [InlineData("read", "unread")]
    [InlineData("unread", "read")]
    public async Task AYesToMarkingAllChaptersOneWay_IsNoneToTheOther(string asked, string since)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, typeof(ChapterList), Chapters, Press($"Mark all {asked}"));
        Func<Task> press = Button(cut, $"Mark {asked}").AsDrawn();
        Press($"Mark all {since}")(cut);

        await PressAsync(desk, press);

        desk.Calls.Should().NotContain(c => c.StartsWith("SetAllChaptersReadAsync("));
        cut.Find("[role=dialog]").TextContent.Should().Contain($"Mark all {since}?", "it is still to be answered");
    }

    private static IRenderedComponent<ConfirmDialog> Asked(IRenderedComponent<DynamicComponent> cut) =>
        cut.FindComponents<ConfirmDialog>().Single(d => d.Instance.IsOpen);

    // Two presses in one menu before the browser has taken it away: a key that both had would take the page down, or hand
    // the one's place to the other.
    [Fact]
    public async Task TheTwoQuestionsAboutOneSelection_AreNotTakenForEachOther()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, typeof(SavedTagSelectionLoadFlyout), [], Press("Load saved"));
        cut.Find("[aria-label='More actions']").Click();
        Func<Task> overwrite = Button(cut, Overwrite).AsDrawn();
        Press("Delete")(cut);
        await PressAsync(desk, overwrite);

        Press("Overwrite")(cut);
        await desk.SettleAsync();

        desk.Calls.Should().ContainSingle(c => c.StartsWith("UpdateAsync("));
        desk.Calls.Should().NotContain(c => c.StartsWith("DeleteAsync("));
        Asked(cut).Instance.Title.Should().StartWith("Delete", "it is still to be answered");
    }

    [Theory]
    [InlineData("Delete", "DeleteAsync", 0)]
    [InlineData("Delete", "DeleteAsync", 1)]
    [InlineData(Overwrite, "UpdateAsync", 0)]
    [InlineData(Overwrite, "UpdateAsync", 1)]
    public async Task AYesAnsweredOnceItsFlyoutWasClosed_LeavesTheQuestionAskedSinceOpen(string action, string write, int about)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, typeof(SavedTagSelectionLoadFlyout), [], Press("Load saved"));
        OfSelection(action)(cut, 0);
        desk.HoldNext(write);
        Asked(cut).FindAll("button").Last().Click();
        Press("Close")(cut);
        Press("Load saved")(cut);
        await desk.SettleAsync();
        OfSelection(action)(cut, about);
        string question = AnswerDesk.Shows(Asked(cut));

        await desk.ReleaseAsync();

        AnswerDesk.Shows(Asked(cut)).Should().Be(question);
    }

    // It is asked once the vouch has turned out to have a note, and a second one only once the first was closed.
    [Fact]
    public async Task AYesToTheQuestionAboutOneVouch_IsNoneToTheNextOnes()
    {
        await using AnswerDesk desk = new();
        desk.Answers["RemoveVouchAsync"] = false;
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, typeof(ProfilePage), new() { ["UserId"] = AnswerDesk.Viewer, ["Tab"] = "lists" });
        IReadOnlyList<VouchDisplayDto> vouches = cut.FindComponent<ProfileBanner>().Instance.Header.OutgoingVouches;
        async Task askAsync(int nth)
        {
            Raise<ProfileBanner>(b => b.OnRemoveVouch.InvokeAsync(vouches[nth].User.UserId))(cut);
            await desk.SettleAsync();
        }
        await askAsync(0);
        Func<Task> press = Button(cut, "Remove vouch").AsDrawn();
        Press("Cancel")(cut);
        await askAsync(1);

        await PressAsync(desk, press);

        desk.Calls.Should().NotContain(c => c.StartsWith("RemoveVouchAsync(") && c.EndsWith("True)"));
        cut.Find("[role=dialog]").TextContent.Should().Contain(vouches[1].User.Username, "it is still to be answered");
    }

    // Its Save hands the form's own fields on, and is dropped with it.
    [Fact]
    public async Task ATagsForm_IsNotTheNextTags()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, typeof(TagDirectoryPage));
        Act edit(int nth) => RaiseNth<TagDirectorySection>(nth, s => s.OnEditTag.InvokeAsync(s.Group.Nodes[0].Tag));
        edit(0)(cut);
        TagEditorForm first = cut.FindComponent<TagEditorForm>().Instance;

        edit(1)(cut);

        cut.FindComponent<TagEditorForm>().Instance.Should().NotBeSameAs(first);
    }
}
