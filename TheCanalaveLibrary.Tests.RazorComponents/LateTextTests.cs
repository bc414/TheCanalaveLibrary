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
/// <c>LateTextTests</c> finds a page that asks where it is only then. The press itself can come once the box has gone, since
/// the browser shows it until it has the answer to the click before, and Blazor drops it then: a reply was never sent and
/// nobody was told (2026-12-30). Those cases have the browser say so of a box that is left. Tier: RazorComponents (bUnit).
/// </summary>
public class LateTextTests
{
    private const int Left = 6, Shown = 7;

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
    public async Task AReplysRefusal_OnceAnotherConversationIsOpen_SaysWhichItIsAbout_GivesItsTextBack_AndChangesNothingThere(bool beforeTheText)
    {
        foreach (Exception refusal in new Exception[] { new SessionExpiredException(), new KeyNotFoundException(), new InvalidOperationException("A fault."), new UnansweredCreateException(recognized: false) })
        {
            await using AnswerDesk desk = new();
            (IRenderedComponent<DynamicComponent> cut, ConversationThreadDto left) = await SendAndMoveOnAsync(desk, beforeTheText, refusal);

            IRenderedComponent<NoticeDialog> notice = cut.FindComponents<NoticeDialog>().Single(n => n.Instance.Title == "Your reply");
            notice.Find("[role=alert]").TextContent.Trim().Should()
                .StartWith($"Your reply to {left.OtherParticipant!.Username} in \"{left.Subject}\" {(refusal is UnansweredCreateException ? "may have been" : "was not")} sent. {ExceptionPresenter.GetUserMessage(refusal)}");
            notice.SignInLinks().Should().Be(refusal is SessionExpiredException ? 1 : 0);
            notice.FindComponent<RichTextView>().Instance.HtmlContent.Should().Be("<p>A reply</p>");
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
            cut.WaitForAssertion(() => desk.Held.Should().NotBeNull());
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

        cut.WaitForAssertion(() => desk.Calls.Should().Contain("FindUserByUsernameAsync(Picked)"));
    }

    // The composer hands the text on: the page alone knows that the dialog was given up, since a press beside it does that too.
    [Fact]
    public async Task ANewMessagePressedOnceItsDialogWasCancelled_IsNotSent()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(MessagesPage), new Route());
        await desk.SettleAsync();
        Press("New")(cut);
        Raise<UserPicker>(p => p.OnUserSelected.InvokeAsync(new UserCardDto(9, "Picked", null, null, [])))(cut);
        JSRuntimeInvocationHandler<string> late = PressedLate(desk);

        cut.Find("[role=dialog] [aria-label='Cancel']").Click();
        await desk.SettleAsync();

        late.Invocations.Should().ContainSingle();
        desk.Calls.Should().NotContain(c => c.StartsWith("FindUserByUsernameAsync(") || c.StartsWith("StartConversationAsync("));
        cut.FindAll("[role=dialog], [role=alert]").Should().BeEmpty();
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
            .Which.Should().BeEquivalentTo(new UpdateCommentDto { CommentId = first.CommentId, CommentText = "<p>Edited</p>", IsSpoiler = true }));
        await desk.SettleAsync();

        cut.FindAll(opensAReply ? "[aria-label='Reply']" : "[aria-label='Save']").Should().ContainSingle("its box is still open");
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    private static JSRuntimeInvocationHandler<string> PressedLate(AnswerDesk desk)
    {
        JSRuntimeInvocationHandler<string> asked = desk.JSInterop.Setup<string>("canalaveEditor.pressedLate", _ => true);
        asked.SetResult("<p>Typed</p>");
        return asked;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReplyPressedOnceItsConversationWasLeft_GoesToThatOne_OrIsGivenBack(bool refused)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(MessagesPage), new Route { ["ConversationId"] = Left });
        await desk.SettleAsync();
        ConversationThreadDto left = cut.FindComponent<MessageThread>().Instance.Thread!;
        if (refused) desk.RefuseNext("SendMessageAsync", new SessionExpiredException());
        PressedLate(desk);

        AnswerDesk.Move(cut, new Route { ["ConversationId"] = Shown });
        await desk.SettleAsync();

        desk.Calls.Where(c => c.StartsWith("SendMessageAsync(")).Should().Equal($"SendMessageAsync({left.ConversationId}, <p>Typed</p>)");
        GivenBack(cut).Should().HaveCount(refused ? 1 : 0);
        if (refused)
            cut.Find("[role=dialog] [role=alert]").TextContent.Should().Contain($"Your reply to {left.OtherParticipant!.Username} in \"{left.Subject}\" was not sent.");
        else
            AnswerDesk.Shows(cut).Should().Be(await OpenedAloneAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACommentPressedOnceAnotherBoxWasOpened_IsSavedToItsOwn_AndLeavesTheOpenBox(bool edit)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CommentSection), Chapter);
        await desk.SettleAsync();
        CommentDto first = cut.FindComponents<CommentItem>()[0].Instance.Comment;
        (edit ? Edit(0) : Reply(0))(cut);
        if (edit) cut.Find("input[type=checkbox]").Change(true);
        PressedLate(desk);

        (edit ? Edit(1) : Reply(1))(cut);
        await desk.SettleAsync();

        if (edit)
            desk.Arguments.OfType<UpdateCommentDto>().Should().ContainSingle()
                .Which.Should().BeEquivalentTo(new UpdateCommentDto { CommentId = first.CommentId, CommentText = "<p>Typed</p>", IsSpoiler = true });
        else
            desk.Arguments.OfType<PostChapterCommentDto>().Should().ContainSingle()
                .Which.Should().BeEquivalentTo(new PostChapterCommentDto { ChapterId = 7, ParentCommentId = first.CommentId, CommentText = "<p>Typed</p>" });
        cut.FindComponents<CommentEditor>().Should().HaveCount(2, "what is typed in the other box is not yet sent");
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    // Given up, given back with the page that was turned, or posted by a press before this one.
    [Theory]
    [InlineData("Cancel", 0, 0, 1)]
    [InlineData("a turned page", 0, 1, 1)]
    [InlineData("its own answer", 1, 0, 0)]
    public async Task AReplyPressedOnceItsBoxIsDoneWith_IsNotPostedForThat(string closedBy, int posted, int givenBack, int asked)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CommentSection), Chapter);
        await desk.SettleAsync();
        Reply(0)(cut);
        TextOnItsWay(desk).SetResult("<p>Typed</p>");
        JSRuntimeInvocationHandler<string> late = PressedLate(desk);

        if (closedBy == "a turned page") Raise<PaginationControls>(p => p.OnPageChanged.InvokeAsync(2))(cut);
        else cut.Find($"[aria-label='{(closedBy == "Cancel" ? "Cancel" : "Reply")}']").Click();
        await desk.SettleAsync();

        cut.FindComponents<CommentEditor>().Should().ContainSingle("a new comment's is left");
        late.Invocations.Should().HaveCount(asked);
        desk.Calls.Where(c => c.StartsWith("PostChapterCommentAsync(")).Should().HaveCount(posted);
        GivenBack(cut).Should().HaveCount(givenBack);
    }

    [Theory]
    [InlineData("Post Comment", "PostChapterCommentAsync")]
    [InlineData("Submit Recommendation", "SubmitAsync")]
    [InlineData("Save Changes", "EditAsync")]
    public async Task ATextPressedOnceItsPageWasLeft_IsSent(string button, string write)
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, _) = await OpenABoxAsync(desk, button);
        PressedLate(desk);

        cut.Render(p => p.Add(c => c.Type, typeof(ReadFailure)).Add(c => c.Parameters, null));
        await desk.SettleAsync();

        desk.Calls.Should().ContainSingle(c => c.StartsWith($"{write}("));
        desk.Arguments.Select(a => a is PostChapterCommentDto comment ? comment.CommentText : a?.ToString()).Should().Contain(a => a!.Contains("<p>Typed</p>"));
        desk.JSInterop.Invocations["canalaveEditor.loadHtml"].Should().BeEmpty("a box that has gone is not emptied");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ANewRecommendationPressedOnceItsBoxHasGone_IsGivenBack_UnlessItWasCancelled(bool cancelled)
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, _) = await OpenABoxAsync(desk, "Submit Recommendation");
        AcceptedActionReloadTests.Cards(RecommendationStatusEnum.Approved, own: true)(cut);
        PressedLate(desk);

        if (cancelled) cut.Find("[aria-label='Cancel']").Click();
        else Raise<RecommendationCard>(c => c.OnEdit.InvokeAsync(c.Rec.RecommendationId))(cut);
        await desk.SettleAsync();

        GivenBack(cut).Should().HaveCount(cancelled ? 0 : 1);
        desk.Calls.Should().NotContain(c => c.StartsWith("SubmitAsync"));
    }

    [Fact]
    public async Task ANewRecommendationPressedAsItsStoryGoes_IsGivenBackWithTheStoryAlone()
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, _) = await OpenABoxAsync(desk, "Submit Recommendation");
        TextOnItsWay(desk).SetResult("<p>Typed</p>");
        JSRuntimeInvocationHandler<string> late = PressedLate(desk);

        AnswerDesk.Move(cut, new Route { ["StoryId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer, ["StoryGone"] = true });
        await desk.SettleAsync();

        late.Invocations.Should().ContainSingle();
        GivenBack(cut).Should().ContainSingle();
        cut.FindAll("[role=dialog] [role=alert]").Should().ContainSingle()
            .Which.TextContent.Trim().Should().Be("Your recommendation was not submitted. The story is no longer here.");
        desk.Calls.Should().NotContain(c => c.StartsWith("SubmitAsync"));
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
        cut.WaitForAssertion(() => cut.Find("[role=alert]").TextContent.Should().Contain($"{notSaved} Something else was still being saved."));
        await desk.ReleaseAsync();
        desk.Arguments.OfType<UpdateCommentDto>().Should().BeEmpty();
        cut.Find("[role=alert]").TextContent.Should().Contain(notSaved, "the other save's answer says nothing of it");
        cut.Find("[role=dialog]").InnerHtml.Should().Contain("<p>Typed</p>");
    }

    /// <summary>What a comment's box is left for while its save is on its way.</summary>
    public enum Leaving { AnotherBox, TheSameBoxAnew, AnotherPage }

    [Theory]
    [InlineData(true, Leaving.AnotherBox)]
    [InlineData(true, Leaving.TheSameBoxAnew)]
    [InlineData(true, Leaving.AnotherPage)]
    [InlineData(false, Leaving.AnotherBox)]
    [InlineData(false, Leaving.TheSameBoxAnew)]
    [InlineData(false, Leaving.AnotherPage)]
    public async Task ACommentsRefusal_OnceItsBoxHasGone_SaysWhichItIsAbout_AndGivesItsTextBack(bool edit, Leaving leaving)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CommentSection), Chapter);
        await desk.SettleAsync();
        CommentDto first = cut.FindComponents<CommentItem>()[0].Instance.Comment;
        (edit ? Edit(0) : Reply(0))(cut);
        TextOnItsWay(desk).SetResult("<p>Typed</p>");
        desk.HoldNext(edit ? "EditCommentAsync" : "PostChapterCommentAsync", new SessionExpiredException());
        cut.Find(edit ? "[aria-label='Save']" : "[aria-label='Reply']").Click();
        desk.Held.Should().NotBeNull();
        Action<IRenderedComponent<DynamicComponent>> turn(int page) => Raise<PaginationControls>(p => p.OnPageChanged.InvokeAsync(page));
        if (leaving == Leaving.AnotherPage) turn(2)(cut);
        else (edit ? Edit(1) : Reply(1))(cut);
        if (leaving == Leaving.TheSameBoxAnew) (edit ? Edit(0) : Reply(0))(cut);
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        string notSaved = edit ? $"Your edit of \"{first.CommentText}\" was not saved." : $"Your reply to {first.AuthorUsername} was not posted.";
        cut.FindAll("[role=alert]").Should().ContainSingle("it is not the open box's")
            .Which.TextContent.Should().Contain($"{notSaved} {new SessionExpiredException().Message}");
        cut.Find("[role=dialog]").InnerHtml.Should().Contain("<p>Typed</p>");
        if (leaving == Leaving.AnotherPage)
        {
            turn(1)(cut);
            await desk.SettleAsync();
        }
        cut.FindComponents<CommentEditor>().Should().HaveCount(leaving == Leaving.AnotherPage ? 1 : 2, "the page came back without the box, whose text is gone");
    }

    [Fact]
    public async Task AReplyWithoutAnAnswer_OnceItsBoxHasGone_IsNotSaidToHaveFailed()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CommentSection), Chapter);
        await desk.SettleAsync();
        CommentDto first = cut.FindComponents<CommentItem>()[0].Instance.Comment;
        Reply(0)(cut);
        TextOnItsWay(desk).SetResult("<p>Typed</p>");
        desk.HoldNext("PostChapterCommentAsync", new UnansweredCreateException(recognized: true));
        cut.Find("[aria-label='Reply']").Click();
        Reply(1)(cut);
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        cut.Find("[role=alert]").TextContent.Should().Contain($"Your reply to {first.AuthorUsername} may have been posted. No answer came back");
        cut.Find("[role=dialog]").InnerHtml.Should().Contain("<p>Typed</p>");
    }

    [Fact]
    public async Task AReplyAccepted_LeavesTheBoxOpenedAnewForItsComment()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CommentSection), Chapter);
        await desk.SettleAsync();
        Reply(0)(cut);
        TextOnItsWay(desk).SetResult("<p>Typed</p>");
        desk.HoldNext("PostChapterCommentAsync");
        cut.Find("[aria-label='Reply']").Click();
        Reply(1)(cut);
        Reply(0)(cut);

        await desk.ReleaseAsync();

        cut.FindComponents<CommentEditor>().Should().HaveCount(2, "what is typed in it is not yet sent");
    }

    // A like refused since its comment is gone has the comments read again.
    private static async Task CommentsReadAgainAsync(AnswerDesk desk, IRenderedComponent<DynamicComponent> cut, params CommentDto[] read)
    {
        desk.Answers["GetChapterCommentsAsync"] = new CommentPageDto(read, read.Length);
        desk.RefuseNext("SetLikeAsync", new KeyNotFoundException());
        RaiseNth<CommentItem>(1, c => c.OnToggleLike.InvokeAsync((c.Comment.CommentId, !c.Comment.IsLikedByCurrentUser)))(cut);
        await desk.SettleAsync();
        cut.FindComponents<CommentItem>().Should().HaveCount(read.Length);
    }

    private static IEnumerable<string> GivenBack(IRenderedComponent<DynamicComponent> cut) =>
        cut.FindAll("[role=dialog] p").Select(p => p.TextContent).Where(p => p.StartsWith("Typed"));

    [Theory]
    [InlineData(true, "Typed")]
    [InlineData(false, "Typed")]
    [InlineData(false, "")]
    public async Task ACommentsBox_WhoseCommentIsNoLongerThere_GivesBackWhatIsTypedInIt(bool edit, string typed)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CommentSection), Chapter);
        await desk.SettleAsync();
        CommentDto[] all = [.. cut.FindComponents<CommentItem>().Select(c => c.Instance.Comment)];
        (edit ? Edit(0) : Reply(0))(cut);
        TextOnItsWay(desk).SetResult($"<p>{typed}</p>");

        await CommentsReadAgainAsync(desk, cut, all[1]);

        cut.FindComponents<CommentEditor>().Should().ContainSingle("a new comment's is left");
        cut.FindAll("[role=dialog] [role=alert]").Select(a => a.TextContent.Trim()).Should().Equal(typed == "" ? []
            : [$"{(edit ? $"Your edit of \"{all[0].CommentText}\" was not saved." : $"Your reply to {all[0].AuthorUsername} was not posted.")} The comment is gone or has moved."]);
        GivenBack(cut).Should().HaveCount(typed == "" ? 0 : 1);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ACommentsBox_StillOpenWhenAnotherPageIsThere_GivesBackWhatIsTypedInIt(bool edit, bool openedSinceTheTurn)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CommentSection), Chapter);
        await desk.SettleAsync();
        CommentDto first = cut.FindComponents<CommentItem>()[0].Instance.Comment;
        TextOnItsWay(desk).SetResult("<p>Typed</p>");
        Action<IRenderedComponent<DynamicComponent>> open = edit ? Edit(0) : Reply(0);
        if (!openedSinceTheTurn) open(cut);
        Raise<PaginationControls>(p => p.OnPageChanged.InvokeAsync(2))(cut);
        if (openedSinceTheTurn) open(cut);
        cut.FindComponents<CommentEditor>().Should().HaveCount(2, "the page is still on its way");

        await desk.SettleAsync();

        cut.FindComponents<CommentEditor>().Should().ContainSingle();
        GivenBack(cut).Should().ContainSingle();
        cut.Find("[role=dialog] [role=alert]").TextContent.Trim().Should().Be(
            $"{(edit ? $"Your edit of \"{first.CommentText}\" was not saved." : $"Your reply to {first.AuthorUsername} was not posted.")} The comment is on another page.");
    }

    // The comment it answered is deleted: it stands alone from then on, in another place, where a box would open anew.
    [Fact]
    public async Task AReplysEdit_OnceItStandsAlone_IsGivenBack()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CommentSection), Chapter);
        await desk.SettleAsync();
        CommentDto[] all = [.. cut.FindComponents<CommentItem>().Select(c => c.Instance.Comment)];
        CommentDto reply = all[1] with { ParentCommentId = all[0].CommentId };
        await CommentsReadAgainAsync(desk, cut, all[0], reply);
        Edit(1)(cut);
        TextOnItsWay(desk).SetResult("<p>Typed</p>");
        await CommentsReadAgainAsync(desk, cut, all[0], reply);
        cut.FindComponents<CommentEditor>().Should().HaveCount(2, "nothing has moved");

        await CommentsReadAgainAsync(desk, cut, all[1]);

        cut.FindComponents<CommentEditor>().Should().ContainSingle();
        GivenBack(cut).Should().ContainSingle();
    }

    // Deleted elsewhere while its edit is on its way, whose box was opened anew: both texts go with it.
    [Fact]
    public async Task ACommentsEditRefused_OnceItIsGone_GivesBackWhatWasTypedSinceToo()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CommentSection), Chapter);
        await desk.SettleAsync();
        Edit(0)(cut);
        TextOnItsWay(desk).SetResult("<p>Typed since</p>");
        desk.HoldNext("EditCommentAsync", new KeyNotFoundException());
        Raise<CommentEditor>(e => e.OnSave.InvokeAsync("<p>Typed</p>"))(cut);
        Edit(1)(cut);
        Edit(0)(cut);
        desk.Answers["GetChapterCommentsAsync"] = new CommentPageDto([], 0);

        await desk.ReleaseAsync();

        cut.FindComponents<CommentEditor>().Should().ContainSingle();
        GivenBack(cut).Should().BeEquivalentTo("Typed", "Typed since");
    }

    // Its box goes with its comment while the browser is still asked for the text, which is sent and refused all the same.
    [Fact]
    public async Task ACommentsEdit_WhosePressIsOnItsWay_IsGivenBackOnce()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CommentSection), Chapter);
        await desk.SettleAsync();
        CommentDto second = cut.FindComponents<CommentItem>()[1].Instance.Comment;
        Edit(0)(cut);
        JSRuntimeInvocationHandler<string> text = TextOnItsWay(desk);
        cut.Find("[aria-label='Save']").Click();
        await CommentsReadAgainAsync(desk, cut, second);
        desk.RefuseNext("EditCommentAsync", new KeyNotFoundException());

        text.SetResult("<p>Typed</p>");
        cut.WaitForAssertion(() => desk.Calls.Should().Contain(c => c.StartsWith("EditCommentAsync")));
        await desk.SettleAsync();

        GivenBack(cut).Should().ContainSingle();
    }

    private static async Task<(IRenderedComponent<DynamicComponent> Cut, Action<IRenderedComponent<DynamicComponent>> Open)> OpenABoxAsync(AnswerDesk desk, string button)
    {
        bool recommends = button is "Submit Recommendation" or "Save Changes";
        IRenderedComponent<DynamicComponent> cut = recommends
            ? desk.Open(typeof(RecommendationSection), new Route { ["StoryId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer })
            : desk.Open(typeof(CommentSection), Chapter);
        await desk.SettleAsync();
        if (button == "Save Changes") AcceptedActionReloadTests.Cards(RecommendationStatusEnum.Approved, own: true)(cut);
        Action<IRenderedComponent<DynamicComponent>> open = button switch
        {
            "Save" => Edit(0),
            "Reply" => Reply(0),
            "Post Comment" => _ => { }, // always open
            "Save Changes" => Raise<RecommendationCard>(c => c.OnEdit.InvokeAsync(c.Rec.RecommendationId)),
            _ => Press("Recommend this story")
        };
        open(cut);
        return (cut, open);
    }

    // The box opened anew is another one, without the text that was typed in the first.
    [Theory]
    [InlineData("Submit Recommendation", "Your recommendation was not submitted.")]
    [InlineData("Submit Recommendation", "Your recommendation may have been submitted.", true)]
    [InlineData("Save Changes", "Your edit was not saved.")]
    public async Task ARecommendationsRefusal_OnceItsBoxWasCancelledAndOpenedAnew_GivesItsTextBack(string button, string notSaved, bool answerLost = false)
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, Action<IRenderedComponent<DynamicComponent>> open) = await OpenABoxAsync(desk, button);
        TextOnItsWay(desk).SetResult("<p>Typed</p>");
        Exception refusal = answerLost ? new UnansweredCreateException(recognized: true) : new SessionExpiredException();
        desk.HoldNext(button == "Save Changes" ? "EditAsync" : "SubmitAsync", refusal);
        AsStillEnabled(cut);
        IElement cancel = cut.Find("[aria-label='Cancel']");
        cut.Find($"[aria-label='{button}']").Click();
        desk.Held.Should().NotBeNull();
        cancel.Click();
        open(cut);

        await desk.ReleaseAsync();

        cut.FindAll("[role=alert]").Should().ContainSingle("it is not the open box's")
            .Which.TextContent.Should().Contain($"{notSaved} {refusal.Message}");
        cut.Find("[role=dialog]").InnerHtml.Should().Contain("<p>Typed</p>").And.NotContain("Not saved", "it may have been");
        cut.FindComponents<RecommendationEditor>().Should().ContainSingle();
    }

    // Another action's reload finds the recommendation deleted elsewhere while the save is on its way.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARecommendationsRefusal_OnceAReloadHasTakenItsCardAway_GivesTheTextBack(bool edit)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(RecommendationSection), AcceptedActionReloadTests.AuthorsRecs);
        await desk.SettleAsync();
        AcceptedActionReloadTests.Cards(RecommendationStatusEnum.Approved, own: edit)(cut);
        desk.HoldNext(edit ? "EditAsync" : "RequestRevisionAsync", new SessionExpiredException());
        if (edit)
        {
            Raise<RecommendationCard>(c => c.OnEdit.InvokeAsync(c.Rec.RecommendationId))(cut);
            Raise<RecommendationEditor>(e => e.OnSave.InvokeAsync("<p>Typed</p>"))(cut);
        }
        else
        {
            Raise<RecommendationCard>(c => c.OnRequestRevision.InvokeAsync(c.Rec))(cut);
            cut.Find("textarea").Input("Typed");
            Press("Send revision request")(cut);
        }
        desk.Held.Should().NotBeNull();
        desk.Answers["GetForStoryAsync"] = new List<RecommendationDto>();
        AcceptedActionReloadTests.Highlight(0)(cut);
        await desk.SettleAsync();
        cut.FindComponents<RecommendationCard>().Should().BeEmpty();

        await desk.ReleaseAsync();

        cut.FindAll("[role=dialog] p").Should().Contain(p => p.TextContent == "Typed");
        cut.FindAll("[role=dialog] [role=alert]").Should().ContainSingle("what is on its way is given back by its refusal alone");
    }

    [Fact]
    public async Task ARecommendationsEditAccepted_LeavesTheBoxOpenedAnew()
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, Action<IRenderedComponent<DynamicComponent>> open) = await OpenABoxAsync(desk, "Save Changes");
        desk.HoldNext("EditAsync");
        Raise<RecommendationEditor>(e => e.OnSave.InvokeAsync("<p>Typed</p>"))(cut);
        Raise<RecommendationEditor>(e => e.OnCancel.InvokeAsync())(cut);
        open(cut);

        await desk.ReleaseAsync();

        cut.FindComponents<RecommendationEditor>().Should().ContainSingle("what is typed in it is not yet sent");
    }

    // The member deleted it while its edit was on its way and writes a new one, or the story's author removed it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARecommendationsEditRefused_OnceItIsGone_LeavesTheBoxOpenedSince(bool deleted)
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, Action<IRenderedComponent<DynamicComponent>> open) = await OpenABoxAsync(desk, "Save Changes");
        desk.HoldNext("EditAsync", deleted ? new KeyNotFoundException() : new UnauthorizedAccessException());
        Raise<RecommendationEditor>(e => e.OnSave.InvokeAsync("<p>Typed</p>"))(cut);
        List<RecommendationDto> listed = cut.FindComponent<RecommendationSection>().Instance.Recs!;
        desk.Answers["GetForStoryAsync"] = deleted ? [] : listed.ConvertAll(r => r with { Status = RecommendationStatusEnum.Rejected });
        if (deleted)
        {
            Raise<RecommendationCard>(c => c.OnDelete.InvokeAsync(c.Rec.RecommendationId))(cut);
            cut.FindComponents<ConfirmDialog>().Single(d => d.Instance.IsOpen).FindButton("Delete").Click();
            await desk.SettleAsync();
            Press("Recommend this story")(cut);
        }
        else
        {
            Raise<RecommendationEditor>(e => e.OnCancel.InvokeAsync())(cut);
            open(cut);
        }

        await desk.ReleaseAsync();

        cut.Find("[role=dialog]").InnerHtml.Should().Contain("<p>Typed</p>");
        cut.FindComponents<RecommendationEditor>().Should().ContainSingle("what is typed in it is not yet sent")
            .Which.Instance.SaveLabel.Should().Be(deleted ? "Submit Recommendation" : "Save Changes");
    }

    // The submission was stored, by this press or by another tab, and a refused like has the list read again before the answer.
    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task ARecommendationsAnswer_LeavesTheBoxOpenedSince(bool anew, bool accepted)
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, Action<IRenderedComponent<DynamicComponent>> open) = await OpenABoxAsync(desk, "Submit Recommendation");
        desk.HoldNext("SubmitAsync", accepted ? null : new RecommendationValidationException(["You have already submitted one."]));
        Raise<RecommendationEditor>(e => e.OnSave.InvokeAsync("<p>Typed</p>"))(cut);
        if (anew)
        {
            Raise<RecommendationEditor>(e => e.OnCancel.InvokeAsync())(cut);
            open(cut);
        }
        await ReadAgainAsync(desk, cut, [Rec]);
        if (!anew) Raise<RecommendationCard>(c => c.OnEdit.InvokeAsync(c.Rec.RecommendationId))(cut);
        RecommendationEditor since = cut.FindComponent<RecommendationEditor>().Instance;
        since.SaveLabel.Should().Be(anew ? "Submit Recommendation" : "Save Changes");

        await desk.ReleaseAsync();

        cut.FindComponents<RecommendationEditor>().Should().ContainSingle().Which.Instance.Should().BeSameAs(since, "what is typed in it is not yet sent");
        cut.FindAll("[role=dialog] p").Select(p => p.TextContent).Where(p => p == "Typed").Should().HaveCount(accepted ? 0 : 1);
    }

    // The writer has one listed already, whose edit they open before the browser has handed the new one's text over.
    [Fact]
    public async Task ANewRecommendation_WhoseTextComesOnceAnEditWasOpened_IsGivenBack_AndNotSent()
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, _) = await OpenABoxAsync(desk, "Submit Recommendation");
        AcceptedActionReloadTests.Cards(RecommendationStatusEnum.Approved, own: true)(cut);
        JSRuntimeInvocationHandler<string> text = TextOnItsWay(desk);
        AsStillEnabled(cut);
        cut.Find("[aria-label='Submit Recommendation']").Click();
        Raise<RecommendationCard>(c => c.OnEdit.InvokeAsync(c.Rec.RecommendationId))(cut);

        text.SetResult("<p>Typed</p>");

        cut.WaitForAssertion(() => GivenBack(cut).Should().ContainSingle());
        cut.Find("[role=dialog] [role=alert]").TextContent.Should().Contain("Your recommendation was not submitted.");
        desk.Calls.Should().NotContain(c => c.StartsWith("SubmitAsync"));
        cut.FindComponent<RecommendationEditor>().Instance.SaveLabel.Should().Be("Save Changes");
    }

    // A like refused since its recommendation is gone has the list read again.
    private static async Task ReadAgainAsync(AnswerDesk desk, IRenderedComponent<DynamicComponent> cut, List<RecommendationDto> read)
    {
        AcceptedActionReloadTests.Cards(RecommendationStatusEnum.Approved)(cut);
        desk.Answers["GetForStoryAsync"] = read;
        desk.RefuseNext("SetLikeAsync", new KeyNotFoundException());
        Raise<RecommendationCard>(c => c.OnLike.InvokeAsync((c.Rec.RecommendationId, !c.Rec.IsLikedByCurrentUser)))(cut);
        await desk.SettleAsync();
        cut.FindComponents<RecommendationCard>().Should().HaveCount(read.Count);
    }

    [Theory]
    [InlineData("Submit Recommendation", false)]
    [InlineData("Save Changes", false)]
    [InlineData("Save Changes", true)]
    public async Task ARecommendationBeingTyped_StaysOrIsGivenBack_OnceAReloadFindsItsPlaceTakenOrGone(string button, bool refused)
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, _) = await OpenABoxAsync(desk, button);
        TextOnItsWay(desk).SetResult("<p>Typed</p>");
        bool edits = button == "Save Changes";
        if (refused)
        {
            desk.RefuseNext("EditAsync", new SessionExpiredException());
            Raise<RecommendationEditor>(e => e.OnSave.InvokeAsync("<p>Typed</p>"))(cut);
            await desk.SettleAsync();
        }

        await ReadAgainAsync(desk, cut, edits ? [] : [Rec]);

        cut.FindComponents<RecommendationEditor>().Should().HaveCount(edits ? 0 : 1);
        cut.FindAll("[role=dialog] p").Select(p => p.TextContent).Where(p => p == "Typed").Should().HaveCount(edits ? 1 : 0);
        if (edits) return;
        desk.RefuseNext("SubmitAsync", new SessionExpiredException());
        Raise<RecommendationEditor>(e => e.OnSave.InvokeAsync("<p>Typed</p>"))(cut);
        await desk.SettleAsync();
        cut.FindComponents<RecommendationEditor>().Should().ContainSingle();
        cut.FindAll("[role=alert]").Should().ContainSingle();
        cut.FindAll("[role=dialog]").Should().BeEmpty("the box still holds the text");
    }

    // Deleted elsewhere while its edit is on its way, whose box was opened anew: both texts go with it.
    [Fact]
    public async Task ARecommendationsEditRefused_OnceItIsGone_GivesBackWhatWasTypedSinceToo()
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, Action<IRenderedComponent<DynamicComponent>> open) = await OpenABoxAsync(desk, "Save Changes");
        TextOnItsWay(desk).SetResult("<p>Typed since</p>");
        desk.HoldNext("EditAsync", new KeyNotFoundException());
        Raise<RecommendationEditor>(e => e.OnSave.InvokeAsync("<p>Typed</p>"))(cut);
        Raise<RecommendationEditor>(e => e.OnCancel.InvokeAsync())(cut);
        open(cut);
        desk.Answers["GetForStoryAsync"] = new List<RecommendationDto>();

        await desk.ReleaseAsync();

        cut.FindComponents<RecommendationEditor>().Should().BeEmpty();
        cut.FindAll("[role=dialog] p").Select(p => p.TextContent).Should().Contain(["Typed", "Typed since"]);
    }

    // Another action's reload finds the recommendation gone while the note below it is being typed, was refused and is still
    // there, or is on its way with more typed since.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task ARevisionNoteBeingTyped_IsGivenBack_OnceItsRecommendationIsGone(bool sent, bool refused)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(RecommendationSection), AcceptedActionReloadTests.AuthorsRecs);
        await desk.SettleAsync();
        AcceptedActionReloadTests.Cards(RecommendationStatusEnum.Approved)(cut);
        Raise<RecommendationCard>(c => c.OnRequestRevision.InvokeAsync(c.Rec))(cut);
        cut.Find("textarea").Input("Typed");
        if (sent)
        {
            desk.HoldNext("RequestRevisionAsync", new KeyNotFoundException());
            Press("Send revision request")(cut);
            cut.Find("textarea").Input("Typed since");
        }
        if (refused)
        {
            desk.RefuseNext("RequestRevisionAsync", new SessionExpiredException());
            Press("Send revision request")(cut);
            await desk.SettleAsync();
        }
        desk.Answers["GetForStoryAsync"] = new List<RecommendationDto>();

        AcceptedActionReloadTests.Highlight(0)(cut);
        await desk.SettleAsync();

        cut.FindComponents<RecommendationCard>().Should().BeEmpty();
        GivenBack(cut).Should().Equal(sent ? "Typed since" : "Typed");
        if (!sent) return;
        await desk.ReleaseAsync();
        GivenBack(cut).Should().BeEquivalentTo("Typed since", "Typed");
    }

    [Fact]
    public async Task ARecommendationsEdit_GoesWithTheRecommendationItsWriterDeletes()
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, _) = await OpenABoxAsync(desk, "Save Changes");
        desk.Answers["GetForStoryAsync"] = new List<RecommendationDto>();
        Raise<RecommendationCard>(c => c.OnDelete.InvokeAsync(c.Rec.RecommendationId))(cut);

        cut.FindComponents<ConfirmDialog>().Single(d => d.Instance.IsOpen).FindButton("Delete").Click();
        await desk.SettleAsync();

        cut.FindComponents<RecommendationEditor>().Should().BeEmpty();
        cut.FindAll("[role=dialog]").Should().BeEmpty();
    }

    [Theory]
    [InlineData("Save", false)]
    [InlineData("Reply", false)]
    [InlineData("Submit Recommendation", false)]
    [InlineData("Save Changes", false)]
    [InlineData("Save", true)]
    [InlineData("Reply", true)]
    [InlineData("Submit Recommendation", true)]
    [InlineData("Save Changes", true)]
    public async Task ACancelPressedBeforeTheTextHasCome_SendsNothing(string button, bool openedAnew)
    {
        await using AnswerDesk desk = new();
        (IRenderedComponent<DynamicComponent> cut, Action<IRenderedComponent<DynamicComponent>> open) = await OpenABoxAsync(desk, button);
        JSRuntimeInvocationHandler<string> text = TextOnItsWay(desk);
        AsStillEnabled(cut); // a recommendation is too short to be sent until its text has been read
        IElement cancel = cut.Find("[aria-label='Cancel']"); // as the browser still has it after the press, not disabled
        cut.Find($"[aria-label='{button}']").Click();
        cancel.Click();
        if (openedAnew) open(cut);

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
            cut.WaitForAssertion(() => desk.Calls.Should().Contain(c => c.StartsWith($"{editor.Write}(")));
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
