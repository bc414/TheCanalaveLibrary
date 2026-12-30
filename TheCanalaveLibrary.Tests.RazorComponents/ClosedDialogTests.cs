using System.Text.RegularExpressions;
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
/// A save refused once its dialog or panel has been closed is told all the same, in a <see cref="NoticeDialog"/> that
/// names what was not saved: its message once went into the closed dialog, and opening that again cleared it, so the user
/// went on as if it had been saved. Where another one is open by then, that one keeps what is typed in it and says nothing
/// of the first, and an accepted answer does not close it. A dialog that a save keeps open takes no Cancel, backdrop click
/// or other opening meanwhile. Each case holds the write back at the <see cref="AnswerDesk"/> and answers it last. The Unit
/// tier's <c>ClosedDialogTests</c> finds the dialog that forgets. Tier: RazorComponents (bUnit).
/// </summary>
public class ClosedDialogTests
{
    private const string Refused = "Refused by the server.";

    /// <param name="About">What the notice names.</param>
    /// <param name="Field">The field typed in, found by its css.</param>
    /// <param name="Type">Types a text in that field.</param>
    /// <param name="GivesBack">What the notice gives back, to copy, once `First` has been typed.</param>
    public sealed record Case(Type Component, Route Parameters, string Write, string About, string Field,
        Action<IRenderedComponent<DynamicComponent>> Open, Action<IRenderedComponent<DynamicComponent>, string> Type,
        Action<IRenderedComponent<DynamicComponent>> Save, Action<IRenderedComponent<DynamicComponent>>? OpenAnother = null, string GivesBack = "First")
    {
        public override string ToString() => $"{Component.Name} {Write}";
    }

    public static TheoryData<Case> Cases()
    {
        Action<IRenderedComponent<DynamicComponent>, string> change(string css) => (cut, text) => cut.Find(css).Change(text);
        Action<IRenderedComponent<DynamicComponent>> submit = cut => cut.Find("form").Submit();
        Route user = new() { ["UserId"] = 7 };

        return
        [
            new(typeof(SavedTagSelectionSaveDialog), new() { ["IncludedTagIds"] = new[] { 1 } }, "CreateAsync", "\"First\" was not saved.",
                "#stsd-nickname", Press("Save current…"), (cut, text) =>
                {
                    cut.Find("#stsd-nickname").Input(text);
                    cut.Find("#stsd-description").Input(text);
                }, Press("Save")),
            new(typeof(TagDirectoryPage), [], "CreateTagAsync", "\"First\" was not saved.", "#tag-name", Press("+ New Tag"), (cut, text) =>
                {
                    cut.Find("#tag-name").Change(text);
                    cut.Find("#tag-type").Change(nameof(TagTypeEnum.ContentWarning));
                }, submit, GivesBack: "Tag Name: First\nTag Type: Content warning"),
            new(typeof(TagDirectoryPage), [], "UpdateTagAsync", "\"TagName", "#tag-name", Click("[title^='Edit ']"), change("#tag-name"), submit,
                Press("+ New Tag"), GivesBack: "Tag Name: First"),
            new(typeof(ReportDialog), [], "SubmitReportAsync", "Your earlier report was not sent.", "#report-notes",
                Raise<ReportDialog>(d => d.OpenAsync(ReportedEntityType.Story, 6)), (cut, text) =>
                {
                    cut.Find("#report-reason").Change(cut.FindAll("#report-reason option")[1].GetAttribute("value"));
                    cut.Find("#report-notes").Change(text);
                }, Press("Submit Report"), Raise<ReportDialog>(d => d.OpenAsync(ReportedEntityType.Story, 7))),
            new(typeof(ModUsersPage), user, "ApplyAccountActionToUserAsync", "Your earlier action on \"Username", "textarea",
                Press("Warn"), change("textarea"), Press("Confirm"), Press("Ban")),
            new(typeof(FanonAxisPage), new() { ["AxisSlug"] = "characters" }, "LinkGroupAsync", "was not linked.", "[placeholder='New tag name']",
                OpenLinkPanel, change("[placeholder='New tag name']"), Press("Create “First” and notify"), PressNth("Link to tag…", 1)),
        ];
    }

    private static void OpenLinkPanel(IRenderedComponent<DynamicComponent> cut)
    {
        FanonAxisPage page = cut.FindComponent<FanonAxisPage>().Instance;
        page.Groups = [.. page.Groups!.Select(g => g with { LinkedTargetTag = null })];
        cut.FindComponent<FanonAxisPage>().Render();
        Press("Link to tag…")(cut);
    }

    [Theory]
    [MemberData(nameof(Cases), DisableDiscoveryEnumeration = true)]
    public async Task ASaveRefusedAfterItsDialogWasClosed_IsTold(Case c)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await SaveAndCloseAsync(desk, c, new TagValidationException(Refused));

        await desk.ReleaseAsync();

        cut.FindAll(c.Field).Should().BeEmpty("the dialog stays closed");
        cut.Find("[role=dialog] [role=alert]").TextContent.Should().Contain(c.About).And.Contain(Refused);
        Press("Close")(cut);
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Cases), DisableDiscoveryEnumeration = true)]
    public async Task ACreateWithoutAnAnswerAfterItsDialogWasClosed_IsNotSaidToHaveFailed(Case c)
    {
        await using AnswerDesk desk = new();
        UnansweredCreateException unanswered = new(recognized: true);
        IRenderedComponent<DynamicComponent> cut = await SaveAndCloseAsync(desk, c, unanswered);

        await desk.ReleaseAsync();

        cut.Find("[role=dialog] [role=alert]").TextContent.Should().MatchRegex($@"^\s*(Your earlier|"")[^.]* may have been \w+\. {Regex.Escape(unanswered.Message)}\s*$");
    }

    [Theory]
    [MemberData(nameof(Cases), DisableDiscoveryEnumeration = true)]
    public async Task ASaveRefusedAfterItsDialogWasClosedAndItsPageLeft_IsLogged(Case c)
    {
        await using AnswerDesk desk = new();
        await SaveAndCloseAsync(desk, c, new TagValidationException(Refused));
        await desk.LeaveAsync();

        await desk.ReleaseAsync();

        desk.Log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains(Refused), "no one is shown it");
    }

    [Theory]
    [MemberData(nameof(Cases), DisableDiscoveryEnumeration = true)]
    public async Task ASaveAnsweredWithAnotherDialogOpen_LeavesThatOneAsItIs(Case c)
    {
        foreach (Exception? refusal in new Exception?[] { null, new SessionExpiredException() })
        {
            if (refusal is null && c.Component == typeof(FanonAxisPage)) continue; // the desk's groups are all linked once read again
            await using AnswerDesk desk = new();
            IRenderedComponent<DynamicComponent> cut = await SaveAndCloseAsync(desk, c, refusal);
            (c.OpenAnother ?? c.Open)(cut);
            await desk.SettleAsync();
            c.Type(cut, "Second");

            await desk.ReleaseAsync();

            cut.Find(c.Field).GetAttribute("value").Should().Be("Second");
            cut.FindAll("[role=alert]").Should().HaveCount(refusal is null ? 0 : 1);
            if (refusal is null) continue;
            IRenderedComponent<NoticeDialog> notice = cut.FindComponent<NoticeDialog>();
            notice.Find("[role=alert]").TextContent.Should().Contain(c.About).And.Contain(refusal.Message);
            notice.SignInLinks().Should().Be(1);
            notice.FindAll("p").Should().Contain(p => p.TextContent == c.GivesBack);
            notice.Find("[role=dialog]").ParentElement!.Click();
            notice.FindAll("[role=alert]").Should().ContainSingle("a click beside it does not throw a text away");
        }
    }

    private static async Task<IRenderedComponent<DynamicComponent>> SaveAndCloseAsync(AnswerDesk desk, Case c, Exception? refusal)
    {
        IRenderedComponent<DynamicComponent> cut = desk.Open(c.Component, c.Parameters);
        await desk.SettleAsync();
        c.Open(cut);
        await desk.SettleAsync();
        c.Type(cut, "First");
        desk.HoldNext(c.Write, refusal);
        c.Save(cut);
        await desk.SettleAsync();
        desk.Held.Should().Be(c.Write);
        Press("Cancel")(cut);
        return cut;
    }

    // ── The saved selections' flyout ────────────────────────────────────────────────

    public static TheoryData<string, string, string> FlyoutActions() => new()
    {
        { "Rename / edit note", "UpdateAsync", "Renaming" },
        { "Make public", "UpdateAsync", "Changing who sees" },
        { "Overwrite tags with current", "UpdateAsync", "Overwriting" },
        { "Delete", "DeleteAsync", "Deleting" },
    };

    [Theory]
    [MemberData(nameof(FlyoutActions))]
    public async Task ASelectionsAction_RefusedAfterTheFlyoutWasClosed_IsTold(string action, string write, string operation)
    {
        foreach (bool byAnApply in new[] { false, true })
        {
            await using AnswerDesk desk = new();
            IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SavedTagSelectionLoadFlyout), new Route());
            Press("Load saved")(cut);
            await desk.SettleAsync();
            string nickname = cut.Find("li p").TextContent.Trim();
            Click("[aria-label='More actions']")(cut);
            desk.HoldNext(write, new SavedTagSelectionValidationException([Refused]));
            Press(action)(cut);
            if (action.StartsWith("Rename")) Press("Save")(cut);
            if (action is "Delete" or "Overwrite tags with current") cut.Find("button.bg-danger").Click(); // it asks first
            Press(byAnApply ? "Apply" : "Close")(cut);
            await desk.SettleAsync();
            cut.FindAll("[role=dialog]").Should().BeEmpty("the flyout has closed");

            await desk.ReleaseAsync();

            cut.FindAll("li").Should().BeEmpty("it stays closed");
            string alert = cut.Find("[role=dialog] [role=alert]").TextContent;
            alert.Should().Contain(operation).And.Contain($"\"{nickname}\"").And.Contain(Refused);
            cut.Find("[role=dialog]").ParentElement!.Click();
            cut.FindAll("[role=alert]").Should().BeEmpty("nothing was typed, so a click beside the notice closes it");
        }
    }

    // Two answers can come before either has been read.
    [Fact]
    public async Task TwoRefusalsAfterTheFlyoutWasClosed_AreBothTold()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SavedTagSelectionLoadFlyout), new Route());
        Press("Load saved")(cut);
        await desk.SettleAsync();
        desk.HoldNext("UpdateAsync", new SessionExpiredException());
        Click("[aria-label='More actions']")(cut);
        Press("Make public")(cut);
        Click("[aria-label='More actions']")(cut);
        desk.RefuseNext("UpdateAsync", new SavedTagSelectionValidationException([Refused]));
        Press("Overwrite tags with current")(cut);
        Press("Overwrite")(cut);
        Press("Close")(cut);

        await desk.SettleAsync();
        await desk.ReleaseAsync();

        cut.FindAll("[role=dialog] [role=alert]").Select(m => m.TextContent).Should().SatisfyRespectively(
            m => m.Should().Contain(Refused), m => m.Should().Contain(new SessionExpiredException().Message));
        cut.SignInLinks().Should().Be(1);
    }

    // A tag's save was accepted and its reload fails once another tag's delete has been refused.
    [Fact]
    public async Task AFailedReload_StandsBesideARefusalShownMeanwhile()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(TagDirectoryPage), new Route());
        await desk.SettleAsync();
        Click("[title^='Edit ']")(cut);
        desk.HoldNext("UpdateTagAsync");
        cut.Find("form").Submit();
        Press("Cancel")(cut);
        Click("[title^='Delete ']")(cut);
        desk.RefuseNext("DeleteTagAsync", new TagValidationException(Refused));
        Press("Delete")(cut);
        await desk.SettleAsync();
        desk.RefuseNext("GetTagDirectoryAsync", new SessionExpiredException());

        await desk.ReleaseAsync();

        cut.FindAll("[role=dialog] [role=alert]").Select(m => m.TextContent).Should().SatisfyRespectively(
            m => m.Should().Contain("was not deleted").And.Contain(Refused), m => m.Should().Contain("Your action went through"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFanonGroupsRefusal_AnsweredAfterItsRowHasGone_IsTold(bool link)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(FanonAxisPage), new Route { ["AxisSlug"] = "characters" });
        await desk.SettleAsync();
        desk.HoldNext(link ? "LinkGroupAsync" : "NotifyNewAuthorsAsync", new SessionExpiredException());
        if (link)
        {
            OpenLinkPanel(cut);
            cut.Find("[placeholder='New tag name']").Change("First");
        }
        Press(link ? "Create “First” and notify" : "Notify 100 new authors")(cut);
        Raise<PaginationControls>(p => p.OnPageChanged.InvokeAsync(2))(cut);
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        cut.Find("[role=dialog] [role=alert]").TextContent.Should().Contain(link ? "was not linked" : "were not notified")
            .And.Contain(new SessionExpiredException().Message);
    }

    // The account is read again after such a refusal, and that fails too.
    [Fact]
    public async Task AnActionRefusedAfterItsPanelWasClosed_WhoseReloadFails_SaysBothInOneNotice()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModUsersPage), new Route { ["UserId"] = 7 });
        await desk.SettleAsync();
        Press("Warn")(cut);
        cut.Find("textarea").Change("A reason");
        desk.HoldNext("ApplyAccountActionToUserAsync", new ModerationValidationException([Refused]));
        Press("Confirm")(cut);
        Press("Cancel")(cut);
        desk.RefuseNext("GetUserModerationHistoryAsync", new SessionExpiredException());

        await desk.ReleaseAsync();

        cut.FindAll("[role=alert]").Should().ContainSingle().Which.TextContent.Should()
            .Contain("Your earlier action on").And.Contain(Refused).And.Contain(new SessionExpiredException().Message);
    }

    [Fact]
    public async Task AnAutoApproveChange_RefusedAfterItsPanelWasClosed_IsTold()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModUsersPage), new Route { ["UserId"] = 7 });
        await desk.SettleAsync();
        Press("Restore auto-approve")(cut);
        cut.Find("#auto-approve-reason").Change("A reason");
        desk.HoldNext("SetCanAutoApproveAsync", new SessionExpiredException());
        Press("Confirm")(cut);
        Press("Cancel")(cut);

        await desk.ReleaseAsync();

        cut.Find("[role=dialog] [role=alert]").TextContent.Should().Contain("Auto-approve was not changed").And.Contain(new SessionExpiredException().Message);
    }

    // ── A dialog or panel its save keeps open ───────────────────────────────────────

    /// <param name="Leave">What would close it: Cancel, a backdrop click, or opening another.</param>
    public sealed record Kept(Type Component, Route Parameters, string Write, string Inside, Action<IRenderedComponent<DynamicComponent>>[] Save,
        params Action<IRenderedComponent<DynamicComponent>>[] Leave)
    {
        public override string ToString() => $"{Component.Name} {Write}";
    }

    public static TheoryData<Kept> KeptOpen()
    {
        Action<IRenderedComponent<DynamicComponent>> submitPoll = Raise<PollEditorForm>(p => p.OnSubmit.InvokeAsync());
        Action<IRenderedComponent<DynamicComponent>> editPoll(int nth) => RaiseNth<PollView>(nth, p => p.OnEditRequested.InvokeAsync(p.Poll));
        // As a click that left the browser before the button was disabled there.
        Action<IRenderedComponent<DynamicComponent>> pressAnyway(string text, int nth = 0) => cut =>
        {
            AngleSharp.Dom.IElement button = cut.FindAll("button")
                .Where(b => b.TextContent.Trim() == text && b.HasAttribute("disabled")).ElementAt(nth);
            button.RemoveAttribute("disabled");
            button.Click();
        };
        Kept rejection(string write, params Action<IRenderedComponent<DynamicComponent>>[] open) => new(typeof(ModSubmissionsPage), [], write,
            "textarea", [.. open, cut => cut.Find("textarea").Change("A reason"), Press("Confirm reject")],
            pressAnyway("Cancel"), pressAnyway("Reject", 1)); // another row's

        return
        [
            new(typeof(MessagesPage), [], "StartConversationAsync", "[role=dialog]",
                [Press("New"), Raise<ComposeConversationModal>(m => m.OnSubmit.InvokeAsync(("Someone", "A subject", "<p>Text</p>")))],
                pressAnyway("Cancel"), cut => cut.Find("[role=dialog]").ParentElement!.Click()),
            rejection("RejectStoryAsync", Press("Reject")),
            rejection("RejectAccountVerificationAsync", Press("Imports"), Press("Reject")),
            rejection("RejectLinkVerificationAsync", Press("Imports"), PressNth("Reject", 2)), // below the two accounts
            new(typeof(PollsPage), [], "UpdatePollAsync", "input[type=text]", [editPoll(0), submitPoll], pressAnyway("Cancel"), editPoll(1)),
            new(typeof(BlogPostEditorPage), new() { ["BlogPostId"] = 7 }, "UpdatePollAsync", "input[type=text]", [editPoll(0), submitPoll],
                pressAnyway("Cancel"), editPoll(1)),
            new(typeof(GroupFolderManagementPage), new() { ["GroupId"] = 7 }, "RenameFolderAsync", "[aria-label^='Rename ']", [Press("Rename"), Press("Save")],
                pressAnyway("Cancel"), pressAnyway("Rename")),
        ];
    }

    [Theory]
    [MemberData(nameof(KeptOpen), DisableDiscoveryEnumeration = true)]
    public async Task ADialogItsSaveKeepsOpen_IsNotLeft_AndSaysTheRefusal(Kept c)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(c.Component, c.Parameters);
        await desk.SettleAsync();
        desk.HoldNext(c.Write, new SessionExpiredException());
        foreach (Action<IRenderedComponent<DynamicComponent>> step in c.Save)
        {
            step(cut);
            await desk.SettleAsync();
        }
        desk.Held.Should().Be(c.Write);
        string sent = AnswerDesk.Shows(cut);

        foreach (Action<IRenderedComponent<DynamicComponent>> leave in c.Leave) leave(cut);
        AnswerDesk.Shows(cut).Should().Be(sent, "it stays as it was sent");
        await desk.ReleaseAsync();

        cut.FindAll(c.Inside).Should().NotBeEmpty();
        cut.Find("[role=alert]").TextContent.Should().Contain(new SessionExpiredException().Message);
    }

    // Send reads the text from the browser first, and only then does the page start the message.
    [Fact]
    public async Task AMessageWhoseTextIsStillBeingRead_KeepsItsDialogOpen_AndSaysTheRefusal()
    {
        await using AnswerDesk desk = new();
        JSRuntimeInvocationHandler<string> read = desk.JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true);
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(MessagesPage), new Route());
        await desk.SettleAsync();
        Press("New")(cut);
        desk.HoldNext("StartConversationAsync", new SessionExpiredException());
        cut.Find("[role=dialog] [aria-label='Type a username...']").Input("Someone");
        AngleSharp.Dom.IElement cancel = cut.Find("[role=dialog] button[aria-label=Cancel]"); // as the browser still has it, not disabled
        Press("Send")(cut);

        cancel.Click();
        cut.Find("[role=dialog]").ParentElement!.Click();
        cut.FindAll("[role=dialog]").Should().ContainSingle("the message is on its way");

        read.SetResult("<p>Text</p>"); // bUnit hands it on from another thread
        cut.WaitForState(() => desk.Calls.Exists(c => c.StartsWith("FindUserByUsernameAsync")));
        await desk.SettleAsync();
        await desk.ReleaseAsync();
        cut.Find("[role=dialog] [role=alert]").TextContent.Should().Contain(new SessionExpiredException().Message);
        Press("Cancel")(cut);
        cut.FindAll("[role=dialog]").Should().BeEmpty("it has been answered");
    }

    // The account's action buttons stay open to a click while one is being taken, the one pressed first included.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnActionPressedAgainWhileItIsBeingTaken_IsAnsweredInItsPanel(bool accepted)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModUsersPage), new Route { ["UserId"] = 7 });
        await desk.SettleAsync();
        Press("Warn")(cut);
        cut.Find("textarea").Change("A reason");
        desk.HoldNext("ApplyAccountActionToUserAsync", accepted ? null : new ModerationValidationException([Refused]));
        Press("Confirm")(cut);
        Press("Warn")(cut);

        await desk.ReleaseAsync();

        cut.FindAll("textarea").Should().HaveCount(accepted ? 0 : 1);
        cut.FindAll("[role=dialog]").Should().BeEmpty();
        cut.FindAll("[role=alert]").Select(a => a.TextContent.Trim()).Should().Equal(accepted ? [] : [Refused]);
    }

    [Fact]
    public async Task ARefusedMarkRead_AnsweredAfterTheBellsFlyoutWasClosed_IsSaidWhenItIsOpenedNext()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(NotificationBell), new Route());
        await desk.SettleAsync();
        Action<IRenderedComponent<DynamicComponent>> bell = Click("button");
        bell(cut);
        desk.HoldNext("MarkAllAsReadAsync", new SessionExpiredException());
        Press("Mark all read")(cut);
        bell(cut);

        await desk.ReleaseAsync();

        bell(cut);
        cut.Find("[role=alert]").TextContent.Should().Contain(new SessionExpiredException().Message);
        bell(cut);
        bell(cut);
        cut.FindAll("[role=alert]").Should().BeEmpty("it has been read");
    }
}
