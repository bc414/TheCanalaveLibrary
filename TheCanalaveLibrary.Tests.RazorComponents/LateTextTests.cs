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
/// On a circuit an editor's text comes a round trip after the press that sends it, and the user may have opened something
/// else by then: a reply went to the next conversation, a comment's edit over another comment, and a post's edit became a
/// new post (2026-12-24). Each case presses, moves on, and has the browser hand the text over last. The unit tests'
/// <c>LateTextTests</c> finds a page that asks where it is only then. Tier: RazorComponents (bUnit).
/// </summary>
public class LateTextTests
{
    private const int Left = 6, Shown = 7;

    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private static JSRuntimeInvocationHandler<string> TextOnItsWay(AnswerDesk desk) =>
        desk.JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true);

    // The conversation is left while the browser is still asked for the text, or while the reply is stored.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AReply_GoesToTheConversationItWasSentIn_AndLeavesTheOneOpenedSince(bool beforeTheText)
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, ConversationThreadDto left) = await SendAndMoveOnAsync(desk, beforeTheText);

        desk.Calls.Where(c => c.StartsWith("SendMessageAsync(")).Should().Equal($"SendMessageAsync({left.ConversationId}, <p>A reply</p>)");
        AnswerDesk.Shows(cut).Should().Be(await OpenedAloneAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AReplysRefusal_OnceAnotherConversationIsOpen_SaysWhichItIsAbout_AndChangesNothingThere(bool beforeTheText)
    {
        foreach (Exception refusal in new Exception[] { new SessionExpiredException(), new KeyNotFoundException(), new InvalidOperationException("A fault.") })
        {
            await using AnswerDesk desk = new();
            (IRenderedComponent<DynamicComponent> cut, ConversationThreadDto left) = await SendAndMoveOnAsync(desk, beforeTheText, refusal);

            IRenderedComponent<NoticeDialog> notice = cut.FindComponents<NoticeDialog>().Single(n => n.Instance.Title == "Reply not sent");
            notice.Find("[role=alert]").TextContent.Trim().Should()
                .StartWith($"Your reply to {left.OtherParticipant!.Username} in \"{left.Subject}\" was not sent. {ExceptionPresenter.GetUserMessage(refusal)}");
            notice.SignInLinks().Should().Be(refusal is SessionExpiredException ? 1 : 0);
            if (refusal is InvalidOperationException)
                desk.Log.Entries.Should().Contain(e => ReferenceEquals(e.Exception, refusal), "the notice says nothing of a fault but that there was one");

            notice.FindButton("Close").Click();
            AnswerDesk.Shows(cut).Should().Be(await OpenedAloneAsync());
        }
    }

    private static async Task<string> OpenedAloneAsync()
    {
        await using AnswerDesk undisturbed = new();
        IRenderedComponent<DynamicComponent> direct = undisturbed.Open(typeof(MessagesPage), new Route { ["ConversationId"] = Shown });
        await undisturbed.SettleAsync();
        return AnswerDesk.Shows(direct);
    }

    private static async Task<(IRenderedComponent<DynamicComponent> Cut, ConversationThreadDto Left)> SendAndMoveOnAsync(
        AnswerDesk desk, bool beforeTheText, Exception? refusal = null)
    {
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(MessagesPage), new Route { ["ConversationId"] = Left });
        await desk.SettleAsync();
        ConversationThreadDto left = cut.FindComponent<MessageThread>().Instance.Thread!;
        desk.HoldNext("SendMessageAsync", refusal);
        JSRuntimeInvocationHandler<string> text = TextOnItsWay(desk);
        cut.Find("[aria-label='Send Reply']").Click();
        void handOver()
        {
            text.SetResult("<p>A reply</p>");
            cut.WaitForAssertion(() => desk.Held.Should().NotBeNull(), Soon);
        }

        if (!beforeTheText) handOver();
        AnswerDesk.Move(cut, new Route { ["ConversationId"] = Shown });
        await desk.SettleAsync();
        if (beforeTheText) handOver();
        await desk.ReleaseAsync();
        desk.Navigation.History.Should().BeEmpty("the answer sends no one anywhere");
        return (cut, left);
    }

    [Fact]
    public async Task ANewMessage_GoesToTheMemberPickedWhenItWasSent()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(MessagesPage), new Route());
        await desk.SettleAsync();
        Press("New")(cut);
        Raise<UserPicker>(p => p.OnUserSelected.InvokeAsync(new UserCardDto(9, "Picked", null, null, [])))(cut);
        JSRuntimeInvocationHandler<string> text = TextOnItsWay(desk);
        Press("Send")(cut);
        Press("Change")(cut);

        text.SetResult("<p>A message</p>");

        cut.WaitForAssertion(() => desk.Calls.Should().Contain("FindUserByUsernameAsync(Picked)"), Soon);
    }

    private static readonly Route Chapter = new() { ["ChapterId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer };

    private static Action<IRenderedComponent<DynamicComponent>> Edit(int nth) => RaiseNth<CommentItem>(nth, c => c.OnEdit.InvokeAsync(c.Comment.CommentId));

    private static Action<IRenderedComponent<DynamicComponent>> Reply(int nth) => RaiseNth<CommentItem>(nth, c => c.OnReply.InvokeAsync(c.Comment.CommentId));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEdit_IsSavedToItsOwnComment_WithItsOwnSpoilerFlag_AndLeavesTheBoxOpenedSince(bool opensAReply)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CommentSection), Chapter);
        await desk.SettleAsync();
        CommentDto first = cut.FindComponents<CommentItem>()[0].Instance.Comment;
        JSRuntimeInvocationHandler<string> text = TextOnItsWay(desk);
        Edit(0)(cut);
        cut.Find("input[type=checkbox]").Change(true);
        cut.Find("[aria-label='Save']").Click();
        (opensAReply ? Reply(1) : Edit(1))(cut);

        text.SetResult("<p>Edited</p>");
        cut.WaitForAssertion(() => desk.Arguments.OfType<UpdateCommentDto>().Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new UpdateCommentDto { CommentId = first.CommentId, CommentText = "<p>Edited</p>", IsSpoiler = true }), Soon);
        await desk.SettleAsync();

        cut.FindAll(opensAReply ? "[aria-label='Reply']" : "[aria-label='Save']").Should().ContainSingle("its box is still open");
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    // The open box would still hold its text; one that has gone does not, so the user is told.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACommentWhoseTextComesDuringAnotherSave_OnceItsBoxHasGone_IsSaidNotToBeSaved(bool edit)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CommentSection), Chapter);
        await desk.SettleAsync();
        CommentDto first = cut.FindComponents<CommentItem>()[0].Instance.Comment;
        (edit ? Edit(0) : Reply(0))(cut);
        JSRuntimeInvocationHandler<string> text = TextOnItsWay(desk);
        cut.Find(edit ? "[aria-label='Save']" : "[aria-label='Reply']").Click();
        desk.HoldNext("PostChapterCommentAsync");
        RaiseNth<CommentEditor>(cut.FindComponents<CommentEditor>().Count - 1, e => e.OnSave.InvokeAsync("<p>A new comment</p>"))(cut);
        (edit ? Edit(1) : Reply(1))(cut);

        text.SetResult("<p>Typed</p>");

        string notSaved = edit ? $"Your edit of \"{first.CommentText}\" was not saved." : $"Your reply to {first.AuthorUsername} was not posted.";
        cut.WaitForAssertion(() => cut.Find("[role=alert]").TextContent.Should().Contain($"{notSaved} Something else was still being saved."), Soon);
        await desk.ReleaseAsync();
        desk.Arguments.OfType<UpdateCommentDto>().Should().BeEmpty();
        cut.Find("[role=alert]").TextContent.Should().Contain(notSaved, "the other save's answer says nothing of it");
    }

    [Theory]
    [InlineData("Save")]
    [InlineData("Reply")]
    [InlineData("Submit Recommendation")]
    public async Task ACancelPressedBeforeTheTextHasCome_SendsNothing(string button)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = button == "Submit Recommendation"
            ? desk.Open(typeof(RecommendationSection), new Route { ["StoryId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer })
            : desk.Open(typeof(CommentSection), Chapter);
        await desk.SettleAsync();
        (button switch { "Save" => Edit(0), "Reply" => Reply(0), _ => Press("Recommend this story") })(cut);
        JSRuntimeInvocationHandler<string> text = TextOnItsWay(desk);
        AsStillEnabled(cut); // a recommendation is too short to be sent until its text has been read
        IElement cancel = cut.Find("[aria-label='Cancel']"); // as the browser still has it after the press, not disabled
        cut.Find($"[aria-label='{button}']").Click();
        cancel.Click();

        text.SetResult("<p>Typed</p>");
        await cut.InvokeAsync(() => { }); // the answer is taken in by then
        await desk.SettleAsync();

        text.Invocations.Should().NotBeEmpty();
        desk.Calls.Should().NotContain(c => c.StartsWith("Edit") || c.StartsWith("Post") || c.StartsWith("Submit"));
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    /// <param name="Target">What the write names of what was sent: nothing for one that makes something of the author's own.</param>
    public sealed record Editor(Type Page, Route From, Route To, Action<IRenderedComponent<DynamicComponent>> Save, string Write, Func<List<object?>, int>? Target = null)
    {
        public override string ToString() => $"{Page.Name} {Write} {From.Values.LastOrDefault() ?? "new"} -> {To.Values.LastOrDefault() ?? "new"}";
    }

    public static TheoryData<Editor> Editors()
    {
        Route id(string name, int? value) => new() { [name] = value };
        Action<IRenderedComponent<DynamicComponent>> story = Raise<StoryPropertiesForm>(f => f.OnValidSubmit.InvokeAsync()),
            post = Raise<BlogPostPropertiesForm>(f => f.OnValidSubmit.InvokeAsync()),
            news = Raise<SiteAnnouncementPropertiesForm>(f => f.OnValidSubmit.InvokeAsync()),
            chapter = Raise<ChapterPropertiesForm>(f => f.OnValidSubmit.InvokeAsync());
        return
        [
            new(typeof(StoryEditorPage), id("StoryId", Left), id("StoryId", null), story, "UpdateStoryAsync", a => a.OfType<StoryUpdateDTO>().Single().StoryId),
            new(typeof(StoryEditorPage), id("StoryId", Left), id("StoryId", Shown), story, "UpdateStoryAsync", a => a.OfType<StoryUpdateDTO>().Single().StoryId),
            new(typeof(StoryEditorPage), id("StoryId", null), id("StoryId", Shown), story, "CreateStoryAsync"),
            new(typeof(BlogPostEditorPage), id("BlogPostId", Left), id("BlogPostId", null), post, "UpdateBlogPostAsync", a => a.OfType<UpdateBlogPostDto>().Single().BlogPostId),
            new(typeof(BlogPostEditorPage), id("BlogPostId", Left), id("BlogPostId", Shown), post, "UpdateBlogPostAsync", a => a.OfType<UpdateBlogPostDto>().Single().BlogPostId),
            new(typeof(BlogPostEditorPage), id("BlogPostId", null), id("BlogPostId", Shown), post, "CreateProfileBlogPostAsync"),
            new(typeof(SiteAnnouncementEditorPage), id("BlogPostId", Left), id("BlogPostId", null), news, "UpdateSiteBlogPostAsync", a => a.OfType<UpdateSiteBlogPostDto>().Single().BlogPostId),
            new(typeof(SiteAnnouncementEditorPage), id("BlogPostId", Left), id("BlogPostId", Shown), news, "UpdateSiteBlogPostAsync", a => a.OfType<UpdateSiteBlogPostDto>().Single().BlogPostId),
            new(typeof(SiteAnnouncementEditorPage), id("BlogPostId", null), id("BlogPostId", Shown), news, "CreateSiteBlogPostAsync"),
            new(typeof(GroupBlogPostEditorPage), id("GroupId", Left), id("GroupId", Shown), post, "CreateGroupBlogPostAsync", a => a.OfType<CreateGroupBlogPostDto>().Single().GroupId),
            new(typeof(ChapterEditorPage), id("StoryId", Left), id("StoryId", Shown), chapter, "CreateChapterAsync", a => a.OfType<CreateChapterDto>().Single().StoryId),
        ];
    }

    [Theory]
    [MemberData(nameof(Editors), DisableDiscoveryEnumeration = true)]
    public async Task ASaveWhoseTextComesOnceAnotherEditorIsOpen_GoesToItsOwn_AndLeavesTheAuthorThere(Editor editor)
    {
        foreach (Exception? refusal in new Exception?[] { null, new UnauthorizedAccessException(), new InvalidOperationException("A fault.") })
        {
            await using AnswerDesk desk = new();
            IRenderedComponent<DynamicComponent> cut = desk.Open(editor.Page, editor.From);
            await desk.SettleAsync();
            if (refusal is not null) desk.RefuseNext(editor.Write, refusal);
            JSRuntimeInvocationHandler<string> text = TextOnItsWay(desk);
            editor.Save(cut);
            int asked = text.Invocations.Count;
            AnswerDesk.Move(cut, editor.To);

            text.SetResult("<p>Its text</p>");
            cut.WaitForAssertion(() => desk.Calls.Should().Contain(c => c.StartsWith($"{editor.Write}(")), Soon);
            await desk.SettleAsync();

            text.Invocations.Should().HaveCount(asked, "the browser has no text to give once the page has let its editors go");
            desk.Calls.Where(c => c.StartsWith("Update") || c.StartsWith("Create")).Should().ContainSingle();
            if (editor.Target is { } target) target(desk.Arguments).Should().Be(Left);
            desk.Navigation.History.Should().ContainSingle("the move alone starts a new document").Which.Options.ForceLoad.Should().BeTrue();
            if (refusal is not null)
                desk.Log.Entries.Should().Contain(e => ReferenceEquals(e.Exception, refusal), "no one is shown it");
        }
    }
}
