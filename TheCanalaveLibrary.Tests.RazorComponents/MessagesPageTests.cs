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
/// Render tests for <see cref="MessagesPage"/> (WU-MsgArchive, 2026-07-26) —
/// the first page-level coverage for the messaging cluster. Pins the Inbox|Archived tab split,
/// the on-demand archived fetch, the thread-header archive round trip, and the reply composer
/// emptying after a sent reply but not a refused one (WU-UserDeletion browser pass, 2026-10-13).
/// Semantic output and service-call correctness only — no CSS class assertions
/// (testing.md §"What belongs in RazorComponents").
/// <para>
/// <b>JS interop note:</b> the thread pane renders MessageComposer → EditorView (Quill.js), so
/// JSInterop.Mode is Loose, matching CommentSectionTests / BlogPostPageTests.
/// </para>
/// <b>Tier:</b> RazorComponents (bUnit, no host or DB).
/// </summary>
public class MessagesPageTests : BunitContext
{
    private readonly FakeMessagingWriteService _fakeService = new();
    private readonly FakeReportSubmissionService _reports = new();

    public MessagesPageTests()
    {
        Services.AddScoped<IMessagingWriteService>(_ => _fakeService);
        // The page hosts a ReportDialog for message reports.
        Services.AddScoped<IReportSubmissionService>(_ => _reports);
        JSInterop.Mode = JSRuntimeMode.Loose;
        this.AddAuthorization().SetAuthorized("TestUser");
    }

    // The archived flag rides beside the DTO (fake-store shape) — ConversationSummaryDto itself
    // deliberately carries no IsArchived; scope implies it (see the DTO's doc comment).
    private static (ConversationSummaryDto Dto, bool Archived) NewConversation(
        int id, string username, bool isArchived = false, int unreadCount = 0) => (new ConversationSummaryDto(
            ConversationId: id,
            Subject: $"Subject {id}",
            OtherParticipant: new MessagingParticipantDto(
                UserId: id + 100, Username: username, AvatarUrl: "/img/default-avatar.svg"),
            LastMessagePreview: "preview text",
            LastMessageDate: new DateTime(2026, 7, 20, 12, 0, 0, DateTimeKind.Utc),
            UnreadCount: unreadCount), isArchived);

    private static ConversationThreadDto NewThread(int id, bool isArchived) => new(
        ConversationId: id,
        Subject: $"Subject {id}",
        OtherParticipant: new MessagingParticipantDto(
            UserId: id + 100, Username: "Ash", AvatarUrl: "/img/default-avatar.svg"),
        Messages: [],
        TotalMessageCount: 0,
        IsArchived: isArchived);

    // ── Tab split ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Inbox_IsDefaultTab_AndShowsOnlyNonArchivedConversations()
    {
        _fakeService.SetConversations(
            NewConversation(1, "Ash"),
            NewConversation(2, "Misty"),
            NewConversation(3, "Brock", isArchived: true));

        IRenderedComponent<MessagesPage> cut = Render<MessagesPage>();

        cut.Markup.Should().Contain("Ash").And.Contain("Misty");
        cut.Markup.Should().NotContain("Brock",
            "the default Inbox tab must exclude archived conversations");
    }

    [Fact]
    public void InitialLoad_DoesNotFetchArchived()
    {
        _fakeService.SetConversations(NewConversation(1, "Ash"));

        Render<MessagesPage>();

        _fakeService.GetConversationsCalls.Should().NotContain(ConversationScope.Archived,
            "the archived set grows without bound — it must not ride along on every page load");
    }

    [Fact]
    public void ArchivedTab_FetchesOnDemand_AndShowsOnlyArchivedConversations()
    {
        _fakeService.SetConversations(
            NewConversation(1, "Ash"),
            NewConversation(3, "Brock", isArchived: true));

        IRenderedComponent<MessagesPage> cut = Render<MessagesPage>();
        cut.FindButton("Archived").Click();

        _fakeService.GetConversationsCalls.Should().Contain(ConversationScope.Archived,
            "opening the Archived tab is what triggers the archived-scope read");
        cut.Markup.Should().Contain("Brock");
        cut.Markup.Should().NotContain("Ash",
            "the Archived tab must show archived conversations only, not the merged set");
    }

    [Fact]
    public void ARefusedArchivedLoad_ShowsTheRefusalsOwnMessage_WithSignIn()
    {
        // The refusal once left no list, and the list's markup threw on it inside the page boundary.
        _fakeService.SetConversations(NewConversation(1, "Ash"));
        _fakeService.ArchivedListException = new SessionExpiredException();
        IRenderedComponent<MessagesPage> cut = Render<MessagesPage>();

        cut.FindButton("Archived").Click();

        cut.Find("[role='alert']").TextContent.Should().Contain(new SessionExpiredException().Message);
        cut.FindAll("a").Should().Contain(a => a.TextContent.Trim() == "Sign in");
    }

    [Fact]
    public void ArchivedConversationWithUnread_StillRendersUnreadBadge()
    {
        _fakeService.SetConversations(
            NewConversation(3, "Brock", isArchived: true, unreadCount: 2));

        IRenderedComponent<MessagesPage> cut = Render<MessagesPage>();
        cut.FindButton("Archived").Click();

        cut.Markup.Should().Contain("unread messages",
            "archiving mutes the global badge, not the per-conversation count — a reply to an "
            + "archived thread must remain discoverable (layer2-services.md §\"Sticky\")");
    }

    [Fact]
    public void ArchivedTab_WhenEmpty_ShowsArchivedSpecificEmptyCopy()
    {
        _fakeService.SetConversations(NewConversation(1, "Ash"));

        IRenderedComponent<MessagesPage> cut = Render<MessagesPage>();
        cut.FindButton("Archived").Click();

        cut.Markup.Should().Contain("No archived conversations.");
    }

    /// <summary>
    /// Regression: opening an archived thread marks it read server-side, but the sidebar renders
    /// _archivedConversations while the Archived tab is active — so LoadThreadAsync must refresh
    /// that list too, or the just-read thread's unread badge sits stale until a tab toggle.
    /// (Found in post-WU review, 2026-07-26; missed by the original browser pass.)
    /// </summary>
    [Fact]
    public void OpeningArchivedThread_FromArchivedTab_ClearsItsSidebarUnreadBadge()
    {
        _fakeService.SetConversations(
            NewConversation(3, "Brock", isArchived: true, unreadCount: 2));
        _fakeService.SetThread(NewThread(3, isArchived: true));

        IRenderedComponent<MessagesPage> cut = Render<MessagesPage>();
        cut.FindButton("Archived").Click();
        cut.Markup.Should().Contain("unread messages", "precondition: badge visible before opening");

        // Simulate clicking the conversation — same-page navigation delivers a new ConversationId
        // (bUnit v2 re-sets parameters on the same instance via cut.Render, per SeriesCreateEditPageTests).
        cut.Render(p => p.Add(c => c.ConversationId, 3));

        _fakeService.MarkReadCalls.Should().ContainSingle().Which.ConversationId.Should().Be(3);
        cut.Markup.Should().NotContain("unread messages",
            "the archived sidebar list must be refreshed after mark-read, not left stale");
    }

    /// <summary>Only the other party's messages are ever unread, so the newest of theirs is named, whatever ids the
    /// viewer's own have and wherever they stand.</summary>
    /// <param name="shown">The ids, oldest first; the viewer's own are negative.</param>
    [Theory]
    [InlineData(9, 5, 9, -8)]
    [InlineData(9, 5, 9, -12)]
    [InlineData(12, -11, -12)] // the other party's are all on older pages
    public void OpeningAThread_MarksUpToTheOtherPartysNewestMessageShown(long marked, params int[] shown)
    {
        _fakeService.SetConversations(NewConversation(3, "Ash"));
        _fakeService.SetThread(NewThread(3, isArchived: false) with
        {
            Messages = [.. shown.Select(id => new MessageDto(Math.Abs(id), 3, 103, "Ash", "/img/default-avatar.svg", "<p>Hi</p>",
                DateTime.UtcNow, IsOwnMessage: id < 0))],
            TotalMessageCount = shown.Length,
        });

        Render<MessagesPage>(p => p.Add(c => c.ConversationId, 3));

        _fakeService.MarkReadCalls.Should().Equal((3, marked));
    }

    // ── Archive round trip ────────────────────────────────────────────────────────

    [Fact]
    public void ArchiveButton_OnOpenThread_SetsArchivedAndNavigatesAway()
    {
        _fakeService.SetConversations(NewConversation(1, "Ash"));
        _fakeService.SetThread(NewThread(1, isArchived: false));

        IRenderedComponent<MessagesPage> cut = Render<MessagesPage>(p => p
            .Add(c => c.ConversationId, 1));

        cut.FindButton("Archive").Click();

        _fakeService.SetArchivedCalls.Should().ContainSingle()
            .Which.Should().Be((1, true));

        Services.GetRequiredService<NavigationManager>().Uri
            .Should().EndWith("/messages",
                "archiving clears the pane and returns to the conversation-picker state");
    }

    [Fact]
    public void ARefusedArchive_ShowsTheRefusalsOwnMessage_WithSignIn()
    {
        // It used to show fixed text, "Failed to update this conversation", with no Sign in link.
        _fakeService.SetConversations(NewConversation(1, "Ash"));
        _fakeService.SetThread(NewThread(1, isArchived: false));
        _fakeService.SetArchivedException = new SessionExpiredException();
        IRenderedComponent<MessagesPage> cut = Render<MessagesPage>(p => p.Add(c => c.ConversationId, 1));

        cut.FindButton("Archive").Click();

        cut.Find("[role='alert']").TextContent.Should().Contain(new SessionExpiredException().Message);
        cut.FindAll("a").Should().Contain(a => a.TextContent.Trim() == "Sign in");
        Services.GetRequiredService<NavigationManager>().Uri.Should().NotEndWith("/messages", "a refusal stays on the thread");
    }

    // ── A full load's restored list (WU-PrivateMessageEmail browser pass, 2026-10-13) ────────────
    // A full page load restores Conversations from the prerender snapshot, which the archive's return
    // to /messages put back over the list read since: the page showed the archived conversation in the
    // Inbox until a reload, on the circuit and on WASM.

    [Fact]
    public async Task RestoredFirstLoad_RendersTheSnapshot_WithoutFetchingTheInbox()
    {
        _fakeService.SetConversations(NewConversation(1, "Ash"));
        await this.RestoreDeclarativeStateAsync<MessagesPage>(
            ("Conversations", new[] { NewConversation(2, "Misty").Dto }));

        IRenderedComponent<MessagesPage> cut = Render<MessagesPage>();

        cut.Markup.Should().Contain("Misty", "the restored snapshot is what the interactive pass renders");
        _fakeService.GetConversationsCalls.Should().BeEmpty(
            "a restored list is not fetched again — this pins that the restore in these tests is real");
    }

    [Fact]
    public async Task Archive_AfterARestoredFirstLoad_LeavesTheConversationOutOfTheInbox()
    {
        var conversation = NewConversation(1, "Ash");
        _fakeService.SetConversations(conversation);
        _fakeService.SetThread(NewThread(1, isArchived: false));
        await this.RestoreDeclarativeStateAsync<MessagesPage>(("Conversations", new[] { conversation.Dto }));

        IRenderedComponent<MessagesPage> cut = Render<MessagesPage>(p => p
            .Add(c => c.ConversationId, 1));
        cut.FindButton("Archive").Click();

        // The router's parameter set for /messages, which is what the handler's NavigateTo leads to.
        cut.Render(p => p.Add(c => c.ConversationId, (int?)null));

        cut.Markup.Should().Contain("Your inbox is empty.",
            "the archived conversation left the inbox; the restored snapshot must not put it back");
        cut.Markup.Should().NotContain("Ash");
    }

    [Fact]
    public void ArchivedThread_ButtonReadsUnarchive_AndClearsTheFlag()
    {
        _fakeService.SetConversations(NewConversation(1, "Ash", isArchived: true));
        _fakeService.SetThread(NewThread(1, isArchived: true));

        IRenderedComponent<MessagesPage> cut = Render<MessagesPage>(p => p
            .Add(c => c.ConversationId, 1));

        cut.FindButton("Unarchive").Click();

        _fakeService.SetArchivedCalls.Should().ContainSingle()
            .Which.Should().Be((1, false));
    }

    [Fact]
    public void NoThreadSelected_RendersNoArchiveButton()
    {
        _fakeService.SetConversations(NewConversation(1, "Ash"));

        IRenderedComponent<MessagesPage> cut = Render<MessagesPage>();

        cut.FindAll("button").Should().NotContain(b => b.TextContent.Trim() == "Archive",
            "the archive control belongs to an open thread, not the empty pane");
    }

    // ── A reply still in its box ──────────────────────────────────────────────────────
    // An archive or a new message left the conversation with it (2026-12-27).

    private static readonly Route Open = new() { ["ConversationId"] = 7 };

    private static readonly Action<IRenderedComponent<DynamicComponent>> SendNewMessage =
        Raise<ComposeConversationModal>(m => m.OnSubmit.InvokeAsync(("Someone", "A subject", "<p>A message</p>")));

    private static async Task<IRenderedComponent<DynamicComponent>> OpenWithReplyAsync(AnswerDesk desk, string? reply)
    {
        desk.JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult(reply!);
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(MessagesPage), Open);
        await desk.SettleAsync();
        return cut;
    }

    private static string? Notice(IRenderedComponent<DynamicComponent> cut) => cut.FindComponent<MessageThread>().Instance.Notice;

    private static bool BoxIsThere(IRenderedComponent<DynamicComponent> cut) =>
        cut.FindAll("[aria-label='Send Reply']").Count == 1 && cut.FindAll("[inert]").Count == 0;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Archive_WithAReplyTyped_KeepsTheConversationOpen_AndSaysWhatWasDone(bool wasArchived)
    {
        await using AnswerDesk desk = new();
        desk.Answers["GetConversationThreadAsync"] = NewThread(7, wasArchived);
        IRenderedComponent<DynamicComponent> cut = await OpenWithReplyAsync(desk, "<p>Half a reply</p>");
        Func<Task> press = cut.FindButton(wasArchived ? "Unarchive" : "Archive").AsDrawn();

        _ = press();
        await desk.SettleAsync();

        desk.Navigation.History.Should().BeEmpty();
        BoxIsThere(cut).Should().BeTrue();
        Notice(cut).Should().StartWith(wasArchived ? "Moved back to your inbox." : "Archived.")
            .And.Contain("has not been sent");
        cut.FindButton(wasArchived ? "Archive" : "Unarchive").HasAttribute("disabled").Should().BeFalse("it can be put back");

        _ = press(); // as a circuit's browser still shows it
        await desk.SettleAsync();
        desk.Calls.Where(c => c.StartsWith("SetArchivedAsync(")).Should().Equal($"SetArchivedAsync(7, {!wasArchived})");

        cut.Find("[aria-label='Send Reply']").Click();
        await desk.SettleAsync();
        Notice(cut).Should().BeNull("the reply is out");
    }

    [Theory]
    [InlineData("<p>Half a reply</p>", true)]
    [InlineData("<p><br></p>", false)]
    public async Task ANewMessage_OpensItsConversation_UnlessAReplyIsTypedInTheOpenOne(string reply, bool stays)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenWithReplyAsync(desk, reply);
        Press("New")(cut);
        int listReads = desk.Calls.Count(c => c.StartsWith("GetConversationsAsync("));

        SendNewMessage(cut);
        await desk.SettleAsync();

        desk.Calls.Should().ContainSingle(c => c.StartsWith("StartConversationAsync("));
        desk.Navigation.History.Should().HaveCount(stays ? 0 : 1);
        if (!stays) return;
        cut.FindAll("[role=dialog]").Should().BeEmpty("the message is sent");
        BoxIsThere(cut).Should().BeTrue();
        Notice(cut).Should().StartWith("Your message to ").And.Contain("was sent.").And.Contain("has not been sent");
        desk.Calls.Count(c => c.StartsWith("GetConversationsAsync(")).Should().Be(listReads + 1, "the new conversation is in the list");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AnActionAfterWhichTheListCannotBeReadAgain_IsConfirmedOnce(bool newMessage, bool typed)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenWithReplyAsync(desk, typed ? "<p>Half a reply</p>" : null);
        if (newMessage) Press("New")(cut);
        desk.RefuseNext("GetConversationsAsync", new SessionExpiredException());

        (newMessage ? SendNewMessage : Press("Archive"))(cut);
        await desk.SettleAsync();

        IEnumerable<string> alerts = cut.FindAll("[role=alert]").Select(a => a.TextContent.Trim());
        alerts.Should().HaveCount(typed ? 2 : 1).And.ContainSingle(a => a.StartsWith(
            typed ? "The conversation list is out of date." : "Your action went through, but the conversation list is out of date."));
        if (typed) Notice(cut).Should().StartWith(newMessage ? "Your message to " : "Archived.");
    }

    // The dialog stays on the page with an open conversation, and offered the last recipient and subject again.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheNextNewMessage_StartsEmpty(bool sent)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenWithReplyAsync(desk, "<p>Half a reply</p>");
        Press("New")(cut);
        Raise<UserPicker>(p => p.OnUserSelected.InvokeAsync(new UserCardDto(9, "Picked", null, null, [])))(cut);
        cut.Find("#compose-subject").Input("A subject");

        cut.Find($"[role=dialog] [aria-label='{(sent ? "Send" : "Cancel")}']").Click();
        await desk.SettleAsync();
        desk.Calls.Count(c => c.StartsWith("StartConversationAsync(")).Should().Be(sent ? 1 : 0);
        Press("New")(cut);

        cut.FindComponents<UserPicker>().Should().ContainSingle("nobody is picked");
        cut.Find("#compose-subject").GetAttribute("value").Should().BeNullOrEmpty();
    }

    // The dialog sent on a member picked from its list alone, so a name typed in full was refused as nobody (2026-12-29).
    [Theory]
    [InlineData(" Someone ", true, null)]
    [InlineData("Someone", false, "User \"Someone\" not found.")]
    [InlineData(" ", true, "A recipient is required.")]
    public async Task ANewMessage_IsForTheNameTypedAndNotPicked(string typed, bool exists, string? refusal)
    {
        await using AnswerDesk desk = new() { NothingThere = !exists };
        IRenderedComponent<DynamicComponent> cut = await OpenWithReplyAsync(desk, "<p>A message</p>");
        Press("New")(cut);
        cut.Find("[role=dialog] [aria-label='Type a username...']").Input(typed);

        cut.Find("[role=dialog] [aria-label='Send']").Click();
        await desk.SettleAsync();

        desk.Calls.Where(c => c.StartsWith("FindUserByUsernameAsync(")).Should()
            .Equal(string.IsNullOrWhiteSpace(typed) ? [] : ["FindUserByUsernameAsync(Someone)"]);
        desk.Calls.Count(c => c.StartsWith("StartConversationAsync(")).Should().Be(refusal is null ? 1 : 0);
        cut.FindAll("[role=dialog] [role=alert]").Select(a => a.TextContent.Trim()).Should().Equal(refusal is null ? [] : [refusal]);
        if (refusal is not null)
            cut.Find("[role=dialog] [aria-label='Type a username...']").GetAttribute("value").Should().Be(typed, "it is still to be put right");
    }

    [Fact]
    public async Task ABoxTheBrowserDoesNotHandOver_KeepsTheConversationOpen()
    {
        await using AnswerDesk desk = new();
        desk.JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetException(new TimeoutException());
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(MessagesPage), Open);
        await desk.SettleAsync();

        Press("Archive")(cut);
        await desk.SettleAsync();

        desk.Navigation.History.Should().BeEmpty();
        BoxIsThere(cut).Should().BeTrue();
        Notice(cut).Should().StartWith("Archived.");
    }

    // A reply whose Send was pressed first is no text to stay for: a refusal gives it back wherever the member is by then.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Archive_WhileAReplyIsBeingSent_LeavesTheConversation_UnlessTheReplyIsRefusedFirst(bool refusedFirst)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenWithReplyAsync(desk, "<p>A reply</p>");
        desk.HoldNext("SendMessageAsync", new SessionExpiredException());
        cut.Find("[aria-label='Send Reply']").Click();
        await desk.SettleAsync();
        desk.Held.Should().Be("SendMessageAsync");
        if (refusedFirst) await desk.ReleaseAsync();

        Press("Archive")(cut);
        await desk.SettleAsync();
        desk.Navigation.History.Should().HaveCount(refusedFirst ? 0 : 1);
        if (refusedFirst)
        {
            BoxIsThere(cut).Should().BeTrue();
            return;
        }

        await desk.ReleaseAsync(); // before the address has changed
        IRenderedComponent<NoticeDialog> notice = cut.FindComponents<NoticeDialog>().Single(n => n.Instance.Title == "Your reply");
        notice.FindComponent<RichTextView>().Instance.HtmlContent.Should().Be("<p>A reply</p>");
        notice.Markup.Should().Contain("in the reply box again").And.Contain("in this tab").And.Contain("copy it").And.NotContain("kept only here");
    }

    // The box that was there is no longer asked.
    [Fact]
    public async Task ANewMessage_OnceAConversationHasClosed_OpensItsOwn()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenWithReplyAsync(desk, null);
        Press("Archive")(cut);
        await desk.SettleAsync();
        AnswerDesk.Move(cut, new Route());
        await desk.SettleAsync();
        Press("New")(cut);

        SendNewMessage(cut);
        await desk.SettleAsync();

        desk.Navigation.History.Should().HaveCount(2);
    }

    // It was gone once another conversation, a link or a notification was opened (2026-12-27). The browser keeps it, as
    // rich-text-editor.test.mjs holds, under the name it is given here.
    [Fact]
    public void EachConversationsReply_HasABoxOfItsOwn_KeptUnderTheMembersNameAndItsOwn()
    {
        this.AddAuthorization().SignInAs(3);
        _fakeService.SetConversations(NewConversation(7, "Ash"), NewConversation(8, "Brock"));
        _fakeService.SetThread(NewThread(7, isArchived: false));
        IRenderedComponent<MessagesPage> cut = Render<MessagesPage>(p => p.Add(c => c.ConversationId, 7));

        _fakeService.SetThread(NewThread(8, isArchived: false));
        cut.Render(p => p.Add(c => c.ConversationId, 8)); // with no Loading… between the two, as the answers are there at once

        JSInterop.Invocations["canalaveEditor.start"].Select(i => i.Arguments[^1]).Should().Equal("reply:3:7", "reply:3:8");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(null, false)]
    [InlineData(null, true)]
    public async Task TheBrowserIsTold_WhetherAReplyWasSent_AlsoOnceItsConversationWasLeft(bool? sent, bool left)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenWithReplyAsync(desk, "<p>A reply</p>");
        desk.HoldNext("SendMessageAsync", sent switch
        {
            true => null,
            false => new SessionExpiredException(),
            null => new UnansweredCreateException(recognized: true),
        });
        cut.Find("[aria-label='Send Reply']").Click();
        await desk.SettleAsync();
        object?[] reply = [cut.FindComponent<MessageThread>().Instance.KeepReplyAs, "<p>A reply</p>"];
        desk.JSInterop.Invocations["canalaveEditor.sending"].Should().ContainSingle().Which.Arguments.Should().Equal(reply);
        desk.JSInterop.Invocations["canalaveEditor.answered"].Should().BeEmpty();
        if (left)
        {
            AnswerDesk.Move(cut, new Route { ["ConversationId"] = 8 });
            await desk.SettleAsync();
        }

        await desk.ReleaseAsync();

        desk.JSInterop.Invocations["canalaveEditor.answered"].Should().ContainSingle().Which.Arguments.Should().Equal([.. reply, sent]);
    }

    // ── What has come in since the open conversation was read (2026-12-31) ────────────
    // It was read only as another one was left for it, so a press on it and a reply sent in it brought nothing.

    /// <param name="ids">Oldest first; the viewer's own are negative.</param>
    private static ConversationThreadDto Holding(int total, params int[] ids) => NewThread(7, isArchived: false) with
    {
        Messages = [.. ids.Select(id => new MessageDto(Math.Abs(id), 7, 107, "Ash", "/img/default-avatar.svg", $"<p>Message {Math.Abs(id)}</p>",
            new DateTime(2026, 12, 31, 0, Math.Abs(id), 0, DateTimeKind.Utc), IsOwnMessage: id < 0))],
        TotalMessageCount = total,
    };

    private static async Task<IRenderedComponent<DynamicComponent>> OpenHoldingAsync(AnswerDesk desk, ConversationThreadDto thread)
    {
        desk.Answers["GetConversationsAsync"] = new[] { NewConversation(7, "Ash").Dto, NewConversation(8, "Brock").Dto };
        desk.Answers["GetConversationThreadAsync"] = thread;
        return await OpenWithReplyAsync(desk, "<p>Half a reply</p>");
    }

    /// <summary>The ids of the messages on the page, newest first.</summary>
    private static IEnumerable<long> Shown(IRenderedComponent<IComponent> cut) => cut.FindComponents<MessageItem>().Select(m => m.Instance.Message.MessageId);

    private static int[] From(int oldest, int newest) => [.. Enumerable.Range(oldest, newest - oldest + 1)];

    private static IEnumerable<long> NewestFirst(int oldest, int newest) => From(oldest, newest).Reverse().Select(id => (long)id);

    private static void LoadOlder(IRenderedComponent<IComponent> cut, int more) =>
        cut.FindAll("button").Single(b => b.TextContent.Trim() == $"Load older messages ({more} more)").Click();

    private static int BoxesMadeOrEmptied(AnswerDesk desk) => desk.JSInterop.Invocations.Count(i => i.Identifier is "canalaveEditor.start" or "canalaveEditor.loadHtml");

    [Fact]
    public async Task APressOnTheOpenConversation_BringsWhatHasComeInSince_AndMarksItRead_AndLeavesTheReplyBox()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenHoldingAsync(desk, Holding(2, 1, -2));
        desk.Answers["GetConversationThreadAsync"] = Holding(4, 1, -2, 3, 4);
        (int already, int boxes) = (desk.Calls.Count, BoxesMadeOrEmptied(desk));

        cut.Find("a[href='/messages/8']").Click();
        await desk.SettleAsync();
        desk.Calls.Skip(already).Should().BeEmpty("its link opens the other one");

        cut.Find("a[href='/messages/7']").Click();
        cut.FindComponents<MessageComposer>().Should().ContainSingle("no Loading… takes the place of what is typed");
        await desk.SettleAsync();

        Shown(cut).Should().Equal(4, 3, 2, 1);
        desk.Calls.Skip(already).Should().Equal("GetConversationThreadAsync(7, 1, 20)", "MarkConversationReadAsync(7, 4)", "GetConversationsAsync(Active)");
        BoxesMadeOrEmptied(desk).Should().Be(boxes);
    }

    [Fact]
    public async Task APressOnTheOpenConversation_WhoseReadFails_SaysSoAndKeepsWhatIsShown_UntilTheNextPress()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenHoldingAsync(desk, Holding(2, 1, -2));
        desk.RefuseNext("GetConversationThreadAsync", new SessionExpiredException());
        int marks() => desk.Calls.Count(c => c.StartsWith("MarkConversationReadAsync("));
        int already = marks();

        cut.Find("a[href='/messages/7']").Click();
        await desk.SettleAsync();
        cut.FindAll("[role=alert]").Should().ContainSingle();
        cut.FindComponents<ConversationListItem>().Single(row => row.Instance.IsSelected).Find("[role=alert]").TextContent.Should()
            .Contain(new SessionExpiredException().Message, "the row that was pressed says it");
        cut.SignInLinks().Should().Be(1);
        Shown(cut).Should().Equal(2, 1);
        marks().Should().Be(already);

        desk.Answers["GetConversationThreadAsync"] = Holding(3, 1, -2, 3);
        cut.Find("a[href='/messages/7']").Click();
        await desk.SettleAsync();
        cut.FindAll("[role=alert]").Should().BeEmpty();
        Shown(cut).Should().Equal(3, 2, 1);
    }

    [Fact]
    public async Task AReply_BringsWhatHasComeInSince_AndMarksItRead()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenHoldingAsync(desk, Holding(3, -2, 3));
        desk.Answers["SendMessageAsync"] = Holding(5, -5).Messages[0];
        desk.Answers["GetConversationThreadAsync"] = Holding(5, -2, 3, 4, -5);
        desk.HoldNext("GetConversationThreadAsync");

        cut.Find("[aria-label='Send Reply']").Click();
        await desk.SettleAsync();
        Shown(cut).Should().Equal(5, 3, 2);
        cut.Markup.Should().Contain("Load older messages (1 more)", "the reply is counted as it is shown");

        await desk.ReleaseAsync();
        Shown(cut).Should().Equal(5, 4, 3, 2);
        cut.Markup.Should().Contain("Load older messages (1 more)");
        desk.Calls.Should().ContainInConsecutiveOrder("MarkConversationReadAsync(7, 4)", "GetConversationsAsync(Active)");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReply_AfterWhichTheConversationCannotBeRead_IsShown_AndSaidToHaveGoneThroughOnce(bool broughtByAPress)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenHoldingAsync(desk, Holding(3, -2, 3));
        desk.Answers["SendMessageAsync"] = Holding(4, -4).Messages[0];
        desk.HoldNext("SendMessageAsync");
        cut.Find("[aria-label='Send Reply']").Click();
        await desk.SettleAsync();
        if (broughtByAPress)
        {
            desk.Answers["GetConversationThreadAsync"] = Holding(4, -2, 3, -4);
            cut.Find("a[href='/messages/7']").Click();
            await desk.SettleAsync();
        }
        int already = desk.Calls.Count;

        desk.RefuseNext("GetConversationThreadAsync", new InvalidOperationException("A fault."));
        await desk.ReleaseAsync();

        Shown(cut).Should().Equal(4, 3, 2);
        cut.Markup.Should().Contain("Load older messages (1 more)");
        cut.FindAll("[role=alert]").Should().ContainSingle().Which.TextContent.Trim().Should().StartWith("Your action went through, but the page is out of date.");
        desk.Calls.Skip(already).Should().Contain("GetConversationsAsync(Active)", "the list shows the reply");
    }

    [Fact]
    public async Task AReply_WhoseConversationIsLeftWhileItIsReadAgain_IsStillInTheList()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenHoldingAsync(desk, Holding(3, -2, 3));
        desk.HoldNext("GetConversationThreadAsync", new InvalidOperationException("A fault."));
        cut.Find("[aria-label='Send Reply']").Click();
        await desk.SettleAsync();
        AnswerDesk.Move(cut, new Route { ["ConversationId"] = null });
        await desk.SettleAsync();
        int already = desk.Calls.Count;

        await desk.ReleaseAsync();

        desk.Calls.Skip(already).Should().Equal("GetConversationsAsync(Active)");
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    // It knows nothing of the reply, nor of what has come in with it.
    [Fact]
    public async Task APressesReadFromBeforeAReply_ChangesNothingOnceTheReplysOwnIsThere()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenHoldingAsync(desk, Holding(3, -2, 3));
        desk.HoldNext("GetConversationThreadAsync");
        cut.Find("a[href='/messages/7']").Click();
        desk.Answers["SendMessageAsync"] = Holding(4, -4).Messages[0];
        desk.Answers["GetConversationThreadAsync"] = Holding(4, -2, 3, -4);
        cut.Find("[aria-label='Send Reply']").Click();
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        Shown(cut).Should().Equal(4, 3, 2);
        cut.Markup.Should().Contain("Load older messages (1 more)");
    }

    // Beside what was shown it would leave a gap that nothing speaks of, with what is missing marked read.
    [Fact]
    public async Task MoreThanAPageComeInSince_IsShownFromItsNewestPage_WithTheRestToLoad()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenHoldingAsync(desk, Holding(2, 1, -2));
        desk.Answers["GetConversationThreadAsync"] = Holding(25, From(6, 25));

        cut.Find("a[href='/messages/7']").Click();
        await desk.SettleAsync();
        Shown(cut).Should().Equal(NewestFirst(6, 25));

        desk.Answers["GetConversationThreadAsync"] = Holding(25, 1, -2, 3, 4, 5);
        LoadOlder(cut, more: 5);
        await desk.SettleAsync();
        desk.Calls.Last().Should().Be("GetConversationThreadAsync(7, 2, 20)");
        Shown(cut).Should().Equal(NewestFirst(1, 25));
        cut.Markup.Should().NotContain("Load older");
    }

    // The older page would stand below a gap as well.
    [Fact]
    public async Task AnOlderPageAskedForBeforeThat_IsNotShownBesideTheNewestOne()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenHoldingAsync(desk, Holding(25, From(6, 25)));
        desk.Answers["GetConversationThreadAsync"] = Holding(25, From(1, 5));
        desk.HoldNext("GetConversationThreadAsync");
        LoadOlder(cut, more: 5);
        desk.Answers["GetConversationThreadAsync"] = Holding(50, From(31, 50));
        cut.Find("a[href='/messages/7']").Click();
        await desk.SettleAsync();

        await desk.ReleaseAsync();
        Shown(cut).Should().Equal(NewestFirst(31, 50));

        desk.Answers["GetConversationThreadAsync"] = Holding(50, From(11, 30));
        LoadOlder(cut, more: 30);
        await desk.SettleAsync();
        desk.Calls.Should().EndWith("GetConversationThreadAsync(7, 2, 20)");
        Shown(cut).Should().Equal(NewestFirst(11, 50));
    }

    // An older page is asked for by its number, which whatever has come in since moves on, so messages came twice.
    [Fact]
    public async Task LoadOlder_BringsEachMessageOnce_PastAPageOfWhatIsShownAlready()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenHoldingAsync(desk, Holding(45, From(26, 45)));
        desk.Answers["GetConversationThreadAsync"] = Holding(48, From(29, 48));
        cut.Find("a[href='/messages/7']").Click();
        await desk.SettleAsync();

        // Twenty more have come in, which nothing has asked for yet.
        desk.Answers["GetConversationThreadAsync"] = Holding(68, From(29, 48));
        desk.HoldNext("GetConversationThreadAsync");
        LoadOlder(cut, more: 25);
        desk.Answers["GetConversationThreadAsync"] = Holding(68, From(9, 28));
        await desk.ReleaseAsync();

        desk.Calls.Should().EndWith(["GetConversationThreadAsync(7, 2, 20)", "GetConversationThreadAsync(7, 3, 20)"]);
        Shown(cut).Should().Equal(NewestFirst(9, 48));
        cut.Markup.Should().Contain("Load older messages (8 more)");
    }

    // A part of it stood above the newest message shown, the rest missing without a word, and was counted as older ones.
    [Fact]
    public async Task LoadOlder_LeavesOutWhatHasComeInSince_AndGoesOnToWhatIsOlder()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenHoldingAsync(desk, Holding(45, From(26, 45)));
        desk.Answers["GetConversationThreadAsync"] = Holding(48, From(29, 48));
        cut.Find("a[href='/messages/7']").Click(); // answered first, so more is shown by then with nothing older among it

        // More than a page has come in after that, which nothing has asked for yet.
        desk.Answers["GetConversationThreadAsync"] = Holding(73, From(34, 53));
        LoadOlder(cut, more: 25);
        desk.Answers["GetConversationThreadAsync"] = Holding(73, From(14, 33));
        await desk.SettleAsync();

        Shown(cut).Should().Equal(NewestFirst(14, 48));
        cut.Markup.Should().Contain("Load older messages (13 more)");
    }

    // What was loaded further up stays, and the button goes on counting what is not.
    [Fact]
    public async Task APressOnTheOpenConversation_KeepsTheOlderMessagesLoaded()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenHoldingAsync(desk, Holding(9, 6, 7, 8));
        desk.Answers["GetConversationThreadAsync"] = Holding(9, 3, 4, 5);
        LoadOlder(cut, more: 6);
        await desk.SettleAsync();

        desk.Answers["GetConversationThreadAsync"] = Holding(10, 7, 8, 9);
        cut.Find("a[href='/messages/7']").Click();
        await desk.SettleAsync();

        Shown(cut).Should().Equal(9, 8, 7, 6, 5, 4, 3);
        cut.Markup.Should().Contain("Load older messages (3 more)");
    }

    [Fact]
    public async Task AnArchiving_OutlastsAReadOfTheConversationMadeBeforeIt()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenHoldingAsync(desk, Holding(2, 1, -2));
        desk.HoldNext("GetConversationThreadAsync");
        cut.Find("a[href='/messages/7']").Click();
        Press("Archive")(cut);
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        cut.FindAll("button").Should().Contain(b => b.TextContent.Trim() == "Unarchive");
    }

    // ── Reply composer reset (WU-UserDeletion browser pass, 2026-10-13) ───────────────

    // Quill keeps its content across renders, so the only way the reply box empties is an explicit
    // load of "" through EditorView.SetHtmlAsync (canalaveEditor.loadHtml).
    private int ComposerClears() => JSInterop.Invocations
        .Count(i => i.Identifier == "canalaveEditor.loadHtml"
                    && i.Arguments.Count > 1 && Equals(i.Arguments[1], string.Empty));

    [Fact]
    public void SendReply_WhenSent_EmptiesTheReplyComposer()
    {
        _fakeService.SetConversations(NewConversation(1, "Ash"));
        _fakeService.SetThread(NewThread(1, isArchived: false));
        JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult("<p>See you there.</p>");

        IRenderedComponent<MessagesPage> cut = Render<MessagesPage>(p => p
            .Add(c => c.ConversationId, 1));
        int before = ComposerClears();

        cut.FindButton("Send Reply").Click();

        _fakeService.SendMessageCalls.Should().ContainSingle()
            .Which.Should().Be((1, "<p>See you there.</p>"));
        ComposerClears().Should().Be(before + 1,
            "a sent reply must leave the box empty: the text used to stay and a second click sent it again");
    }

    [Fact]
    public void SendReply_WhoseBoxCannotBeEmptied_SaysItWasSent()
    {
        // It read as the send's refusal, "Please try again", and the next click sent the reply twice.
        _fakeService.SetConversations(NewConversation(1, "Ash"));
        _fakeService.SetThread(NewThread(1, isArchived: false));
        JSInterop.SetupVoid("canalaveEditor.loadHtml", _ => true).SetException(new InvalidOperationException("A fault."));
        IRenderedComponent<MessagesPage> cut = Render<MessagesPage>(p => p
            .Add(c => c.ConversationId, 1));

        cut.FindButton("Send Reply").Click();

        _fakeService.SendMessageCalls.Should().ContainSingle();
        cut.Find("[role='alert']").TextContent.Should().Contain("Your reply was sent").And.NotContain("try again");
    }

    [Fact]
    public void SendReply_WhenRefused_KeepsTheText()
    {
        _fakeService.SetConversations(NewConversation(1, "Ash"));
        _fakeService.SetThread(NewThread(1, isArchived: false));
        _fakeService.SendMessageException = new MessagingValidationException(["Message is too long."]);
        JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult("<p>Too long.</p>");

        IRenderedComponent<MessagesPage> cut = Render<MessagesPage>(p => p
            .Add(c => c.ConversationId, 1));
        int before = ComposerClears();

        cut.FindButton("Send Reply").Click();

        cut.Markup.Should().Contain("Message is too long.");
        ComposerClears().Should().Be(before,
            "a refused message keeps its text so the sender can fix it and send again");
    }

    // ── Report a message ──────────────────────────────────────────────────────────

    [Fact]
    public async Task ReportOnTheOtherPartysMessage_OpensThePagesReportDialog_AndFilesAMessageReport()
    {
        _reports.Reasons = [new ReportReasonDto(1, "Harassment", null)];
        MessageDto theirs = new(MessageId: 41, ConversationId: 1, SenderUserId: 101, SenderUsername: "Ash",
            SenderAvatarUrl: "/img/default-avatar.svg", MessageText: "<p>hi</p>",
            DateSent: DateTime.UtcNow, IsOwnMessage: false);
        _fakeService.SetConversations(NewConversation(1, "Ash"));
        _fakeService.SetThread(NewThread(1, isArchived: false) with { Messages = [theirs], TotalMessageCount = 1 });

        IRenderedComponent<MessagesPage> cut = Render<MessagesPage>(p => p
            .Add(c => c.ConversationId, 1));

        cut.Find("button[aria-label='Report this message']").Click();

        cut.Find("[role='dialog'][aria-label='Report Content']").Should().NotBeNull();
        cut.Markup.Should().Contain("Harassment", "the dialog loaded the report reasons");

        await ReportDialogDriver.SubmitAsync(cut);
        _reports.Submitted.Should().ContainSingle().Which
            .Should().Match<SubmitReportRequest>(r => r.EntityType == ReportedEntityType.Message && r.EntityId == 41,
                "the page files the report against the message, not its conversation");
    }
}
