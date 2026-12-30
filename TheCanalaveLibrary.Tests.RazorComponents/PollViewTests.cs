using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="PollView"/>'s handling of a vote result (WU-AccessGateSweep2 review fixes). Under an owner
/// ruling, a pure vote withdrawal on a poll whose post was hidden after the page loaded still
/// lands, and <see cref="IPollWriteService.VoteAsync"/> returns <c>null</c> rather than the hidden
/// poll's content. The component must hand that null to its parent — which drops the poll, exactly
/// as after a delete — instead of dereferencing it. L3 <c>@code</c> EventCallback logic, so this tier
/// (<c>testing.md</c>). The service behavior itself is Integration
/// (<c>ParentVisibilityContractTests</c>). Also the voter list's rendering: live voters link to their
/// profile, and an anonymized vote (owner ruling — the voter deleted their account) reads
/// "[deleted user]" as plain text. And what a re-read of the poll does to the ticks not yet sent.
/// Tier: RazorComponents (bUnit).
/// </summary>
public class PollViewTests : BunitContext
{
    private readonly FakePollWriteService _polls = new();

    public PollViewTests()
    {
        Services.AddScoped<IPollWriteService>(_ => _polls);
    }

    private static PollDto VotedPoll(int votedOptionId) => new(
        PollId: 7, PollName: "Favorite region", Description: null,
        DateOpened: DateTime.UtcNow.AddDays(-1), DateClosed: null,
        AllowMultiple: false, ResultsVisibility: PollResultsVisibility.Always,
        AnonymityMode: PollAnonymityMode.Public, OwnerId: 1, OwnerUserName: "author",
        IsArchived: false, BlogPostId: 3, Status: PollStatus.Open, ResultsVisibleToViewer: true,
        ConfigLocked: true, ViewerVotedOptionIds: [votedOptionId], ViewerVotedAnonymously: false,
        TotalVoterCount: 1,
        Options:
        [
            new PollOptionResultDto(70, "Sinnoh", 0, 1, []),
            new PollOptionResultDto(71, "Johto", 1, 0, []),
        ]);

    private (IRenderedComponent<PollView> Cut, List<PollDto?> Raised) RenderVoted()
    {
        List<PollDto?> raised = [];
        IRenderedComponent<PollView> cut = Render<PollView>(p => p
            .Add(c => c.Poll, VotedPoll(70))
            .Add(c => c.CurrentUserId, 5)
            .Add(c => c.OnPollChanged, (PollView.Change change) => raised.Add(change.To)));
        return (cut, raised);
    }

    [Fact]
    public void Retract_NullResult_RaisesNullSoTheParentDropsThePoll()
    {
        _polls.NextVoteResult = null; // the post was hidden after the page loaded
        (IRenderedComponent<PollView> cut, List<PollDto?> raised) = RenderVoted();

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Retract vote").Click();

        _polls.LastVote.Should().NotBeNull();
        _polls.LastVote!.Value.PollId.Should().Be(7);
        _polls.LastVote.Value.OptionIds.Should().BeEmpty("Retract sends the empty set");
        raised.Should().ContainSingle().Which.Should().BeNull(
            "a withdrawal from a poll the viewer can no longer see leaves nothing to render");
        cut.FindAll("[role=alert]").Should().BeEmpty("a landed withdrawal is not an error");
    }

    [Fact]
    public void Retract_RefreshedResult_RaisesTheRefreshedPoll()
    {
        PollDto refreshed = VotedPoll(70) with { ViewerVotedOptionIds = [], TotalVoterCount = 0 };
        _polls.NextVoteResult = refreshed;
        (IRenderedComponent<PollView> cut, List<PollDto?> raised) = RenderVoted();

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Retract vote").Click();

        raised.Should().ContainSingle().Which.Should().BeSameAs(refreshed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HidingOrShowingTheNameAlone_IsSentWithTheOptionsAsStored(bool hidden)
    {
        PollDto poll = VotedPoll(70) with { AnonymityMode = PollAnonymityMode.VoterChoice, ViewerVotedAnonymously = hidden };
        _polls.NextVoteResult = poll with { ViewerVotedAnonymously = !hidden };
        IRenderedComponent<PollView> cut = Render<PollView>(p => p.Add(c => c.Poll, poll).Add(c => c.CurrentUserId, 5));
        cut.FindButton("Update vote").HasAttribute("disabled").Should().BeTrue("nothing differs from the stored vote");

        HideMyName(cut).Change(!hidden);
        cut.FindButton("Update vote").HasAttribute("disabled").Should().BeFalse();
        cut.FindButton("Update vote").Click();

        _polls.LastVote!.Value.OptionIds.Should().Equal(70);
        _polls.LastVote.Value.Anonymously.Should().Be(!hidden);
        cut.FindButton("Update vote").HasAttribute("disabled").Should().BeTrue("the new choice is the stored one");
    }

    [Fact]
    public void HidingTheName_WithNothingVotedOrNoLongerOffered_LeavesNothingToSend()
    {
        PollDto poll = VotedPoll(70) with { AnonymityMode = PollAnonymityMode.VoterChoice, ViewerVotedOptionIds = [] };
        IRenderedComponent<PollView> cut = Render<PollView>(p => p.Add(c => c.Poll, poll).Add(c => c.CurrentUserId, 5));

        HideMyName(cut).Change(true);

        cut.FindButton("Vote").HasAttribute("disabled").Should().BeTrue("no option is picked");

        // Read again, once the owner has stopped the poll from asking and the viewer has voted in another tab.
        cut.Render(p => p.Add(c => c.Poll, VotedPoll(70)));

        cut.FindButton("Update vote").HasAttribute("disabled").Should().BeTrue("the box is gone");
    }

    private static AngleSharp.Dom.IElement HideMyName(IRenderedComponent<PollView> cut) =>
        cut.FindAll("label").Single(l => l.TextContent.Contains("Hide my name")).QuerySelector("input")!;

    // The viewer's stored vote is Sinnoh (70), and an action has the poll read again.
    [Theory]
    [InlineData("Update vote", new[] { 71 }, new[] { 70, 71, 72 }, true, 70, new[] { 70, 71 })]
    [InlineData("Archive", new[] { 71 }, new[] { 70, 71, 72 }, true, 70, new[] { 70, 71 })]
    [InlineData("Update vote", new[] { 70 }, new[] { 70, 71, 72 }, true, 70, new int[0])] // all unticked
    [InlineData("Update vote", new[] { 71, 72 }, new[] { 70, 72 }, true, 70, new[] { 70, 72 })] // Johto removed
    [InlineData("Update vote", new[] { 70, 71 }, new[] { 70, 72 }, true, 70, new[] { 70 })] // nothing ticked is left
    [InlineData("Update vote", new[] { 71 }, new[] { 70, 71, 72 }, false, 70, new[] { 70 })] // now of one choice
    [InlineData("Archive", new int[0], new[] { 70, 71, 72 }, true, 72, new[] { 72 })] // voted again in another tab
    public async Task WhatIsPickedAndNotSent_OutlastsARereadOfThePoll(
        string button, int[] clicked, int[] options, bool multiple, int stored, int[] ticked)
    {
        PollDto poll = VotedPoll(70) with
        {
            AllowMultiple = true, AnonymityMode = PollAnonymityMode.VoterChoice,
            Options = [.. new[] { 70, 71, 72 }.Select((id, i) => new PollOptionResultDto(id, $"Region {id}", i, 0, []))],
        };
        bool hideClicked = clicked.Length > 0;
        IPollWriteService polls = ScriptedProxy.Create<IPollWriteService>(out ScriptedProxy script);
        script
            .On(nameof(IPollWriteService.VoteAsync), _ => Task.FromException<PollDto?>(new PollValidationException("Refused.")))
            .On(nameof(IPollWriteService.SetSitePollArchivedAsync), _ => Task.CompletedTask)
            .On(nameof(IPollReadService.GetPollAsync), _ => Task.FromResult<PollDto?>(poll with
            {
                AllowMultiple = multiple, ViewerVotedOptionIds = [stored], ViewerVotedAnonymously = !hideClicked,
                Options = [.. poll.Options.Where(o => options.Contains(o.PollOptionId))],
            }));
        Services.AddSingleton(polls);
        IRenderedComponent<PollView> cut = Render<PollView>(p => p
            .Add(c => c.Poll, poll).Add(c => c.CurrentUserId, 5).Add(c => c.CanManage, true).Add(c => c.ShowArchiveToggle, true));
        foreach (int id in clicked) cut.FindAll("input[name='poll-7']")[id - 70].Change(id != 70); // Sinnoh's click unticks it
        if (hideClicked) HideMyName(cut).Change(true);

        await cut.FindButton(button).ClickAsync(new());

        cut.FindAll("input[name='poll-7']").Select(i => i.HasAttribute("checked")).Should().Equal(options.Select(ticked.Contains));
        HideMyName(cut).HasAttribute("checked").Should().BeTrue("it was picked, or not touched and stored so since");
    }

    // A circuit's browser sends a change again that it does not know to have arrived (lost-changes.js).
    [Fact]
    public void ATickThatArrivesTwice_StaysAsItIsShown()
    {
        IRenderedComponent<PollView> cut = Render<PollView>(p => p
            .Add(c => c.Poll, VotedPoll(70) with { AllowMultiple = true }).Add(c => c.CurrentUserId, 5));

        foreach (bool ticked in new[] { true, false })
        {
            for (int i = 0; i < 2; i++) cut.FindAll("input[name='poll-7']")[1].Change(ticked);

            cut.FindAll("input[name='poll-7']").Select(i => i.HasAttribute("checked")).Should().Equal(true, ticked);
        }
    }

    [Fact]
    public async Task AVote_NamesTheAnonymityShown_AndWhereThatHasChanged_IsSentAgainAsThePollIsNow()
    {
        PollDto stored = VotedPoll(70) with { ViewerVotedOptionIds = [], AnonymityMode = PollAnonymityMode.Anonymous };
        List<object?> named = [];
        IPollWriteService polls = ScriptedProxy.Create<IPollWriteService>(out ScriptedProxy script);
        script
            .On(nameof(IPollReadService.GetPollAsync), _ => Task.FromResult<PollDto?>(stored))
            .On(nameof(IPollWriteService.VoteAsync), args =>
            {
                named.Add(args[3]);
                return Task.FromException<PollDto?>(new PollValidationException("Refused."));
            });
        Services.AddSingleton(polls);
        IRenderedComponent<PollView> cut = Render<PollView>(p => p.Add(c => c.Poll, stored).Add(c => c.CurrentUserId, 5));
        stored = stored with { AnonymityMode = PollAnonymityMode.Public };
        cut.FindAll("input[name='poll-7']")[1].Change(true);

        await cut.FindButton("Vote").ClickAsync(new());

        cut.Find("[role=alert]").TextContent.Should().Contain("Refused.");
        cut.FindAll("span").Should().NotContain(s => s.TextContent == "Anonymous");
        cut.FindAll("input[name='poll-7']")[1].HasAttribute("checked").Should().BeTrue();

        await cut.FindButton("Vote").ClickAsync(new());

        named.Should().Equal(PollAnonymityMode.Anonymous, PollAnonymityMode.Public);
    }

    [Theory]
    [InlineData("the host draws it again", true)]
    [InlineData("a refused vote", true)]
    [InlineData("a vote refused as the poll is now", true)] // which is read again, in vain
    [InlineData("an accepted vote", false)] // answered with the poll as it is
    [InlineData("the host reads its polls again", false)]
    public async Task APollLeftOutOfDate_SaysSo_UntilANewerOneIsShown(string then, bool stays)
    {
        IPollWriteService polls = ScriptedProxy.Create<IPollWriteService>(out ScriptedProxy script);
        script
            .On(nameof(IPollWriteService.ClosePollAsync), _ => Task.CompletedTask)
            .On(nameof(IPollReadService.GetPollAsync), _ => Task.FromException<PollDto?>(new InvalidOperationException("A fault.")))
            .On(nameof(IPollWriteService.VoteAsync), _ => then switch
            {
                "a refused vote" => Task.FromException<PollDto?>(new SessionExpiredException()),
                "an accepted vote" => Task.FromResult<PollDto?>(VotedPoll(71)),
                _ => Task.FromException<PollDto?>(new PollValidationException("Refused.")),
            });
        Services.AddSingleton(polls);
        PollDto shown = VotedPoll(70);
        List<PollView.Change> raised = [];
        IRenderedComponent<PollView> cut = Render<PollView>(p => p
            .Add(c => c.Poll, shown).Add(c => c.CurrentUserId, 5).Add(c => c.CanManage, true)
            .Add(c => c.OnPollChanged, (PollView.Change change) => raised.Add(change)));
        await cut.FindButton("Close now").ClickAsync(new());
        await cut.FindButton("Close poll").ClickAsync(new());
        raised.Should().ContainSingle("a read of the host's, begun before the close, is not to pass for a newer one").Which.Should().Be(new PollView.Change(shown, shown));
        cut.Find("[role=alert]").TextContent.Should().Contain("Your action went through").And.Contain("Reload the page");

        if (then.Contains("vote")) await cut.FindButton("Retract vote").ClickAsync(new());
        else cut.Render(p => p.Add(c => c.Poll, stays ? shown : shown with { }));

        cut.Markup.Contains("Your action went through, but the poll shown here is out of date").Should().Be(stays);
        cut.SignInLinks().Should().Be(then == "a refused vote" ? 1 : 0);
    }

    [Fact]
    public async Task CloseNow_AsksFirst_AndEndsTheVoting_OnlyOnceAgreedTo()
    {
        List<object?> closed = [];
        IPollWriteService polls = ScriptedProxy.Create<IPollWriteService>(out ScriptedProxy script);
        script
            .On(nameof(IPollWriteService.ClosePollAsync), args => { closed.Add(args[0]); return Task.CompletedTask; })
            .On(nameof(IPollReadService.GetPollAsync), _ => Task.FromResult<PollDto?>(VotedPoll(70) with { Status = PollStatus.Closed }));
        Services.AddSingleton(polls);
        IRenderedComponent<PollView> cut = Render<PollView>(p => p
            .Add(c => c.Poll, VotedPoll(70)).Add(c => c.CurrentUserId, 5).Add(c => c.CanManage, true));

        await cut.FindButton("Close now").ClickAsync(new());
        cut.Find("[role=dialog] p").TextContent.Should().Contain("\"Favorite region\"").And.Contain("cannot be opened again");
        await cut.FindButton("Cancel").ClickAsync(new());
        cut.FindAll("[role=dialog]").Should().BeEmpty();
        closed.Should().BeEmpty();

        await cut.FindButton("Close now").ClickAsync(new());
        await cut.FindButton("Close poll").ClickAsync(new());
        cut.FindAll("[role=dialog]").Should().BeEmpty();
        closed.Should().Equal(7);
        cut.FindAll("button").Select(b => b.TextContent.Trim()).Should().Equal("Delete");
    }

    [Fact]
    public void PublicVoterName_LinksToTheVotersProfileRoute()
    {
        // The voter link pointed at /profile/{id}, a route that does not exist (404) — found in the
        // WU-AccessGateSweep2 browser pass. Profiles live at /user/{id}.
        PollDto poll = VotedPoll(70) with
        {
            Options =
            [
                new PollOptionResultDto(70, "Sinnoh", 0, 1, [new PollVoterDto(12, "voter")]),
                new PollOptionResultDto(71, "Johto", 1, 0, []),
            ],
        };
        IRenderedComponent<PollView> cut = Render<PollView>(p => p
            .Add(c => c.Poll, poll)
            .Add(c => c.CurrentUserId, 5));

        cut.FindAll("a").Single(a => a.TextContent.Trim() == "voter")
            .GetAttribute("href").Should().Be("/user/12");
    }

    [Fact]
    public void AnonymizedVoter_RendersDeletedUser_AsPlainText_AndKeepsTheCount()
    {
        // Owner ruling (WU-UserDeletion): a deleted account's vote survives with a null UserId. The
        // voter list renders it as "[deleted user]" rather than omitting it, so the list's length keeps
        // matching the option's count — and it is never a link (there is no profile to go to).
        PollDto poll = VotedPoll(70) with
        {
            TotalVoterCount = 2,
            Options =
            [
                new PollOptionResultDto(70, "Sinnoh", 0, 2,
                    [new PollVoterDto(12, "voter"), new PollVoterDto(null, null)]),
                new PollOptionResultDto(71, "Johto", 1, 0, []),
            ],
        };
        IRenderedComponent<PollView> cut = Render<PollView>(p => p
            .Add(c => c.Poll, poll)
            .Add(c => c.CurrentUserId, 5));

        cut.Markup.Should().Contain("[deleted user]");
        cut.FindAll("a").Should().ContainSingle(a => a.GetAttribute("href")!.StartsWith("/user/"),
            "only the live voter links to a profile");
        cut.FindAll("a").Should().NotContain(a => a.TextContent.Contains("[deleted user]"));
        cut.FindAll("span").Should().Contain(s => s.TextContent.Trim() == "2",
            "the option's count is rendered unchanged");
        cut.Markup.Should().Contain("2 voters");
    }

    /// <summary>The server stored the vote and could not read the poll for its answer: no refusal, which would have it sent again.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AVoteAnsweredWithoutThePoll_WentThrough_AndThePollIsReadAgain(bool inVain)
    {
        PollDto shown = VotedPoll(70) with { ViewerVotedOptionIds = [] }, stored = VotedPoll(71);
        IPollWriteService polls = ScriptedProxy.Create<IPollWriteService>(out ScriptedProxy script);
        script
            .On(nameof(IPollWriteService.VoteAsync), _ => Task.FromResult<PollDto?>(null))
            .On(nameof(IPollReadService.GetPollAsync), _ => inVain
                ? Task.FromException<PollDto?>(new InvalidOperationException("A fault."))
                : Task.FromResult<PollDto?>(stored));
        Services.AddSingleton(polls);
        List<PollView.Change> raised = [];
        IRenderedComponent<PollView> cut = Render<PollView>(p => p
            .Add(c => c.Poll, shown).Add(c => c.CurrentUserId, 5).Add(c => c.OnPollChanged, (PollView.Change change) => raised.Add(change)));
        cut.FindAll("input[name='poll-7']")[1].Change(true);

        await cut.FindButton("Vote").ClickAsync(new());

        raised.Should().Equal(new PollView.Change(shown, inVain ? shown : stored));
        cut.FindAll("input[name='poll-7']")[1].HasAttribute("checked").Should().BeTrue();
        cut.FindAll("[role=alert]").Should().HaveCount(inVain ? 1 : 0);
        cut.Markup.Contains("Your action went through, but the poll shown here is out of date").Should().Be(inVain);
    }

    /// <summary>What was ticked as the vote was taken back is not taken for a pick made since, whoever read the poll after it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AVoteTakenBack_LeavesNothingTicked(bool answeredWithoutThePoll)
    {
        PollDto stored = VotedPoll(70) with { ViewerVotedOptionIds = [] };
        IPollWriteService polls = ScriptedProxy.Create<IPollWriteService>(out ScriptedProxy script);
        script
            .On(nameof(IPollWriteService.VoteAsync), _ => Task.FromResult(answeredWithoutThePoll ? null : stored))
            .On(nameof(IPollReadService.GetPollAsync), _ => Task.FromResult<PollDto?>(stored));
        Services.AddSingleton(polls);
        IRenderedComponent<PollView> cut = Render<PollView>(p => p.Add(c => c.Poll, VotedPoll(70)).Add(c => c.CurrentUserId, 5));
        cut.FindAll("input[name='poll-7']")[1].Change(true);

        await cut.FindButton("Retract vote").ClickAsync(new());

        cut.FindAll("input[name='poll-7']").Should().NotContain(i => i.HasAttribute("checked"));
        cut.FindButton("Vote").HasAttribute("disabled").Should().BeTrue();
    }

    /// <summary>Records the last vote and returns a scripted result; every other member is unused.</summary>
    private sealed class FakePollWriteService : IPollWriteService
    {
        public PollDto? NextVoteResult { get; set; }
        public (int PollId, int[] OptionIds, bool Anonymously)? LastVote { get; private set; }

        public Task<PollDto?> VoteAsync(int pollId, int[] optionIds, bool voteAnonymously, PollAnonymityMode anonymityShown)
        {
            LastVote = (pollId, optionIds, voteAnonymously);
            return Task.FromResult(NextVoteResult);
        }

        public Task<int> CreateSitePollAsync(PollEditDto dto) => throw new NotSupportedException();
        public Task<int> CreateBlogPostPollAsync(int blogPostId, PollEditDto dto) => throw new NotSupportedException();
        public Task UpdatePollAsync(int pollId, PollEditDto dto) => throw new NotSupportedException();
        public Task ClosePollAsync(int pollId) => throw new NotSupportedException();
        public Task SetSitePollArchivedAsync(int pollId, bool archived) => throw new NotSupportedException();
        public Task DeletePollAsync(int pollId) => throw new NotSupportedException();
        public Task<PollDto[]> GetSitePollsAsync(bool includeArchived) => throw new NotSupportedException();
        public Task<PollDto[]> GetPollsForBlogPostAsync(int blogPostId) => throw new NotSupportedException();
        public Task<PollDto?> GetPollAsync(int pollId) => Task.FromResult<PollDto?>(null); // hidden from the viewer
    }
}
