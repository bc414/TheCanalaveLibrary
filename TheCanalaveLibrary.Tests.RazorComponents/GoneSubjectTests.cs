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
/// A page whose own story, post, chapter, group, profile's wall, series or poll is deleted, hidden or closed while it is shown
/// kept offering what the refusal had just said was gone (2026-12-23). After a refusal it now says so in place, beside the
/// refusal, offers nothing that needs it, and gives back or keeps what is typed; a refusal that is about one comment or one
/// list alone takes away no more than that. Tier: RazorComponents (bUnit).
/// </summary>
public class GoneSubjectTests
{
    private const string Typed = "What was typed";
    private static readonly string Refusal = ExceptionPresenter.NotFoundMessage;
    private static readonly BlogPostDto OthersPost = new(7, 5, "Other", "Title 7", "<p>Body.</p>", Rating.E, false, null, null, default, default, 0, false, true, BlogPostKind.Profile);
    private static readonly PollDto Poll = new(
        PollId: 7, PollName: "Region", Description: null, DateOpened: DateTime.UtcNow.AddDays(-1), DateClosed: null,
        AllowMultiple: false, ResultsVisibility: PollResultsVisibility.Always, AnonymityMode: PollAnonymityMode.Public,
        OwnerId: 3, OwnerUserName: "viewer", IsArchived: false, BlogPostId: null, Status: PollStatus.Open, ResultsVisibleToViewer: true,
        ConfigLocked: false, ViewerVotedOptionIds: [], ViewerVotedAnonymously: false, TotalVoterCount: 0,
        Options: [new PollOptionResultDto(70, "Sinnoh", 0, 0, []), new PollOptionResultDto(71, "Johto", 1, 0, [])]);
    private static readonly StoryDetailsDTO OthersStory = new() { StoryId = 7, StoryTitle = "Title 7", AuthorId = 5, AuthorName = "Other" };
    private static readonly ChapterReadingDto OthersChapter = new(
        ChapterId: 71, StoryId: 7, ChapterNumber: 1, Title: "One", ChapterText: "<p>Text.</p>", TopAuthorsNote: null, BottomAuthorsNote: null,
        WordCount: 1, Rating: Rating.E, AuthorId: 5, AuthorName: "Other", VersionOrder: 1, VersionName: null, PublishDate: default,
        IsPublished: true, PreviousChapterNumber: null, NextChapterNumber: null, StoryRating: Rating.E, StoryIsComplete: false);

    public enum Subject { Story, Post, Chapter, Group, Wall, Profile }

    private static async Task<IRenderedComponent<DynamicComponent>> OpenAsync(AnswerDesk desk, Subject subject, string typed = $"<p>{Typed}</p>")
    {
        desk.JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult(typed);
        desk.Answers[nameof(IStoryReadService.GetStoryByIdAsync)] = OthersStory;
        desk.Answers[nameof(IRecommendationReadService.GetForStoryAsync)] = new List<RecommendationDto> { ManualTreeTestSupport.MakeRec(70, 7, new UserCardDto(9, "Beta", null, null, [])) };
        desk.Answers[nameof(IChapterReadService.GetChapterListAsync)] = new List<ChapterListEntryDto> { new(71, 1, "One", 1, true, null, false, 0f, []) };
        if (subject == Subject.Group) desk.Answers[nameof(IGroupReadService.GetCurrentUserRoleAsync)] = null;
        IRenderedComponent<DynamicComponent> cut = subject switch
        {
            Subject.Story => desk.Open(typeof(StoryPage), new Route { ["StoryId"] = 7 }),
            Subject.Post => desk.Open(typeof(BlogPostPage), new Route { ["BlogPostId"] = 7 }),
            Subject.Chapter => desk.Open(typeof(ChapterReadingPage), new Route { ["StoryId"] = 7, ["ChapterNumber"] = 1 }),
            Subject.Group => desk.Open(typeof(GroupPage), new Route { ["GroupId"] = 7 }),
            _ => desk.Open(typeof(ProfilePage), new Route { ["UserId"] = 7 }),
        };
        await desk.SettleAsync();
        if (subject == Subject.Chapter)
        {
            // The list of chapters names the one that is read.
            ChapterReadingDto read = cut.FindComponent<ChapterReadingPage>().Instance.Chapter!;
            desk.Answers[nameof(IChapterReadService.GetChapterListAsync)] = new List<ChapterListEntryDto>
                { new(read.ChapterId, 1, read.Title, 1, true, null, false, 0f, []) };
        }
        return cut;
    }

    private static void Goes(AnswerDesk desk, Subject subject, IRenderedComponent<DynamicComponent> cut)
    {
        desk.NothingThere = true;
        desk.Answers[nameof(IStoryReadService.GetStoryByIdAsync)] = null;
        desk.Answers[nameof(IChapterReadService.GetChapterListAsync)] = new List<ChapterListEntryDto>();
        if (subject == Subject.Wall)
            desk.Answers[nameof(IUserProfileReadService.GetProfileHeaderAsync)] =
                cut.FindComponent<ProfilePage>().Instance.Header! with { AllowProfileComments = SocialInteractionPermission.Nobody };
    }

    private static readonly Act PostComment = Click("[aria-label='Post Comment']");

    private static string Alerts(IRenderedComponent<DynamicComponent> cut) => string.Join(' ', cut.FindAll("[role=alert]").Select(a => a.TextContent));

    private static string[] Buttons(IRenderedComponent<DynamicComponent> cut) =>
        [.. cut.FindAll("button").Where(b => b.Closest("[role=dialog]") is null).Select(b => b.GetAttribute("aria-label") ?? b.TextContent.Trim())];

    [Theory]
    [InlineData(Subject.Post, nameof(ICommentWriteService.PostBlogPostCommentAsync), "This post has been removed, or you can no longer see it.")]
    [InlineData(Subject.Chapter, nameof(ICommentWriteService.PostChapterCommentAsync), "This chapter has been removed, or you can no longer see it.")]
    [InlineData(Subject.Group, nameof(ICommentWriteService.PostGroupCommentAsync), "Group not found.")]
    [InlineData(Subject.Wall, nameof(ICommentWriteService.PostUserProfileCommentAsync), "has turned off comments on their profile.")]
    [InlineData(Subject.Profile, nameof(ICommentWriteService.PostUserProfileCommentAsync), "This profile doesn't exist.")]
    public async Task ACommentRefusedSinceItsSubjectIsGone(Subject subject, string write, string said)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, subject);
        Exception refusal = subject == Subject.Wall ? new CommentValidationException([Refusal]) : new KeyNotFoundException();
        desk.RefuseNext(write, refusal);
        Goes(desk, subject, cut);

        PostComment(cut);
        await desk.SettleAsync();

        Alerts(cut).Should().Contain(Refusal);
        cut.Markup.Should().Contain(said).And.NotContain("No comments yet");
        cut.FindAll("[role=dialog]").Should().ContainSingle().Which.TextContent.Should().Contain(Typed);
        Buttons(cut).Should().NotContain(["Post Comment", "Reply to comment", "Like comment"]);
        if (subject != Subject.Wall) Buttons(cut).Should().BeEmpty("nothing is offered on what is gone");
        desk.NotFounds.Should().Be(0, "it would take the refusal away");
    }

    [Theory]
    [InlineData(Subject.Post)]
    [InlineData(Subject.Chapter)]
    [InlineData(Subject.Group)]
    [InlineData(Subject.Profile)]
    public async Task ALikeRefusedForItsCommentAlone_LeavesThePage(Subject subject)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, subject);
        desk.RefuseNext(nameof(ICommentWriteService.SetLikeAsync), new KeyNotFoundException());

        Raise<CommentItem>(c => c.OnToggleLike.InvokeAsync((c.Comment.CommentId, true)))(cut);
        await desk.SettleAsync();

        Alerts(cut).Should().Contain(Refusal);
        Buttons(cut).Should().Contain("Post Comment");
        cut.FindAll("[role=dialog]").Should().BeEmpty();
    }

    // The likes, a chapter's marks and Join are refused while a comment or a recommendation is typed beside them.
    [Theory]
    [InlineData(Subject.Post, "SetLikeAsync")]
    [InlineData(Subject.Group, "JoinAsync")]
    [InlineData(Subject.Story, "SetAllChaptersReadAsync")]
    [InlineData(Subject.Story, "SetReadItLaterFromRecommendationAsync")]
    public async Task AnActionRefusedSinceThePagesSubjectIsGone_GivesBackWhatIsTypedBesideIt(Subject subject, string write)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, subject);
        if (subject == Subject.Story) Press("Recommend this story")(cut);
        desk.RefuseNext(write, new KeyNotFoundException());
        Goes(desk, subject, cut);

        (write switch
        {
            "SetLikeAsync" => Press("♡"),
            "JoinAsync" => Press("Join Group"),
            "SetAllChaptersReadAsync" => Confirm(Press("Mark all read")),
            _ => Raise<RecommendationCard>(c => c.OnReadItLater.InvokeAsync(70)),
        })(cut);
        await desk.SettleAsync();

        Alerts(cut).Should().Contain(Refusal);
        cut.Markup.Should().Contain(subject == Subject.Group ? "Group not found." : "or you can no longer see it.");
        cut.FindAll("[role=dialog]").Should().ContainSingle().Which.TextContent.Should().Contain(Typed);
        Buttons(cut).Should().BeEmpty();
        desk.NotFounds.Should().Be(0);
    }

    // The read after a press finds the profile gone, whether the press was refused or, as an unfollow, accepted.
    [Theory]
    [InlineData("FollowAsync", "Follow")]
    [InlineData("SetReceiveAlertsAsync", "")]
    [InlineData("VouchAsync", "Vouch")]
    [InlineData("UnfollowAsync", "Following")]
    public async Task APressOnAProfileThatIsGone_GivesBackWhatIsTypedThere(string write, string button)
    {
        await using AnswerDesk desk = new();
        desk.Answers[nameof(IFollowingReadService.GetRelationshipStateAsync)] = new UserRelationshipStateDto(write != "FollowAsync", false, false, 0);
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, Subject.Profile);
        if (write != "UnfollowAsync") desk.RefuseNext(write, new KeyNotFoundException());
        Goes(desk, Subject.Profile, cut);

        (button == "" ? Click("[aria-label='Enable alerts']") : Press(button))(cut);
        if (write == "VouchAsync") Press("Submit vouch")(cut);
        await desk.SettleAsync();

        cut.Find("[role=alert]").TextContent.Should().Contain(write == "UnfollowAsync" ? "Your action went through" : Refusal);
        cut.Markup.Should().Contain("This profile doesn't exist.");
        Buttons(cut).Should().BeEmpty();
        List<string> notices = [.. cut.FindAll("[role=dialog]").Select(d => d.TextContent)];
        notices.Should().OnlyContain(t => t.Contains(Typed)).And.HaveCount(write == "VouchAsync" ? 2 : 1).And.Contain(t => t.Contains("Your comment was not posted."));
        if (write == "VouchAsync") notices.Should().Contain(t => t.Contains("Your vouch was not given."));
    }

    private static async Task<IRenderedComponent<DynamicComponent>> OpenFollowedProfileAsync(AnswerDesk desk)
    {
        desk.Answers[nameof(IFollowingReadService.GetRelationshipStateAsync)] = new UserRelationshipStateDto(true, false, false, 0);
        return await OpenAsync(desk, Subject.Profile);
    }

    private static string[] VouchNotices(IRenderedComponent<DynamicComponent> cut) =>
        [.. cut.FindAll("[role=dialog][aria-label='Your vouch']").Select(d => d.TextContent)];

    // The dialog goes with the banner, whatever has found the profile gone.
    [Theory]
    [InlineData(nameof(ICommentWriteService.PostUserProfileCommentAsync), "[aria-label='Post Comment']")]
    [InlineData(nameof(IFollowingWriteService.SetReceiveAlertsAsync), "[aria-label='Enable alerts']")]
    public async Task AVouchsNoteBeingTyped_IsGivenBack_OnceItsProfileIsGone(string write, string pressed)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenFollowedProfileAsync(desk);
        desk.HoldNext(write, new KeyNotFoundException());
        Click(pressed)(cut);
        Press("Vouch")(cut);
        await desk.SettleAsync();
        Goes(desk, Subject.Profile, cut);

        await desk.ReleaseAsync();

        cut.Markup.Should().Contain("This profile doesn't exist.");
        VouchNotices(cut).Should().ContainSingle().Which.Should().Contain("The note of your vouch was not saved.").And.Contain(Typed);
    }

    public static TheoryData<Exception?, bool, string> AnswersThatKeepNoNote()
    {
        const string notGiven = "Your vouch was not given.";
        return new()
        {
            { new SessionExpiredException(), true, "Sign in" },
            { new UnansweredCreateException(recognized: true), true, "Your vouch may have been given." },
            { new KeyNotFoundException(), true, notGiven },
            { new VouchLimitException(), true, notGiven },
            { new VouchLimitException(), false, notGiven },
            { null, true, notGiven }, // vouched in another tab, whose note stays
            { null, false, notGiven },
        };
    }

    [Theory]
    [MemberData(nameof(AnswersThatKeepNoNote), DisableDiscoveryEnumeration = true)]
    public async Task AVouchOnItsWayWhenItsProfileGoes_IsGivenBackByItsOwnAnswer(Exception? refusal, bool aCommentFindsItGone, string said)
    {
        await using AnswerDesk desk = new();
        desk.Answers[nameof(IFollowingWriteService.VouchAsync)] = false;
        IRenderedComponent<DynamicComponent> cut = await OpenFollowedProfileAsync(desk);
        Press("Vouch")(cut);
        desk.HoldNext(nameof(IFollowingWriteService.VouchAsync), refusal);
        Press("Submit vouch")(cut);
        await desk.SettleAsync();
        Goes(desk, Subject.Profile, cut);
        if (aCommentFindsItGone)
        {
            desk.RefuseNext(nameof(ICommentWriteService.PostUserProfileCommentAsync), new KeyNotFoundException());
            PostComment(cut);
            await desk.SettleAsync();
            cut.Markup.Should().Contain("This profile doesn't exist.");
            VouchNotices(cut).Should().BeEmpty("it may be saved yet");
        }

        await desk.ReleaseAsync();

        VouchNotices(cut).Should().ContainSingle().Which.Should().Contain(said).And.Contain(Typed);
    }

    // As the dialog asks, with the note still in it: the keyboard reaches the button behind.
    [Fact]
    public async Task TheNoteAnotherVouchKeptOut_IsGivenBack_WhereRemovingThatOneFindsTheProfileGone()
    {
        await using AnswerDesk desk = new();
        desk.Answers[nameof(IFollowingWriteService.VouchAsync)] = false;
        IRenderedComponent<DynamicComponent> cut = await OpenFollowedProfileAsync(desk);
        desk.Answers[nameof(IFollowingReadService.GetRelationshipStateAsync)] = new UserRelationshipStateDto(true, false, true, 1);
        Press("Vouch")(cut);
        Press("Submit vouch")(cut);
        await desk.SettleAsync();
        Goes(desk, Subject.Profile, cut);

        Press("✓ Vouched")(cut);
        await desk.SettleAsync();

        VouchNotices(cut).Should().ContainSingle().Which.Should().Contain("The note of your vouch was not saved.").And.Contain(Typed);
    }

    [Theory]
    [InlineData(Subject.Post, "SetLikeAsync")]
    [InlineData(Subject.Story, "SetChapterReadAsync")]
    [InlineData(Subject.Chapter, "SetLikeAsync")] // of a comment
    public async Task AReportBeingTyped_StaysOnceItsSubjectIsGone(Subject subject, string write)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenOthersAsync(desk, subject);
        desk.HoldNext(write, new KeyNotFoundException());
        (subject switch
        {
            Subject.Post => Press("♡"),
            Subject.Story => Click("[aria-label='Mark read or unread']"),
            _ => Raise<CommentItem>(c => c.OnToggleLike.InvokeAsync((c.Comment.CommentId, true))),
        })(cut);
        Press(subject == Subject.Post ? "Report post" : "Report story")(cut);
        await desk.SettleAsync();
        cut.Find("#report-notes").Change(Typed);
        Goes(desk, subject, cut);
        desk.Answers[nameof(ICommentReadService.GetChapterCommentsAsync)] = new CommentPageDto([], 0);

        await desk.ReleaseAsync();

        cut.Markup.Should().Contain(SaidToBeGone(subject));
        cut.Find("#report-notes").GetAttribute("value").Should().Be(Typed);
        cut.FindButton("Submit Report").Should().NotBeNull("a report of what a moderator has removed is still taken");
    }

    private static string SaidToBeGone(Subject subject) => $"This {subject.ToString().ToLowerInvariant()} has been removed, or you can no longer see it.";

    private static Task<IRenderedComponent<DynamicComponent>> OpenOthersAsync(AnswerDesk desk, Subject subject)
    {
        desk.Answers[nameof(IBlogPostReadService.GetByIdAsync)] = OthersPost;
        desk.Answers[nameof(IChapterReadService.GetChapterForReadingAsync)] = OthersChapter;
        return OpenAsync(desk, subject, typed: "");
    }

    [Theory]
    [InlineData(Subject.Story)]
    [InlineData(Subject.Chapter)]
    public async Task AReportOfAStoryThatIsGone_HasThePageItWasMadeOnSaySo(Subject subject)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenOthersAsync(desk, subject);
        Press("Report story")(cut);
        await desk.SettleAsync();
        cut.Find("#report-reason").Change(cut.Find("#report-reason option:last-child").GetAttribute("value"));
        cut.Find("#report-notes").Change(Typed);
        desk.RefuseNext(nameof(IReportSubmissionService.SubmitReportAsync), new KeyNotFoundException());
        Goes(desk, subject, cut);

        Press("Submit Report")(cut);
        await desk.SettleAsync();

        desk.Arguments.OfType<SubmitReportRequest>().Should().ContainSingle().Which
            .Should().Match<SubmitReportRequest>(r => r.EntityType == ReportedEntityType.Story && r.EntityId == 7);
        cut.Find("[role=dialog]").TextContent.Should().Contain(Refusal);
        cut.Find("#report-notes").GetAttribute("value").Should().Be(Typed);
        cut.Markup.Should().Contain(SaidToBeGone(subject));
        Buttons(cut).Should().BeEmpty();
        desk.NotFounds.Should().Be(0, "it would take the refusal away");
    }

    [Fact]
    public async Task AReportOfACommentThatIsGone_KeepsItsNotes_IsNotOfferedAgain_AndTheCommentGoes()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, Subject.Chapter);
        CommentPageDto page = cut.FindComponent<CommentSection>().Instance.Page!;
        Raise<CommentItem>(c => c.OnReport.InvokeAsync(c.Comment.CommentId))(cut);
        await desk.SettleAsync();
        cut.Find("#report-reason").Change(cut.Find("#report-reason option:last-child").GetAttribute("value"));
        cut.Find("#report-notes").Change(Typed);
        desk.RefuseNext(nameof(IReportSubmissionService.SubmitReportAsync), new KeyNotFoundException());
        desk.Answers[nameof(ICommentReadService.GetChapterCommentsAsync)] = new CommentPageDto([.. page.Comments.Skip(1)], page.TotalRootCount - 1);

        Press("Submit Report")(cut);
        await desk.SettleAsync();

        cut.Find("[role=dialog]").TextContent.Should().Contain(Refusal);
        cut.Find("#report-notes").GetAttribute("value").Should().Be(Typed);
        cut.FindAll("[role=dialog] button").Select(b => b.TextContent.Trim()).Should().Equal("Close");
        cut.FindComponents<CommentItem>().Should().HaveCount(page.Comments.Count() - 1);
        Buttons(cut).Should().Contain("Post Comment");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the poll is what is gone
    public async Task AVoteRefusedOnAPost(bool postGone)
    {
        await using AnswerDesk desk = new();
        desk.Answers[nameof(IPollReadService.GetPollsForBlogPostAsync)] = new[] { Poll };
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, Subject.Post);
        cut.FindAll("input[type=radio]")[0].Change(true);
        desk.RefuseNext(nameof(IPollWriteService.VoteAsync), new KeyNotFoundException());
        desk.Answers[nameof(IPollReadService.GetPollAsync)] = null;
        if (postGone) Goes(desk, Subject.Post, cut);

        Press("Vote")(cut);
        await desk.SettleAsync();

        Alerts(cut).Should().Contain(Refusal);
        Buttons(cut).Any().Should().Be(!postGone);
        cut.Markup.Contains("This post has been removed").Should().Be(postGone);
        cut.FindAll("[role=dialog]").Should().HaveCount(postGone ? 1 : 0, "the comment being typed is given back");
    }

    // The two answers cross: what the first has found is neither undone nor lost by the second.
    [Fact]
    public async Task ALikeThatFailsOnceItsPostIsGone_LeavesItGone()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, Subject.Post);
        desk.HoldNext(nameof(IBlogPostWriteService.SetLikeAsync), new TimeoutException());
        Press("♡")(cut);
        desk.RefuseNext(nameof(ICommentWriteService.PostBlogPostCommentAsync), new KeyNotFoundException());
        Goes(desk, Subject.Post, cut);
        PostComment(cut);
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        cut.Markup.Should().Contain("This post has been removed, or you can no longer see it.");
        Alerts(cut).Should().Contain(ExceptionPresenter.GenericMessage).And.Contain(Refusal);
        Buttons(cut).Should().BeEmpty();
    }

    [Fact]
    public async Task ACommentOnItsWayWhenItsPostGoes_IsGivenBackByItsOwnRefusal()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, Subject.Post);
        desk.HoldNext(nameof(ICommentWriteService.PostBlogPostCommentAsync), new SessionExpiredException());
        PostComment(cut);
        await desk.SettleAsync();
        desk.RefuseNext(nameof(IBlogPostWriteService.SetLikeAsync), new KeyNotFoundException());
        Goes(desk, Subject.Post, cut);
        Press("♡")(cut);
        await desk.SettleAsync();
        cut.FindAll("[role=dialog]").Should().BeEmpty("it may be posted yet");

        await desk.ReleaseAsync();

        cut.Find("[role=dialog]").TextContent.Should().Contain("Your comment was not posted.").And.Contain(Typed).And.Contain("Sign in");
    }

    [Fact]
    public async Task ARecommendationRefusedSinceItsStoryIsGone_IsGivenBack()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, Subject.Story);
        Press("Recommend this story")(cut);
        desk.RefuseNext(nameof(IRecommendationWriteService.SubmitAsync), new KeyNotFoundException());
        Goes(desk, Subject.Story, cut);

        Raise<RecommendationEditor>(e => e.OnSave.InvokeAsync($"<p>{Typed}</p>"))(cut);
        await desk.SettleAsync();

        cut.Markup.Should().Contain("This story has been removed, or you can no longer see it.");
        cut.FindAll("[role=dialog]").Should().ContainSingle().Which.TextContent.Should().Contain(Refusal).And.Contain(Typed);
        Buttons(cut).Should().BeEmpty();
    }

    // The desk's group has no admin, and the viewer is a moderator.
    [Theory]
    [InlineData("AssignGroupAdminAsync")]
    [InlineData("JoinAsync")]
    public async Task NotesForAGroupsAdmin_AreGivenBack_OnceTheGroupIsGone(string write)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, Subject.Group, typed: "");
        cut.Find("select[id^='group-rescue-member']").Change(cut.Find("select[id^='group-rescue-member'] option:last-child").GetAttribute("value"));
        cut.Find("textarea[id^='group-rescue-notes']").Input(Typed);
        desk.RefuseNext(write, new KeyNotFoundException());
        Goes(desk, Subject.Group, cut);

        Press(write == "JoinAsync" ? "Join Group" : "Assign as admin")(cut);
        await desk.SettleAsync();

        cut.Markup.Should().Contain("Group not found.");
        cut.FindAll("[role=dialog] p").Select(p => p.TextContent).Should().ContainSingle(t => t == Typed);
    }

    [Fact]
    public async Task AnEmptyBoxIsNotGivenBack()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, Subject.Post, typed: "<p><br></p>");
        desk.RefuseNext(nameof(IBlogPostWriteService.SetLikeAsync), new KeyNotFoundException());
        Goes(desk, Subject.Post, cut);

        Press("♡")(cut);
        await desk.SettleAsync();

        cut.FindAll("[role=dialog]").Should().BeEmpty();
    }

    // The wall answers a page turn as one that nobody has written on.
    [Fact]
    public async Task APageOfAWallTurnedOffMeanwhile_SaysThatItIsOff()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, Subject.Wall);
        Goes(desk, Subject.Wall, cut);
        desk.Answers[nameof(ICommentReadService.GetUserProfileCommentsAsync)] = new CommentPageDto([], 0);

        Raise<PaginationControls>(p => p.OnPageChanged.InvokeAsync(2))(cut);
        await desk.SettleAsync();

        cut.Markup.Should().Contain("has turned off comments on their profile.").And.NotContain("No comments yet");
        Buttons(cut).Should().NotContain("Post Comment");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AMarkOnAStoryThatIsGone_TakesEveryOtherAway(bool card)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = card
            ? desk.Open(typeof(StoryCard), new Route { ["Story"] = StoryListingTestSupport.MakeStory(7) })
            : await OpenAsync(desk, Subject.Story);
        await desk.SettleAsync();
        desk.RefuseNext(nameof(IUserStoryInteractionWriteService.SetUserStoryInteractionStateAsync), new KeyNotFoundException());

        UserStoryInteractionButton mark = cut.FindComponents<UserStoryInteractionButton>().First(b => b.Instance.OnToggle.HasDelegate).Instance;
        _ = cut.InvokeAsync(() => mark.OnToggle.InvokeAsync(true));
        await Task.Delay(UserStoryInteractionConstants.UserStoryInteractionDebounceMs + 300);
        await desk.SettleAsync();

        Alerts(cut).Should().Contain(Refusal);
        cut.FindComponents<UserStoryInteractionButton>().Should().BeEmpty();
        if (!card) return;
        await cut.Find("[aria-label='Story options']").ClickAsync(new());
        Buttons(cut).Should().Equal("Story options");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the list is what is gone
    public async Task AnAddToAListRefusedFromACard(bool storyGone)
    {
        await using AnswerDesk desk = new();
        List<CustomListMembershipDto> lists = [new(70, "Shelf", false), new(71, "Other", false)];
        desk.Answers[nameof(ICustomListReadService.GetMyListMembershipsAsync)] = lists;
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(StoryCard), new Route { ["Story"] = StoryListingTestSupport.MakeStory(7) });
        Click("[aria-label='Story options']")(cut);
        Click("[aria-label='Add to list']")(cut);
        await desk.SettleAsync();
        Click("[aria-label='New list']")(cut);
        Type("[aria-label='New list name']", Typed)(cut);
        desk.RefuseNext(nameof(ICustomListWriteService.AddStoryAsync), new KeyNotFoundException());
        if (!storyGone) desk.Answers[nameof(ICustomListReadService.GetMyListMembershipsAsync)] = new List<CustomListMembershipDto> { lists[1] };

        Click("[aria-label='Toggle list Shelf']")(cut);
        await desk.SettleAsync();

        Alerts(cut).Should().Contain(Refusal);
        cut.FindAll("[aria-label='Toggle list Other']").Should().HaveCount(storyGone ? 0 : 1);
        cut.FindAll("[aria-label='Add to list']").Should().HaveCount(storyGone ? 0 : 1);
        cut.FindComponents<UserStoryInteractionButton>().Any().Should().Be(!storyGone);
        if (storyGone) cut.Markup.Should().Contain(Typed);
    }

    // The editors keep their form, with what is typed in it, and no longer offer the save.
    [Theory]
    [InlineData(typeof(GroupCreateEditPage), "GroupId", nameof(IGroupWriteService.UpdateGroupAsync), "Save Changes", false)]
    [InlineData(typeof(GroupCreateEditPage), "GroupId", nameof(IGroupWriteService.UpdateGroupAsync), "Save Changes", true)]
    [InlineData(typeof(GroupBlogPostEditorPage), "GroupId", nameof(IBlogPostWriteService.CreateGroupBlogPostAsync), "Publish Post", false)]
    [InlineData(typeof(GroupBlogPostEditorPage), "GroupId", nameof(IBlogPostWriteService.CreateGroupBlogPostAsync), "Publish Post", true)]
    [InlineData(typeof(BlogPostEditorPage), "BlogPostId", nameof(IBlogPostWriteService.UpdateBlogPostAsync), "Save Changes", false)]
    [InlineData(typeof(SeriesCreateEditPage), "SeriesId", nameof(ISeriesWriteService.UpdateSeriesAsync), "Save Changes", false)]
    [InlineData(typeof(SeriesCreateEditPage), "SeriesId", nameof(ISeriesWriteService.DeleteSeriesAsync), "Delete this series", false)]
    public async Task ASaveOfWhatIsGone_KeepsTheForm_AndIsNotOfferedAgain(Type page, string id, string write, string button, bool noLongerTheirs)
    {
        await using AnswerDesk desk = new();
        desk.JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult("<p>Body.</p>");
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, new Route { [id] = 7 });
        await desk.SettleAsync();
        cut.Find("input[id$='name'], input[id$='title']").Change(Typed);
        desk.RefuseNext(write, noLongerTheirs ? new UnauthorizedAccessException() : new KeyNotFoundException());

        if (cut.FindAll("form").Count > 0) cut.Find("form").Submit();
        else Press(button)(cut);
        if (button == "Delete this series") PressNth("Delete", 0)(cut);
        await desk.SettleAsync();

        Alerts(cut).Should().Contain(noLongerTheirs ? ExceptionPresenter.PermissionMessage : Refusal);
        cut.Find("input[id$='name'], input[id$='title']").GetAttribute("value").Should().Be(Typed);
        cut.Markup.Should().Contain("still here to copy");
        Buttons(cut).Should().NotContain([button, "Add Poll", "Remove", "Add"]);
        if (cut.FindAll("form").Count == 0) return;
        int sent = desk.Calls.Count(c => c.StartsWith(write));
        cut.Find("form").Submit(); // Enter in the title
        desk.Calls.Count(c => c.StartsWith(write)).Should().Be(sent);
        cut.Find("input[id$='title']").Change("");
        cut.Find("form").Submit();
        Alerts(cut).Should().Contain(noLongerTheirs ? ExceptionPresenter.PermissionMessage : Refusal, "it says why nothing is saved");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task APollDeletedOrClosedMeanwhile_KeepsItsEditor_WithoutTheSave(bool inABlogPost, bool closed)
    {
        await using AnswerDesk desk = new();
        desk.JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult("<p>Body.</p>");
        string read = inABlogPost ? nameof(IPollReadService.GetPollsForBlogPostAsync) : nameof(IPollReadService.GetSitePollsAsync);
        desk.Answers[read] = new[] { Poll };
        IRenderedComponent<DynamicComponent> cut = desk.Open(inABlogPost ? typeof(BlogPostEditorPage) : typeof(PollsPage),
            inABlogPost ? new Route { ["BlogPostId"] = 7 } : []);
        await desk.SettleAsync();
        Press("Edit")(cut);
        IRenderedComponent<PollEditorForm> form = cut.FindComponent<PollEditorForm>();
        form.Find("input").Change(Typed);
        desk.RefuseNext(nameof(IPollWriteService.UpdatePollAsync), closed ? new PollValidationException([Refusal]) : new KeyNotFoundException());
        desk.Answers[read] = closed ? new[] { Poll with { Status = PollStatus.Closed } } : Array.Empty<PollDto>();

        await cut.InvokeAsync(() => form.FindAll("button").First(b => b.TextContent.Trim() == "Save Changes").Click());
        await desk.SettleAsync();

        form.Markup.Should().Contain(Refusal).And.Contain(closed ? "has been closed" : "has been deleted");
        form.Find("input").GetAttribute("value").Should().Be(Typed);
        form.FindAll("button").Select(b => b.TextContent.Trim()).Should().NotContain("Save Changes").And.Contain("Cancel");
    }
}
