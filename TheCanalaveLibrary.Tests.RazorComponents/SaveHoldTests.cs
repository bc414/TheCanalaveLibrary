using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.LateAnswerTests;
using static TheCanalaveLibrary.Tests.RazorComponents.SecondPressTests;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// A form takes no typing from the press that saves it on (<see cref="SaveHold"/>): what was typed while the save was on its
/// way went with an accepted one that empties or closes the form or leaves its page, and would stand unsaved under the word
/// that it was saved in one that stays open. A refused one gives the form back.
/// Each case holds the write back at the <see cref="AnswerDesk"/>. That the browser holds the fields already at the press
/// is <c>save-hold.test.mjs</c>' of the unit tests. A box that stays open to typing and is compared with what was sent is
/// <see cref="LaterClickTests"/>'. Tier: RazorComponents (bUnit).
/// </summary>
public class SaveHoldTests
{
    /// <param name="Field">What is typed or picked in.</param>
    public sealed record Form(string Name, Type Component, Route Parameters, string Write, string Field,
        params Action<IRenderedComponent<DynamicComponent>>[] Acts)
    {
        /// <summary>The form's page is left once the save is accepted, or shows the text that went out: it stays held.</summary>
        public bool StaysHeld { get; init; }

        /// <summary>The press is the form's own submit, whose button needs no mark for the browser.</summary>
        public bool Submits { get; init; }

        public override string ToString() => $"{Component.Name} {Name}";
    }

    public static TheoryData<Form> Forms()
    {
        Route comments = new() { ["ChapterId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer };
        Route user = new() { ["UserId"] = 7 };
        Route chapter = new() { ["StoryId"] = 7, ["ChapterNumber"] = 1, ["VersionOrder"] = 1 };
        const string editor = "select.ql-header", reason = "textarea[id^='action-reason']", rejection = "textarea[id^='reject-']";
        Action<IRenderedComponent<DynamicComponent>> giveReason = cut => cut.Find(rejection).Change("A reason");
        Action<IRenderedComponent<DynamicComponent>> submit = cut => cut.Find("form").Submit();
        Action<IRenderedComponent<DynamicComponent>> submitStory = Raise<StoryPropertiesForm>(f => f.OnValidSubmit.InvokeAsync());

        return
        [
            new("post", typeof(CommentSection), comments, "PostChapterCommentAsync", "input[type=checkbox]", Click("[aria-label='Post Comment']")),
            new("reply", typeof(CommentSection), comments, "PostChapterCommentAsync", $".ml-8 {editor}",
                Raise<CommentItem>(c => c.OnReply.InvokeAsync(c.Comment.CommentId)), Click("[aria-label='Reply'][data-saves]")),
            new("edit", typeof(CommentSection), comments, "EditCommentAsync", editor,
                Raise<CommentItem>(c => c.OnEdit.InvokeAsync(c.Comment.CommentId)), Click("[aria-label='Save']")),
            new("reply", typeof(MessagesPage), new() { ["ConversationId"] = 7 }, "SendMessageAsync", editor, Click("[aria-label='Send Reply']")),
            new("new message", typeof(MessagesPage), new() { ["ConversationId"] = 7 }, "StartConversationAsync", $"[role=dialog] {editor}",
                Press("New"), Raise<UserPicker>(p => p.OnUserSelected.InvokeAsync(new(42, "Someone", null, null, []))), Click("[role=dialog] [aria-label='Send']")),
            // Whom it is for and its subject go out with its text.
            new("new message's subject", typeof(MessagesPage), new() { ["ConversationId"] = 7 }, "StartConversationAsync", "#compose-subject",
                Press("New"), Raise<UserPicker>(p => p.OnUserSelected.InvokeAsync(new(42, "Someone", null, null, []))), Click("[role=dialog] [aria-label='Send']")),
            // An accepted one leaves the conversation, with the reply's box.
            new("archive", typeof(MessagesPage), new() { ["ConversationId"] = 7 }, "SetArchivedAsync", editor, Press("Archive")),
            new("vouch", typeof(VouchButton), new() { ["TargetUserId"] = 7, ["IsFollowing"] = true }, "VouchAsync", editor,
                Press("Vouch"), Press("Submit vouch")),
            new("new tag", typeof(TagDirectoryPage), [], "CreateTagAsync", "#tag-name", Press("+ New Tag"), submit) { Submits = true },
            new("new poll", typeof(PollsPage), [], "CreateSitePollAsync", "input[maxlength='256']", Press("New Site Poll"), Press("Create Poll")),
            new("new selection", typeof(SavedTagSelectionSaveDialog), new() { ["IncludedTagIds"] = new[] { 1 } }, "CreateAsync", "#stsd-nickname",
                Press("Save current…"), Type("#stsd-nickname", "A name"), Press("Save")),
            new("warning", typeof(ModUsersPage), user, "ApplyAccountActionToUserAsync", reason,
                Press("Warn"), cut => cut.Find(reason).Change("A reason"), Press("Confirm")),
            new("no action", typeof(ModReportsPage), [], "ResolveNoActionAsync", "#action-notes", Press("Act"), Press("No action")),
            new("rejected story", typeof(ModSubmissionsPage), [], "RejectStoryAsync", rejection,
                Press("Reject"), giveReason, Press("Confirm reject")),
            new("rejected account", typeof(ModSubmissionsPage), [], "RejectAccountVerificationAsync", rejection,
                Press("Imports"), Press("Reject"), giveReason, Press("Confirm reject")),
            new("rejected link", typeof(ModSubmissionsPage), [], "RejectLinkVerificationAsync", rejection,
                Press("Imports"), PressNth("Reject", 2), giveReason, Press("Confirm reject")),
            new("report", typeof(ReportDialog), [], "SubmitReportAsync", "#report-notes",
                Raise<ReportDialog>(d => d.OpenAsync(ReportedEntityType.Story, 7)),
                cut => cut.Find("#report-reason").Change(cut.Find("#report-reason").QuerySelectorAll("option").Last().GetAttribute("value")),
                Press("Submit Report")) { StaysHeld = true },
            new("link", typeof(FanonAxisPage), new() { ["AxisSlug"] = "characters" }, "LinkGroupAsync", "[placeholder='New tag name']",
                Change<FanonAxisPage>(p => p.Groups = [p.Groups![0] with { LinkedTargetTag = null }]), Press("Link to tag…"),
                cut => cut.Find("[placeholder='New tag name']").Change("A name"), Press("Create “A name” and notify")),
            new("import", typeof(StoryChapterImport), new() { ["StoryId"] = 7 }, "CreateImportedChaptersAsync", "[aria-label='Chapter title']",
                Click("section > button"), cut => LaterClickTests.Upload(cut, "story.md"), Click("[data-saves]")),
            new("story", typeof(StoryEditorPage), new() { ["StoryId"] = 7 }, "UpdateStoryAsync", editor, submitStory) { Submits = true },
            new("new story", typeof(StoryEditorPage), [], "CreateStoryAsync", editor, submitStory) { StaysHeld = true, Submits = true },
            new("chapter", typeof(ChapterEditorPage), chapter, "UpdateChapterContentAsync", "#chapter-title",
                Raise<ChapterPropertiesForm>(f => f.OnValidSubmit.InvokeAsync())) { StaysHeld = true, Submits = true },
            // The desk's versions are without the new one, so the page stays; ChapterEditorPageErrorTests has one that goes on to it.
            new("another version", typeof(ChapterEditorPage), chapter, "AddAlternateVersionAsync", "#chapter-title", Press("+ Add alternate version")),
            new("post", typeof(BlogPostEditorPage), new() { ["BlogPostId"] = 7 }, "UpdateBlogPostAsync", "#blogpost-title",
                Raise<BlogPostPropertiesForm>(f => f.OnValidSubmit.InvokeAsync())) { Submits = true },
            new("post", typeof(GroupBlogPostEditorPage), new() { ["GroupId"] = 7 }, "CreateGroupBlogPostAsync", "#blogpost-title",
                Raise<BlogPostPropertiesForm>(f => f.OnValidSubmit.InvokeAsync())) { StaysHeld = true, Submits = true },
            new("announcement", typeof(SiteAnnouncementEditorPage), new() { ["BlogPostId"] = 7 }, "UpdateSiteBlogPostAsync", editor,
                Raise<SiteAnnouncementPropertiesForm>(f => f.OnValidSubmit.InvokeAsync())) { Submits = true },
            new("series", typeof(SeriesCreateEditPage), new() { ["SeriesId"] = 7 }, "UpdateSeriesAsync", "#series-name", Press("Save Changes")),
            new("new series", typeof(SeriesCreateEditPage), [], "CreateSeriesAsync", "#series-name", Press("Create Series")) { StaysHeld = true },
            new("group", typeof(GroupCreateEditPage), new() { ["GroupId"] = 7 }, "UpdateGroupAsync", "#group-name", Press("Save Changes")) { StaysHeld = true },
            new("new group", typeof(GroupCreateEditPage), [], "CreateGroupAsync", "#group-description", Press("Create Group")) { StaysHeld = true },
        ];
    }

    // Null once the field has gone with its form.
    private static bool? IsHeld(IRenderedComponent<DynamicComponent> cut, string field) =>
        cut.FindAll(field).FirstOrDefault() is { } box ? box.Closest("[inert]") is not null : null;

    [Theory]
    [MemberData(nameof(Forms), DisableDiscoveryEnumeration = true)]
    public async Task AForm_TakesNoTypingFromThePressToTheAnswer(Form form)
    {
        foreach (Exception? refusal in new Exception?[] { null, new SessionExpiredException() })
        {
            await using AnswerDesk desk = new();
            desk.Answers[nameof(IFollowingWriteService.VouchAsync)] = true; // with its note
            IRenderedComponent<DynamicComponent> cut = desk.Open(form.Component, form.Parameters);
            await desk.SettleAsync();
            foreach (Action<IRenderedComponent<DynamicComponent>> act in form.Acts[..^1])
            {
                act(cut);
                await desk.SettleAsync();
            }
            IsHeld(cut, form.Field).Should().Be(false, "it is there to be typed in");
            if (!form.Submits) cut.FindAll("[data-saves]").Should().NotBeEmpty("the browser knows by it which press saves");

            desk.HoldNext(form.Write, refusal);
            form.Acts[^1](cut);
            await desk.SettleAsync();
            desk.Held.Should().Be(form.Write, "the press asks for it");
            IsHeld(cut, form.Field).Should().Be(true, "what is typed now would go with the answer");

            await desk.ReleaseAsync();
            if (refusal is not null) IsHeld(cut, form.Field).Should().Be(false, "nothing was saved");
            else if (form.StaysHeld) IsHeld(cut, form.Field).Should().Be(true, "nothing would send it any more");
            else IsHeld(cut, form.Field).Should().NotBe(true, "it is empty, closed, or open for the next save");
        }
    }

    // The browser asks this behind each press it has held the fields for, such as one refused for a missing reason.
    [Fact]
    public async Task APressThatSavesNothing_LeavesTheFormToBeTypedIn()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModUsersPage), new Route { ["UserId"] = 7 });
        await desk.SettleAsync();
        Press("Warn")(cut);

        Press("Confirm")(cut);

        cut.Find("[role=alert]").TextContent.Should().Contain("A reason is required.");
        cut.FindComponent<SaveHold>().Instance.IsHeld().Should().BeFalse();
    }

    [Fact]
    public async Task AReasonForOneRow_IsTypedOnWhileAnotherRowIsApproved()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModSubmissionsPage), new Route());
        await desk.SettleAsync();
        StorySubmissionQueueItemDto row = cut.FindComponent<ModSubmissionsPage>().Instance.Submissions![0];
        Change<ModSubmissionsPage>(p => p.Submissions = [row, row with { StoryId = row.StoryId + 1 }])(cut);
        Press("Reject")(cut);
        desk.HoldNext(nameof(IModerationWriteService.ApproveStoryAsync));

        PressNth("Approve", 1)(cut);
        await desk.SettleAsync();

        desk.Held.Should().NotBeNull();
        IsHeld(cut, "textarea").Should().Be(false, "its panel stays open");
    }

    // The sent text is gone from the box while the list of conversations is still being read again.
    [Fact]
    public async Task TheReplyBox_TakesTheNextReply_OnceTheLastOneIsOut()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(MessagesPage), new Route { ["ConversationId"] = 7 });
        await desk.SettleAsync();
        desk.HoldNext(nameof(IMessagingReadService.GetConversationsAsync));
        Click("[aria-label='Send Reply']")(cut);
        await desk.SettleAsync();
        desk.Held.Should().NotBeNull();

        cut.FindAll("[inert]").Should().BeEmpty();
        cut.Find("[aria-label='Send Reply']").HasAttribute("disabled").Should().BeTrue("the last one's answer is not all in");
    }

    [Fact]
    public void ARecommendation_IsHeldUntilItIsAnswered()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult($"<p>{new string('a', RecommendationConstants.MinLength)}</p>");
        TaskCompletionSource answer = new();
        IRenderedComponent<RecommendationEditor> cut = context.Render<RecommendationEditor>(p => p.Add(c => c.OnSave, (string _) => answer.Task));
        IElement submit() => cut.Find("[aria-label='Submit Recommendation'][data-saves]");
        cut.WaitForAssertion(() => submit().HasAttribute("disabled").Should().BeFalse());

        submit().Click();
        cut.FindAll("[inert]").Should().ContainSingle();
        answer.SetResult();

        cut.WaitForAssertion(() => cut.FindAll("[inert]").Should().BeEmpty());
    }
}
