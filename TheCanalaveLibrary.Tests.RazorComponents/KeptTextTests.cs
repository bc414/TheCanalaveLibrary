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
/// A comment, a recommendation, a new message, a vouch's note or an edit of About me that was being typed was gone once a
/// link, a notification or a step back opened another page (2026-12-30). The browser tab keeps it, as
/// <c>rich-text-editor.test.mjs</c> holds, under the name each box gives it here, and is told what became of it: sent, refused,
/// left without an answer or given up. A reply in Messages is <see cref="MessagesPageTests"/>'.
/// Tier: RazorComponents (bUnit, loose JS interop).
/// </summary>
public class KeptTextTests
{
    private const string Typed = "<p>What was typed</p>";

    /// <param name="Name">What the text is kept under: the member's id and what it is about.</param>
    /// <param name="Write">What <paramref name="Send"/> calls.</param>
    /// <param name="Cancels">Whether the box has a Cancel.</param>
    /// <param name="Creates">Whether <paramref name="Write"/> can end without an answer.</param>
    public sealed record Box(string Name, Type Component, Route Parameters, Act[] Open, Act Send, string Write, bool Cancels = true, bool Creates = true)
    {
        public override string ToString() => Name;
    }

    public static TheoryData<Box> Boxes() => [.. All()];

    private static List<Box> All()
    {
        Route group = new() { ["GroupId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer };
        Route story = new() { ["StoryId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer };
        Act sendMessage = Raise<ComposeConversationModal>(m => m.OnSubmit.InvokeAsync(("Someone", "A subject", Typed)));
        Act recommend = Raise<RecommendationEditor>(e => e.OnSave.InvokeAsync(Typed));
        return
        [
            new("comment:3:Group:7", typeof(CommentSection), group, [], Click("[aria-label='Post Comment']"), "PostGroupCommentAsync", Cancels: false),
            new("comment:3:Chapter:7", typeof(CommentSection), new() { ["ChapterId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer }, [],
                Click("[aria-label='Post Comment']"), "PostChapterCommentAsync", Cancels: false),
            new("comment-reply:3:71", typeof(CommentSection), group, [Raise<CommentItem>(c => c.OnReply.InvokeAsync(c.Comment.CommentId))],
                Click("[aria-label='Reply']"), "PostGroupCommentAsync"),
            new("comment-edit:3:71", typeof(CommentSection), group, [Raise<CommentItem>(c => c.OnEdit.InvokeAsync(c.Comment.CommentId))],
                Click("[aria-label='Save']"), "EditCommentAsync", Creates: false),
            new("recommendation:3:7", typeof(RecommendationSection), story, [Press("Recommend this story")], recommend, "SubmitAsync"),
            new("recommendation-edit:3:71", typeof(RecommendationSection), story, [AcceptedActionReloadTests.Cards(RecommendationStatusEnum.Approved, own: true),
                Raise<RecommendationCard>(c => c.OnEdit.InvokeAsync(c.Rec.RecommendationId))], recommend, "EditAsync", Creates: false),
            new("message:3:", typeof(MessagesPage), [], [Press("New")], sendMessage, "StartConversationAsync"),
            new("vouch:3:7", typeof(VouchButton), new() { ["TargetUserId"] = 7, ["IsFollowing"] = true, ["CurrentUserId"] = AnswerDesk.Viewer },
                [Press("Vouch")], Press("Submit vouch"), "VouchAsync"),
            new("about-me:0", typeof(SettingsPage), [], [], Click("[aria-label='Save profile']"), "UpdateProfileAsync", Cancels: false, Creates: false),
        ];
    }

    [Theory]
    [MemberData(nameof(Boxes), DisableDiscoveryEnumeration = true)]
    public async Task TheTabKeepsWhatIsTyped_UntilTheSiteHasIt_AndIsToldOfEachSendAndItsAnswer(Box box)
    {
        foreach (bool? sent in new bool?[] { true, false, null })
        {
            if (sent is null && !box.Creates) continue;
            await using AnswerDesk desk = new();
            desk.Answers["VouchAsync"] = true;
            IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, box);
            desk.HoldNext(box.Write, sent switch
            {
                true => null,
                false => new SessionExpiredException(),
                null => new UnansweredCreateException(recognized: true),
            });

            box.Send(cut);
            await desk.SettleAsync();
            desk.JSInterop.Invocations["canalaveEditor.sending"].Should().ContainSingle().Which.Arguments.Should().Equal(box.Name, Typed);
            desk.JSInterop.Invocations["canalaveEditor.answered"].Should().BeEmpty();

            await desk.ReleaseAsync();
            desk.JSInterop.Invocations["canalaveEditor.answered"].Should().ContainSingle().Which.Arguments.Should().Equal(box.Name, Typed, sent);
            desk.JSInterop.Invocations["canalaveEditor.store"].Should().BeEmpty("nobody gave it up");
        }
    }

    [Theory]
    [MemberData(nameof(Boxes), DisableDiscoveryEnumeration = true)]
    public async Task ACancel_GivesTheTextUp(Box box)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, box);
        cut.FindAll("button").Count(b => b.TextContent.Trim() == "Cancel").Should().Be(box.Cancels ? 1 : 0);
        if (!box.Cancels) return;

        Press("Cancel")(cut);

        desk.JSInterop.Invocations["canalaveEditor.store"].Should().ContainSingle().Which.Arguments.Should().Equal(box.Name);
        cut.FindComponents<EditorView>().Should().NotContain(e => e.Instance.KeepAs == box.Name);
    }

    private static async Task<IRenderedComponent<DynamicComponent>> OpenAsync(AnswerDesk desk, Box box, KeptText? kept = null)
    {
        desk.JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult(Typed);
        desk.Answers["GetGroupCommentsAsync"] = desk.Answers["GetChapterCommentsAsync"] = new CommentPageDto(
            [new(71, null, AnswerDesk.Viewer, "Someone", null, "<p>Stored</p>", new DateTime(2026, 12, 31), 0, false, false, null)], 1);
        if (kept is not null) desk.JSInterop.Setup<KeptText>("canalaveEditor.start", i => Equals(i.Arguments[^1], box.Name)).SetResult(kept);
        IRenderedComponent<DynamicComponent> cut = desk.Open(box.Component, box.Parameters);
        await desk.SettleAsync();
        foreach (Act open in box.Open) open(cut);
        cut.FindComponents<EditorView>().Should().ContainSingle(e => e.Instance.KeepAs == box.Name);
        return cut;
    }

    private static Box Named(string name) => All().Single(b => b.Name == name);

    // Without its mark the comment would show the story's end to whoever has not read it.
    [Theory]
    [InlineData("comment:3:Chapter:7")]
    [InlineData("comment-edit:3:71")]
    public async Task ACommentsSpoilerMark_ComesBackWithItsText_AndIsSent(string name)
    {
        Box box = Named(name) with { Parameters = Named("comment:3:Chapter:7").Parameters };
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, box, new KeptText(false, false, "True", "False"));

        box.Send(cut);
        await desk.SettleAsync();

        desk.Arguments.Should().ContainSingle(a => (a is PostChapterCommentDto && ((PostChapterCommentDto)a).IsSpoiler)
            || (a is UpdateCommentDto && ((UpdateCommentDto)a).IsSpoiler == true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ANewMessagesRecipientAndSubject_ComeBackWithItsText(bool picked)
    {
        Box box = Named("message:3:");
        string? beside;
        await using (AnswerDesk desk = new())
        {
            IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, box);
            cut.Find("#compose-subject").Input("About the tides");
            cut.Find("[role=dialog] [data-typeahead-input]").Input("Ash"); // last, so that only the name's own letters tell of it
            if (picked) Raise<UserPicker>(p => p.OnUserSelected.InvokeAsync(new UserCardDto(9, "Ash", null, null, [])))(cut);
            beside = (string?)desk.JSInterop.Invocations["canalaveEditor.beside"][^1].Arguments[1];
        }

        await using AnswerDesk later = new();
        IRenderedComponent<DynamicComponent> again = await OpenAsync(later, box, new KeptText(false, false, beside, null));

        IElement? search = again.FindAll("[role=dialog] [data-typeahead-input]").SingleOrDefault();
        search?.GetAttribute("value").Should().Be(picked ? null : "Ash", "a name that nobody picked is no member's");
        (search is null).Should().Be(picked);
        again.Find("#compose-subject").GetAttribute("value").Should().Be("About the tides");
        again.Find("[aria-label='Send']").Click();
        await later.SettleAsync();
        later.Calls.Should().Contain("FindUserByUsernameAsync(Ash)");
        later.Arguments.OfType<StartConversationDto>().Should().ContainSingle().Which.Subject.Should().Be("About the tides");
    }

    // Its text would else stand in the box of a message to somebody else.
    [Fact]
    public async Task ANewMessageThatTheAddressOpensForAMember_IsKeptApartFromTheOthers()
    {
        await using AnswerDesk desk = new();
        desk.Answers["FindUserByUsernameAsync"] = new MessagingParticipantDto(9, "Ash", "/a.png");
        desk.Navigation.NavigateTo("/messages?ComposeForUsername=Ash");

        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(MessagesPage), new Route());
        await desk.SettleAsync();

        cut.FindComponents<EditorView>().Should().Contain(e => e.Instance.KeepAs == "message:3:9");
    }

    [Fact]
    public async Task ANoteThatAVouchGivenElsewhereKeptOut_IsStillKept()
    {
        await using AnswerDesk desk = new();
        desk.Answers["VouchAsync"] = false;
        Box box = Named("vouch:3:7");
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, box);

        box.Send(cut);
        await desk.SettleAsync();

        desk.JSInterop.Invocations["canalaveEditor.answered"].Should().ContainSingle().Which.Arguments.Should().Equal(box.Name, Typed, false);
    }

    [Fact]
    public async Task AnUnsavedAboutMe_IsSaidToBeOne_WithItsTagline_UntilItIsSaved()
    {
        await using AnswerDesk desk = new();
        Box box = Named("about-me:0");
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, box, new KeptText(false, false, "A new tagline", ""));
        cut.Find("[role=alert]").TextContent.Should().Contain("This box and the tagline have").And.Contain("have not saved");

        desk.HoldNext(box.Write, new SessionExpiredException());
        box.Send(cut);
        await desk.SettleAsync();
        await desk.ReleaseAsync();
        cut.FindAll("[role=alert]").Should().HaveCount(2, "a refused save leaves the box as it was");

        desk.Arguments.Clear();
        box.Send(cut);
        await desk.SettleAsync();

        desk.Arguments.OfType<UpdateProfileDto>().Should().Equal(new UpdateProfileDto("A new tagline", Typed));
        cut.FindAll("[role=alert]").Should().ContainSingle().Which.TextContent.Trim().Should().Be("Profile saved.");

        cut.Find("#tagline").Change("");
        desk.JSInterop.Invocations["canalaveEditor.beside"][^1].Arguments.Skip(1).Should().Equal("", "A new tagline");
    }
}
