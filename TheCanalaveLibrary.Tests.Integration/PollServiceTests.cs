using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Integration tests for <see cref="IPollWriteService"/> / <see cref="IPollReadService"/> and
/// <see cref="PollEditNotificationSweeper"/> (WU-Polls; settled 2026-07-12).
///
/// <b>Seeding plan (canalave-conventions/testing.md's integration rules):</b>
/// <list type="bullet">
///   <item><description><b>Per-test seeding:</b> <c>InitializeAsync</c> seeds four users via
///   <c>SeedUserAsync</c> — a moderator (site-poll owner), a blog author, and two voters. Never
///   queried by name; ids only.</description></item>
///   <item><description><b>FK parents:</b> <c>SitePoll.OwnerId</c> ← the seeded moderator.
///   <c>BlogPostPoll.BlogPostId</c> ← a <c>ProfileBlogPost</c> seeded via
///   <see cref="IntegrationTestBase.SeedProfileBlogPostAsync"/> with the seeded author as
///   FK parent. Votes reference options created by the service itself.</description></item>
///   <item><description><b>Count-sensitive:</b> none — polls have no numeric limits beyond
///   min-2 options (validated, not counted).</description></item>
/// </list>
/// Tier: Integration (Testcontainers Postgres; Respawn reset per test; PollEditNotificationWorker
/// removed by TestAppFactory — tests drive the sweeper directly).
/// </summary>
[Collection("Postgres")]
public class PollServiceTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _modId;
    private int _authorId;
    private int _voterId;
    private int _voter2Id;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _modId    = await SeedUserAsync("Mod");
        _authorId = await SeedUserAsync("Author");
        _voterId  = await SeedUserAsync("Voter");
        _voter2Id = await SeedUserAsync("Voter2");
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────

    private IServiceScope NewScope() => Factory.Services.CreateScope();

    private static PollEditDto NewDto(
        string name = "Favorite starter?",
        bool allowMultiple = false,
        PollResultsVisibility visibility = PollResultsVisibility.Always,
        PollAnonymityMode anonymity = PollAnonymityMode.Anonymous,
        DateTime? opened = null,
        DateTime? closed = null,
        params string[] options) => new()
    {
        PollName = name,
        AllowMultiple = allowMultiple,
        ResultsVisibility = visibility,
        AnonymityMode = anonymity,
        DateOpened = opened,
        DateClosed = closed,
        Options = (options.Length > 0 ? options : ["Turtwig", "Chimchar", "Piplup"])
            .Select(t => new PollOptionEditDto(null, t)).ToList(),
    };

    private async Task<int> CreateSitePollAsync(PollEditDto? dto = null)
    {
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using IServiceScope scope = NewScope();
        IPollWriteService service = scope.ServiceProvider.GetRequiredService<IPollWriteService>();
        return await service.CreateSitePollAsync(dto ?? NewDto());
    }

    private async Task<PollDto> GetPollAsync(int pollId, int? asUserId, bool asMod = false)
    {
        SetActiveUser(asUserId is int uid
            ? asMod ? FakeActiveUserContext.Moderator(uid) : FakeActiveUserContext.AuthenticatedUser(uid, false)
            : FakeActiveUserContext.Anonymous());
        using IServiceScope scope = NewScope();
        IPollReadService service = scope.ServiceProvider.GetRequiredService<IPollReadService>();
        PollDto? poll = await service.GetPollAsync(pollId);
        poll.Should().NotBeNull();
        return poll!;
    }

    /// <summary>Votes from a page read just before, or from one that showed the poll as <paramref name="shown"/>.</summary>
    private async Task<PollDto> VoteAsync(
        int pollId, int userId, int[] optionIds, bool anonymously = false, PollAnonymityMode? shown = null)
    {
        SetActiveUser(userId);
        using IServiceScope scope = NewScope();
        IPollWriteService service = scope.ServiceProvider.GetRequiredService<IPollWriteService>();
        // Every poll here is visible to its voter, so the owner ruling's null (a withdrawal from a hidden poll —
        // ParentVisibilityContractTests) never arises.
        PollDto? result = await service.VoteAsync(
            pollId, optionIds, anonymously, shown ?? (await service.GetPollAsync(pollId))!.AnonymityMode);
        result.Should().NotBeNull();
        return result!;
    }

    // ── Create: permissions + persisted config ───────────────────────────────────

    [Fact]
    public async Task CreateSitePoll_AsModerator_PersistsConfig()
    {
        int pollId = await CreateSitePollAsync(NewDto(
            allowMultiple: true,
            visibility: PollResultsVisibility.AfterClose,
            anonymity: PollAnonymityMode.VoterChoice));

        PollDto poll = await GetPollAsync(pollId, _voterId);
        poll.AllowMultiple.Should().BeTrue();
        poll.ResultsVisibility.Should().Be(PollResultsVisibility.AfterClose);
        poll.AnonymityMode.Should().Be(PollAnonymityMode.VoterChoice);
        poll.OwnerId.Should().Be(_modId);
        poll.Status.Should().Be(PollStatus.Open);          // null DateOpened = open immediately
        poll.DateClosed.Should().BeNull();                  // indefinite
        poll.Options.Should().HaveCount(3);
        poll.Options.Select(o => o.SortOrder).Should().BeInAscendingOrder();
    }

    [Fact]
    public async Task CreateSitePoll_AsRegularUser_Throws()
    {
        SetActiveUser(_voterId);
        using IServiceScope scope = NewScope();
        IPollWriteService service = scope.ServiceProvider.GetRequiredService<IPollWriteService>();

        Func<Task> act = () => service.CreateSitePollAsync(NewDto());
        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task CreateBlogPostPoll_AsAuthor_Creates_AsOther_Throws()
    {
        int blogPostId = await SeedProfileBlogPostAsync(_authorId);

        SetActiveUser(_authorId);
        using (IServiceScope scope = NewScope())
        {
            IPollWriteService service = scope.ServiceProvider.GetRequiredService<IPollWriteService>();
            int pollId = await service.CreateBlogPostPollAsync(blogPostId, NewDto());
            PollDto poll = await GetPollAsync(pollId, _authorId);
            poll.BlogPostId.Should().Be(blogPostId);
        }

        SetActiveUser(_voterId);
        using (IServiceScope scope = NewScope())
        {
            IPollWriteService service = scope.ServiceProvider.GetRequiredService<IPollWriteService>();
            Func<Task> act = () => service.CreateBlogPostPollAsync(blogPostId, NewDto());
            await act.Should().ThrowAsync<UnauthorizedAccessException>();
        }
    }

    [Fact]
    public async Task CreatePoll_FewerThanTwoOptions_ThrowsValidation()
    {
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using IServiceScope scope = NewScope();
        IPollWriteService service = scope.ServiceProvider.GetRequiredService<IPollWriteService>();

        Func<Task> act = () => service.CreateSitePollAsync(NewDto(options: ["Only one"]));
        await act.Should().ThrowAsync<PollValidationException>();
    }

    // ── List queries (regression net for the SitePoll/BlogPostPoll coercion bug —
    //    a child-typed OfType source broke ProjectAsync's cross-child casts; found via
    //    browser verification 2026-07-12) ─────────────────────────────────────────

    [Fact]
    public async Task GetSitePolls_FiltersArchived_AndListsBoth()
    {
        int activeId = await CreateSitePollAsync(NewDto("Active poll"));
        int archivedId = await CreateSitePollAsync(NewDto("Archived poll"));

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using (IServiceScope scope = NewScope())
        {
            await scope.ServiceProvider.GetRequiredService<IPollWriteService>()
                .SetSitePollArchivedAsync(archivedId, true);
        }

        SetActiveUser(_voterId);
        using IServiceScope readScope = NewScope();
        IPollReadService read = readScope.ServiceProvider.GetRequiredService<IPollReadService>();

        PollDto[] activeOnly = await read.GetSitePollsAsync(includeArchived: false);
        activeOnly.Select(p => p.PollId).Should().Contain(activeId).And.NotContain(archivedId);

        PollDto[] all = await read.GetSitePollsAsync(includeArchived: true);
        all.Select(p => p.PollId).Should().Contain([activeId, archivedId]);
        all.Single(p => p.PollId == archivedId).IsArchived.Should().BeTrue();
    }

    [Fact]
    public async Task GetPollsForBlogPost_ReturnsOnlyThatPostsPolls()
    {
        int blogPostId = await SeedProfileBlogPostAsync(_authorId);
        int otherPostId = await SeedProfileBlogPostAsync(_authorId);
        await CreateSitePollAsync(); // site poll must NOT leak into the blog list

        SetActiveUser(_authorId);
        int pollId;
        using (IServiceScope scope = NewScope())
        {
            IPollWriteService service = scope.ServiceProvider.GetRequiredService<IPollWriteService>();
            pollId = await service.CreateBlogPostPollAsync(blogPostId, NewDto("Blog poll"));
            await service.CreateBlogPostPollAsync(otherPostId, NewDto("Other post's poll"));
        }

        SetActiveUser(_voterId);
        using IServiceScope readScope = NewScope();
        IPollReadService read = readScope.ServiceProvider.GetRequiredService<IPollReadService>();

        PollDto[] polls = await read.GetPollsForBlogPostAsync(blogPostId);
        polls.Should().ContainSingle(p => p.PollId == pollId);
        polls.Should().OnlyContain(p => p.BlogPostId == blogPostId);
    }

    // ── Voting ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Vote_SingleChoice_ReplacesPriorVote()
    {
        int pollId = await CreateSitePollAsync();
        PollDto poll = await GetPollAsync(pollId, _voterId);
        int optionA = poll.Options[0].PollOptionId;
        int optionB = poll.Options[1].PollOptionId;

        PollDto after = await VoteAsync(pollId, _voterId, [optionA]);
        after.ViewerVotedOptionIds.Should().Equal(optionA);

        after = await VoteAsync(pollId, _voterId, [optionB]);
        after.ViewerVotedOptionIds.Should().Equal(optionB);
        after.Options.Single(o => o.PollOptionId == optionA).VoteCount.Should().Be(0);
        after.Options.Single(o => o.PollOptionId == optionB).VoteCount.Should().Be(1);
    }

    [Fact]
    public async Task Vote_SingleChoice_TwoOptions_ThrowsValidation()
    {
        int pollId = await CreateSitePollAsync();
        PollDto poll = await GetPollAsync(pollId, _voterId);

        Func<Task> act = () => VoteAsync(pollId, _voterId,
            [poll.Options[0].PollOptionId, poll.Options[1].PollOptionId]);
        await act.Should().ThrowAsync<PollValidationException>();
    }

    [Fact]
    public async Task Vote_MultiChoice_AcceptsSeveral_AndRetractAll()
    {
        int pollId = await CreateSitePollAsync(NewDto(allowMultiple: true));
        PollDto poll = await GetPollAsync(pollId, _voterId);
        int[] picks = [poll.Options[0].PollOptionId, poll.Options[2].PollOptionId];

        PollDto after = await VoteAsync(pollId, _voterId, picks);
        after.ViewerVotedOptionIds.Should().BeEquivalentTo(picks);
        after.TotalVoterCount.Should().Be(1); // one distinct voter, two option rows

        after = await VoteAsync(pollId, _voterId, []); // retract everything
        after.ViewerVotedOptionIds.Should().BeEmpty();
        after.TotalVoterCount.Should().Be(0);
    }

    [Fact]
    public async Task Vote_OnPendingPoll_Throws()
    {
        int pollId = await CreateSitePollAsync(NewDto(opened: DateTime.UtcNow.AddDays(1)));
        PollDto poll = await GetPollAsync(pollId, _voterId, asMod: false);
        poll.Status.Should().Be(PollStatus.Pending);

        Func<Task> act = async () =>
        {
            PollDto asMod = await GetPollAsync(pollId, _modId, asMod: true);
            await VoteAsync(pollId, _voterId, [asMod.Options[0].PollOptionId]);
        };
        await act.Should().ThrowAsync<PollValidationException>();
    }

    [Fact]
    public async Task Vote_OnClosedPoll_Throws()
    {
        int pollId = await CreateSitePollAsync();
        PollDto poll = await GetPollAsync(pollId, _voterId);
        int optionId = poll.Options[0].PollOptionId;

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using (IServiceScope scope = NewScope())
        {
            await scope.ServiceProvider.GetRequiredService<IPollWriteService>().ClosePollAsync(pollId);
        }

        Func<Task> act = () => VoteAsync(pollId, _voterId, [optionId]);
        await act.Should().ThrowAsync<PollValidationException>();
    }

    // ── Results visibility + anonymity (server-side enforcement) ─────────────────

    [Fact]
    public async Task AfterVoteVisibility_HidesCountsFromNonVoter_ShowsAfterVote_HidesAfterRetract()
    {
        int pollId = await CreateSitePollAsync(NewDto(visibility: PollResultsVisibility.AfterVote));
        PollDto asMod = await GetPollAsync(pollId, _modId, asMod: true);
        int optionId = asMod.Options[0].PollOptionId;
        await VoteAsync(pollId, _voter2Id, [optionId]); // someone else's vote to hide/reveal

        // Non-voter: zeroed server-side.
        PollDto poll = await GetPollAsync(pollId, _voterId);
        poll.ResultsVisibleToViewer.Should().BeFalse();
        poll.TotalVoterCount.Should().Be(0);
        poll.Options.Should().OnlyContain(o => o.VoteCount == 0);

        // After voting: visible.
        PollDto after = await VoteAsync(pollId, _voterId, [optionId]);
        after.ResultsVisibleToViewer.Should().BeTrue();
        after.Options.Single(o => o.PollOptionId == optionId).VoteCount.Should().Be(2);

        // Retract: hidden again (settled 2026-07-12 — pure function of current state).
        PollDto retracted = await VoteAsync(pollId, _voterId, []);
        retracted.ResultsVisibleToViewer.Should().BeFalse();
        retracted.Options.Should().OnlyContain(o => o.VoteCount == 0);
    }

    [Fact]
    public async Task AnonymousMode_NeverExposesVoterNames()
    {
        int pollId = await CreateSitePollAsync(NewDto(anonymity: PollAnonymityMode.Anonymous));
        PollDto poll = await GetPollAsync(pollId, _voterId);
        await VoteAsync(pollId, _voterId, [poll.Options[0].PollOptionId]);

        PollDto asOther = await GetPollAsync(pollId, _voter2Id);
        asOther.Options.Should().OnlyContain(o => o.PublicVoters.Length == 0);
    }

    [Fact]
    public async Task VoterChoiceMode_HonorsPerVoterOptOut()
    {
        int pollId = await CreateSitePollAsync(NewDto(anonymity: PollAnonymityMode.VoterChoice));
        PollDto poll = await GetPollAsync(pollId, _voterId);
        int optionId = poll.Options[0].PollOptionId;

        await VoteAsync(pollId, _voterId, [optionId], anonymously: false);  // public
        await VoteAsync(pollId, _voter2Id, [optionId], anonymously: true);  // opted out

        PollDto result = await GetPollAsync(pollId, _authorId);
        PollOptionResultDto option = result.Options.Single(o => o.PollOptionId == optionId);
        option.VoteCount.Should().Be(2);
        option.PublicVoters.Should().ContainSingle(v => v.UserId == _voterId);
        option.PublicVoters.Should().NotContain(v => v.UserId == _voter2Id);

        PollDto voter2View = await GetPollAsync(pollId, _voter2Id);
        voter2View.ViewerVotedAnonymously.Should().BeTrue();

        // The same options sent again with the other choice: each vote stays, and its name follows.
        await VoteAsync(pollId, _voterId, [optionId], anonymously: true);
        await VoteAsync(pollId, _voter2Id, [optionId], anonymously: false);

        option = (await GetPollAsync(pollId, _authorId)).Options.Single(o => o.PollOptionId == optionId);
        option.VoteCount.Should().Be(2);
        option.PublicVoters.Should().ContainSingle().Which.UserId.Should().Be(_voter2Id);
    }

    [Theory]
    [InlineData(PollAnonymityMode.Anonymous, PollAnonymityMode.Public, "*now shows the name of everyone who votes. *")]
    [InlineData(PollAnonymityMode.Anonymous, PollAnonymityMode.VoterChoice, "*unless they choose to hide it*")]
    [InlineData(PollAnonymityMode.VoterChoice, PollAnonymityMode.Public, "*now shows the name of everyone who votes. *")]
    [InlineData(PollAnonymityMode.Public, PollAnonymityMode.Anonymous, "*no longer shows the names*")]
    public async Task AVote_FromAPageReadBeforeTheAnonymityChanged_IsRefused_ButNotAWithdrawal(
        PollAnonymityMode shown, PollAnonymityMode now, string message)
    {
        int pollId = await CreateSitePollAsync(NewDto(anonymity: shown));
        int[] options = [.. (await GetPollAsync(pollId, _voterId)).Options.Select(o => o.PollOptionId)];
        PollEditDto edit = NewDto(anonymity: now);
        edit.Options = [new(options[1], "Chimchar"), new(options[2], "Piplup"), new(null, "Rowlet")];
        edit.RemovedOptionVotes = new() { [options[0]] = 0 };
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using (IServiceScope scope = NewScope())
            await scope.ServiceProvider.GetRequiredService<IPollWriteService>().UpdatePollAsync(pollId, edit);

        foreach (int picked in options[..2]) // the first is gone, which is not all there is to say
            await FluentActions.Awaiting(() => VoteAsync(pollId, _voterId, [picked], anonymously: true, shown))
                .Should().ThrowAsync<PollValidationException>().WithMessage(message);

        (await VoteAsync(pollId, _voterId, [], shown: shown)).ConfigLocked.Should().BeFalse("nothing was stored, nor is there anything to take back");
        (await VoteAsync(pollId, _voterId, [options[1]], shown: now)).ViewerVotedOptionIds.Should().Equal(options[1]);
        (await VoteAsync(pollId, _voterId, [], shown: shown)).ViewerVotedOptionIds.Should().BeEmpty("a vote can always be taken back");
    }

    [Fact]
    public async Task AVoteOverHttp_ReachesTheServiceWithTheAnonymityThePageShowed()
    {
        int pollId = await CreateSitePollAsync(NewDto(anonymity: PollAnonymityMode.Public));
        int option = (await GetPollAsync(pollId, _voterId)).Options[0].PollOptionId;
        ClientPollWriteService client = new(Factory.CreateClient());

        await client.Invoking(c => c.VoteAsync(pollId, [option], voteAnonymously: false, PollAnonymityMode.Anonymous))
            .Should().ThrowAsync<PollValidationException>().WithMessage("This poll now shows the name of everyone who votes. *");
        (await client.VoteAsync(pollId, [option], voteAnonymously: false, PollAnonymityMode.Public))!
            .ViewerVotedOptionIds.Should().Equal(option);
    }

    // ── Update: config lock + option reconcile + LastEditedAt stamping ───────────

    [Fact]
    public async Task Update_BeforeVotes_ChangesConfig()
    {
        int pollId = await CreateSitePollAsync(NewDto(allowMultiple: false));
        PollEditDto dto = NewDto(allowMultiple: true);
        dto.Options = [.. (await GetPollAsync(pollId, _modId, asMod: true)).Options.Select(o => new PollOptionEditDto(o.PollOptionId, o.Text))];

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using IServiceScope scope = NewScope();
        IPollWriteService service = scope.ServiceProvider.GetRequiredService<IPollWriteService>();
        await service.UpdatePollAsync(pollId, dto);

        PollDto poll = await GetPollAsync(pollId, _voterId);
        poll.AllowMultiple.Should().BeTrue();
        poll.ConfigLocked.Should().BeFalse();
    }

    [Fact]
    public async Task Update_ConfigChangeAfterVotes_ThrowsLockError()
    {
        int pollId = await CreateSitePollAsync(NewDto(allowMultiple: false));
        PollDto poll = await GetPollAsync(pollId, _voterId);
        await VoteAsync(pollId, _voterId, [poll.Options[0].PollOptionId]);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using IServiceScope scope = NewScope();
        IPollWriteService service = scope.ServiceProvider.GetRequiredService<IPollWriteService>();

        Func<Task> act = () => service.UpdatePollAsync(pollId, NewDto(allowMultiple: true));
        await act.Should().ThrowAsync<PollValidationException>()
            .Where(e => e.Message.Contains("locked"));
    }

    // ── Close date vs. the effective open date (WU-SchemaHardening, ck_base_polls_dates) ──
    // PollEditDto.CanSave compares only when both dates are sent. These two paths used to persist
    // date_closed < date_opened; since the CHECK they would be its raw 500. The service now answers 400.

    [Fact]
    public async Task CreatePoll_CloseDateInThePast_WithNoOpenDate_ThrowsValidation()
    {
        Func<Task> act = () => CreateSitePollAsync(NewDto(closed: DateTime.UtcNow.AddDays(-1)));

        await act.Should().ThrowAsync<PollValidationException>()
            .Where(e => e.Errors.Contains(PollEditDto.CloseBeforeOpenMessage),
                "the open date defaults to now, and the close date is before it");

        using IServiceScope scope = NewScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.Polls.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task CreateBlogPostPoll_CloseDateInThePast_WithNoOpenDate_ThrowsValidation()
    {
        // The blog-post create path carries its own copy of the check (WU-SchemaHardening review fixes,
        // 2026-10-13: only the site-poll path was tested).
        int blogPostId = await SeedProfileBlogPostAsync(_authorId);

        Func<Task> act = () => CreateBlogPollAsync(blogPostId, NewDto(closed: DateTime.UtcNow.AddDays(-1)));

        await act.Should().ThrowAsync<PollValidationException>()
            .Where(e => e.Errors.Contains(PollEditDto.CloseBeforeOpenMessage),
                "the open date defaults to now, and the close date is before it");

        using IServiceScope scope = NewScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.Polls.CountAsync()).Should().Be(0);
    }

    /// <summary>Saves the poll's editor with its open date cleared, which its form says means immediately.</summary>
    private async Task ClearOpenDateAsync(int pollId, DateTime? closed = null)
    {
        PollEditDto dto = NewDto(opened: null, closed: closed);
        dto.Options = [.. (await GetPollAsync(pollId, _modId, asMod: true)).Options.Select(o => new PollOptionEditDto(o.PollOptionId, o.Text))];
        using IServiceScope scope = NewScope();
        await scope.ServiceProvider.GetRequiredService<IPollWriteService>().UpdatePollAsync(pollId, dto);
    }

    [Theory]
    [InlineData(-2, -3)] // open already, so it keeps its open date
    [InlineData(2, -1)]  // not open yet, so it would open now
    public async Task UpdatePoll_CloseDateBeforeTheOpenDateItWouldHave_ThrowsValidation(int openedInDays, int closedInDays)
    {
        int pollId = await CreateSitePollAsync(NewDto(opened: DateTime.UtcNow.AddDays(openedInDays)));
        PollDto before = await GetPollAsync(pollId, _modId, asMod: true);

        await FluentActions.Awaiting(() => ClearOpenDateAsync(pollId, closed: DateTime.UtcNow.AddDays(closedInDays)))
            .Should().ThrowAsync<PollValidationException>()
            .Where(e => e.Errors.Contains(PollEditDto.CloseBeforeOpenMessage));

        PollDto after = await GetPollAsync(pollId, _modId, asMod: true);
        (after.DateOpened, after.DateClosed).Should().Be((before.DateOpened, null), "the refused update wrote nothing");
    }

    // The update took the blank date for "keep the open date", so the poll stayed closed until then without a word.
    [Fact]
    public async Task UpdatePoll_WithItsOpenDateCleared_OpensAScheduledPollAtOnce()
    {
        int pollId = await CreateSitePollAsync(NewDto(opened: DateTime.UtcNow.AddDays(2)));
        (await GetPollAsync(pollId, _voterId)).Status.Should().Be(PollStatus.Pending);

        await ClearOpenDateAsync(pollId, closed: DateTime.UtcNow.AddDays(1));

        PollDto poll = await GetPollAsync(pollId, _voterId);
        poll.Status.Should().Be(PollStatus.Open);
        (await VoteAsync(pollId, _voterId, [poll.Options[0].PollOptionId])).ConfigLocked.Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdatePoll_WithItsOpenDateCleared_LeavesAnOpenPollItsDate(bool voted)
    {
        int pollId = await CreateSitePollAsync(NewDto(opened: DateTime.UtcNow.AddDays(-2)));
        PollDto before = await GetPollAsync(pollId, _voterId);
        if (voted) await VoteAsync(pollId, _voterId, [before.Options[0].PollOptionId]);

        await ClearOpenDateAsync(pollId);

        (await GetPollAsync(pollId, _voterId)).DateOpened.Should().Be(before.DateOpened);
    }

    [Fact]
    public async Task Update_OptionReconcile_KeepsVotesOnRetained_DropsVotesOnDeleted()
    {
        int pollId = await CreateSitePollAsync();
        PollDto poll = await GetPollAsync(pollId, _voterId);
        int keepId = poll.Options[0].PollOptionId;   // "Turtwig" — voter votes here
        int dropId = poll.Options[2].PollOptionId;   // "Piplup" — voter2 votes here, then deleted
        await VoteAsync(pollId, _voterId, [keepId]);
        await VoteAsync(pollId, _voter2Id, [dropId]);

        // Rename retained, delete Piplup, add a new option, reverse order.
        PollEditDto dto = NewDto();
        dto.Options =
        [
            new PollOptionEditDto(null, "Eevee"),                       // new, index 0
            new PollOptionEditDto(poll.Options[1].PollOptionId, "Chimchar"),
            new PollOptionEditDto(keepId, "Turtwig (the best)"),        // renamed, moved last
        ];
        dto.RemovedOptionVotes = new() { [dropId] = 1 };

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using (IServiceScope scope = NewScope())
        {
            await scope.ServiceProvider.GetRequiredService<IPollWriteService>()
                .UpdatePollAsync(pollId, dto);
        }

        PollDto updated = await GetPollAsync(pollId, _modId, asMod: true);
        updated.Options.Should().HaveCount(3);
        updated.Options.Select(o => o.Text).Should()
            .ContainInOrder("Eevee", "Chimchar", "Turtwig (the best)");
        updated.Options.Single(o => o.PollOptionId == keepId).VoteCount.Should().Be(1); // vote survived rename+move
        updated.Options.Should().NotContain(o => o.PollOptionId == dropId);
        updated.TotalVoterCount.Should().Be(1);   // voter2's vote cascaded away with Piplup
    }

    /// <summary>The editor was asked about one vote on the option it removes, and a second was cast before its save, or is
    /// being cast beside it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Update_RemovingAnOptionWithMoreVotesThanAgreedTo_IsRefusedWhole_NamingThem(bool castBesideTheSave)
    {
        int pollId = await CreateSitePollAsync();   // Turtwig, Chimchar, Piplup
        int[] ids = (await GetPollAsync(pollId, _voterId)).Options.Select(o => o.PollOptionId).ToArray();
        await VoteAsync(pollId, _voterId, [ids[2]]);
        if (!castBesideTheSave) await VoteAsync(pollId, _voter2Id, [ids[2]]);
        PollEditDto dto = NewDto(name: "Renamed");
        dto.Options = [new(ids[0], "Turtwig"), new(ids[1], "Chimchar")];
        dto.RemovedOptionVotes = new() { [ids[2]] = 1 };

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using IServiceScope scope = NewScope();
        IPollWriteService polls = scope.ServiceProvider.GetRequiredService<IPollWriteService>();
        async Task RefusedAsync() => (await polls.Awaiting(p => p.UpdatePollAsync(pollId, dto)).Should().ThrowAsync<PollValidationException>())
            .Which.Errors.Should().ContainSingle(e => e.Contains("\"Piplup\" has 2 votes"));
        if (castBesideTheSave)
            await WhileUncommittedAsync($"""
                SELECT 1 FROM base_polls WHERE poll_id = {pollId} FOR SHARE;
                INSERT INTO poll_votes (poll_id, poll_option_id, user_id, allow_multiple, is_anonymous)
                VALUES ({pollId}, {ids[2]}, {_voter2Id}, FALSE, FALSE)
                """, RefusedAsync);
        else
            await RefusedAsync();

        PollDto kept = (await polls.GetPollAsync(pollId))!;
        kept.PollName.Should().Be("Favorite starter?");
        kept.Options.Select(o => o.VoteCount).Should().Equal(0, 0, 2);

        dto.RemovedOptionVotes[ids[2]] = 2;
        await polls.UpdatePollAsync(pollId, dto);
        (await polls.GetPollAsync(pollId))!.Options.Select(o => o.Text).Should().Equal("Turtwig", "Chimchar");
    }

    [Fact]
    public async Task Update_AnOptionAddedSinceTheEditorWasOpened_StaysWithItsVotes_AfterTheListedOnes()
    {
        int pollId = await CreateSitePollAsync();   // Turtwig, Chimchar, Piplup
        int[] ids = (await GetPollAsync(pollId, _voterId)).Options.Select(o => o.PollOptionId).ToArray();
        // Two editors opened on the same three options, and both take Piplup off.
        PollEditDto stale = NewDto();
        stale.Options = [new(ids[1], "Chimchar"), new(null, "Eevee"), new(ids[0], "Turtwig")];
        stale.RemovedOptionVotes = new() { [ids[2]] = 0 };
        PollEditDto other = NewDto();
        other.Options = [new(ids[0], "Turtwig"), new(null, "Buneary"), new(null, "Shinx"), new(ids[1], "Chimchar")];
        other.RemovedOptionVotes = new() { [ids[2]] = 0 };

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using (IServiceScope scope = NewScope())
            await scope.ServiceProvider.GetRequiredService<IPollWriteService>().UpdatePollAsync(pollId, other);
        int bunearyId = (await GetPollAsync(pollId, _voterId)).Options.Single(o => o.Text == "Buneary").PollOptionId;
        await VoteAsync(pollId, _voterId, [bunearyId]);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using (IServiceScope scope = NewScope())
            await scope.ServiceProvider.GetRequiredService<IPollWriteService>().UpdatePollAsync(pollId, stale);

        PollDto updated = await GetPollAsync(pollId, _modId, asMod: true);
        updated.Options.OrderBy(o => o.SortOrder).Select(o => (o.Text, o.VoteCount)).Should()
            .Equal(("Chimchar", 0), ("Eevee", 0), ("Turtwig", 0), ("Buneary", 1), ("Shinx", 0));
        updated.Options.Single(o => o.Text == "Buneary").PollOptionId.Should().Be(bunearyId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Update_TheTextOfAnOptionAddedSinceTheEditorWasOpened_IsRefused_NotA500(bool renamed)
    {
        int pollId = await CreateSitePollAsync();   // Turtwig, Chimchar, Piplup
        int[] ids = (await GetPollAsync(pollId, _voterId)).Options.Select(o => o.PollOptionId).ToArray();
        // The editor never listed Piplup.
        PollEditDto dto = NewDto();
        dto.Options = renamed
            ? [new(ids[0], "Turtwig"), new(ids[1], " Piplup ")]
            : [new(ids[0], "Turtwig"), new(ids[1], "Chimchar"), new(null, "Piplup")];

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using (IServiceScope scope = NewScope())
            (await scope.ServiceProvider.GetRequiredService<IPollWriteService>()
                    .Awaiting(p => p.UpdatePollAsync(pollId, dto)).Should().ThrowAsync<PollValidationException>())
                .Which.Errors.Should().ContainSingle(e => e.Contains("\"Piplup\" was added to this poll after you opened it"));

        (await GetPollAsync(pollId, _modId, asMod: true)).Options.Select(o => (o.PollOptionId, o.Text)).Should()
            .Equal((ids[0], "Turtwig"), (ids[1], "Chimchar"), (ids[2], "Piplup"));
    }

    /// <summary>Two edits at one moment, each adding an option: the later answers as if the first had come before it.</summary>
    [Theory]
    [InlineData("Shinx")]
    [InlineData("Buneary")]
    public async Task Update_WhileAnotherEditAddsAnOption_TakesItIn_OrIsRefusedItsText(string added)
    {
        int pollId = await CreateSitePollAsync();   // Turtwig, Chimchar, Piplup
        PollEditDto dto = NewDto();
        dto.Options = [.. (await GetPollAsync(pollId, _voterId)).Options.Select(o => new PollOptionEditDto(o.PollOptionId, o.Text)), new(null, added)];

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using (IServiceScope scope = NewScope())
            await WhileUncommittedAsync($"""
                SELECT 1 FROM base_polls WHERE poll_id = {pollId} FOR NO KEY UPDATE;
                INSERT INTO poll_options (poll_id, text, sort_order) VALUES ({pollId}, 'Buneary', 3);
                """, async () =>
            {
                Func<Task> update = () => scope.ServiceProvider.GetRequiredService<IPollWriteService>().UpdatePollAsync(pollId, dto);
                if (added == "Buneary")
                    await update.Should().ThrowAsync<PollValidationException>();
                else
                    await update.Should().NotThrowAsync();
            });

        (await GetPollAsync(pollId, _modId, asMod: true)).Options.Select(o => o.Text).Should()
            .BeEquivalentTo(new[] { "Turtwig", "Chimchar", "Piplup", "Buneary", added }.Distinct());
    }

    [Fact]
    public async Task Delete_WhileAnEditRemovesAnOption_WaitsBeforeItTakesTheOptions()
    {
        int pollId = await CreateSitePollAsync();
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using IServiceScope scope = NewScope();

        await WhileUncommittedAsync($"SELECT 1 FROM base_polls WHERE poll_id = {pollId} FOR NO KEY UPDATE",
            () => scope.ServiceProvider.GetRequiredService<IPollWriteService>().DeletePollAsync(pollId), then: $"""
                SELECT 1 FROM poll_options WHERE poll_id = {pollId} FOR UPDATE NOWAIT;
                DELETE FROM poll_options WHERE poll_id = {pollId} AND sort_order = 0;
                """);

        (await CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM base_polls")).Should().Be(0);
    }

    [Theory]
    [InlineData("Chimchar", "Turtwig", "Piplup")]   // a swap
    [InlineData("Chimchar", "Piplup", "Turtwig")]   // a longer cycle
    public async Task Update_OptionsTradingTexts_IsSaved_EachKeepingItsIdAndVotes(params string[] texts)
    {
        int pollId = await CreateSitePollAsync();   // Turtwig, Chimchar, Piplup
        int[] ids = (await GetPollAsync(pollId, _voterId)).Options.Select(o => o.PollOptionId).ToArray();
        await VoteAsync(pollId, _voterId, [ids[0]]);
        await VoteAsync(pollId, _voter2Id, [ids[1]]);

        PollEditDto dto = NewDto();
        dto.Options = ids.Zip(texts, (id, text) => new PollOptionEditDto(id, text)).ToList();

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using (IServiceScope scope = NewScope())
        {
            await scope.ServiceProvider.GetRequiredService<IPollWriteService>().UpdatePollAsync(pollId, dto);
        }

        PollDto updated = await GetPollAsync(pollId, _modId, asMod: true);
        updated.Options.Select(o => (o.PollOptionId, o.Text, o.VoteCount)).Should()
            .Equal((ids[0], texts[0], 1), (ids[1], texts[1], 1), (ids[2], texts[2], 0));
    }

    [Fact]
    public async Task Update_ACommitWhoseAcknowledgementIsLost_IsAppliedOnce()
    {
        // A replay would find the option this edit added in the poll and refuse the edit it had just stored.
        StoryDeletionTests.LostCommitAcknowledgement lostAck = new();
        await RenameDropAndAddThroughAsync(lostAck);
        lostAck.Commits.Should().Be(1, "the commit landed, its acknowledgement was lost, and nothing was replayed");
    }

    [Fact]
    public async Task Update_RetriedAfterAnAttemptThatRolledBack_WritesTheWholeEdit()
    {
        // The first attempt fails on its last save, with the poll's rename and the removal it had saved tracked
        // as stored although the rollback took them back.
        InterleavingCommandInterceptor failsOnce = new(ConnectionString, "INSERT INTO poll_options",
            failWith: new NpgsqlException("The connection dropped.", new IOException("connection reset")),
            interceptReaders: true);
        await RenameDropAndAddThroughAsync(failsOnce);
        failsOnce.Fired.Should().BeTrue("the last save must have failed");
    }

    /// <summary>Renames the poll and its first option, drops the third and adds one, over a write context
    /// carrying <paramref name="interceptor"/>, then asserts that the stored poll is exactly that edit.</summary>
    private async Task RenameDropAndAddThroughAsync(IInterceptor interceptor)
    {
        int pollId = await CreateSitePollAsync();
        PollDto poll = await GetPollAsync(pollId, _voterId);
        PollEditDto dto = NewDto(name: "Best starter?");
        dto.Options =
        [
            new PollOptionEditDto(poll.Options[1].PollOptionId, "Chimchar"),
            new PollOptionEditDto(null, "Eevee"),
            new PollOptionEditDto(poll.Options[0].PollOptionId, "Turtwig (the best)"),
        ];
        dto.RemovedOptionVotes = new() { [poll.Options[2].PollOptionId] = 0 };

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using (IServiceScope scope = NewScope())
        {
            (ServerPollWriteService svc, ApplicationDbContext writeDb) =
                InterleavingCommandInterceptor.CreateService<ServerPollWriteService>(scope, ConnectionString, interceptor);
            await using (writeDb)
                await svc.UpdatePollAsync(pollId, dto);
        }

        PollDto updated = await GetPollAsync(pollId, _modId, asMod: true);
        updated.PollName.Should().Be("Best starter?");
        updated.Options.OrderBy(o => o.SortOrder).Select(o => o.Text).Should().Equal("Chimchar", "Eevee", "Turtwig (the best)");
    }

    [Fact]
    public async Task Update_MaterialEditWithVotes_StampsLastEditedAt_ReorderOnlyDoesNot()
    {
        int pollId = await CreateSitePollAsync();
        PollDto poll = await GetPollAsync(pollId, _voterId);
        await VoteAsync(pollId, _voterId, [poll.Options[0].PollOptionId]);

        // Reorder-only update (same ids, same texts, new order) — NOT material.
        PollEditDto reorder = NewDto();
        reorder.Options = poll.Options.Reverse()
            .Select(o => new PollOptionEditDto(o.PollOptionId, o.Text)).ToList();

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using (IServiceScope scope = NewScope())
        {
            await scope.ServiceProvider.GetRequiredService<IPollWriteService>().UpdatePollAsync(pollId, reorder);
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Polls.Where(p => p.PollId == pollId).Select(p => p.LastEditedAt).SingleAsync())
                .Should().BeNull("reorder alone is not a material edit");
        }

        // Rename — material.
        PollEditDto rename = NewDto();
        rename.Options = poll.Options.OrderBy(o => o.SortOrder)
            .Select((o, i) => new PollOptionEditDto(o.PollOptionId, i == 0 ? "Renamed!" : o.Text)).ToList();

        using (IServiceScope scope = NewScope())
        {
            await scope.ServiceProvider.GetRequiredService<IPollWriteService>().UpdatePollAsync(pollId, rename);
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Polls.Where(p => p.PollId == pollId).Select(p => p.LastEditedAt).SingleAsync())
                .Should().NotBeNull("a rename is a material edit and must arm the sweep");
        }
    }

    // ── Close / archive / delete ─────────────────────────────────────────────────

    [Fact]
    public async Task Close_StampsDateClosed_And_ArchiveIsOrthogonal()
    {
        int pollId = await CreateSitePollAsync();

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using (IServiceScope scope = NewScope())
        {
            IPollWriteService service = scope.ServiceProvider.GetRequiredService<IPollWriteService>();
            await service.ClosePollAsync(pollId);
            await service.SetSitePollArchivedAsync(pollId, true);
        }

        PollDto poll = await GetPollAsync(pollId, _voterId);
        poll.Status.Should().Be(PollStatus.Closed);
        poll.IsArchived.Should().BeTrue();

        // Archived-but-open is equally legal — unarchive and verify the flag flips alone.
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using (IServiceScope scope = NewScope())
        {
            await scope.ServiceProvider.GetRequiredService<IPollWriteService>()
                .SetSitePollArchivedAsync(pollId, false);
        }
        (await GetPollAsync(pollId, _voterId)).IsArchived.Should().BeFalse();
    }

    [Fact]
    public async Task Delete_CascadesOptionsAndVotes()
    {
        int pollId = await CreateSitePollAsync();
        PollDto poll = await GetPollAsync(pollId, _voterId);
        await VoteAsync(pollId, _voterId, [poll.Options[0].PollOptionId]);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using (IServiceScope scope = NewScope())
        {
            await scope.ServiceProvider.GetRequiredService<IPollWriteService>().DeletePollAsync(pollId);
        }

        using (IServiceScope scope = NewScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Polls.AnyAsync(p => p.PollId == pollId)).Should().BeFalse();
            (await db.PollOptions.AnyAsync(o => o.PollId == pollId)).Should().BeFalse();
            (await db.PollVotes.AnyAsync()).Should().BeFalse();
        }
    }

    [Fact]
    public async Task BlogPoll_Manage_NonOwnerThrows()
    {
        int blogPostId = await SeedProfileBlogPostAsync(_authorId);
        SetActiveUser(_authorId);
        int pollId;
        using (IServiceScope scope = NewScope())
        {
            pollId = await scope.ServiceProvider.GetRequiredService<IPollWriteService>()
                .CreateBlogPostPollAsync(blogPostId, NewDto());
        }

        SetActiveUser(_voterId);
        using (IServiceScope scope = NewScope())
        {
            IPollWriteService service = scope.ServiceProvider.GetRequiredService<IPollWriteService>();
            Func<Task> act = () => service.ClosePollAsync(pollId);
            await act.Should().ThrowAsync<UnauthorizedAccessException>();
        }
    }

    // ── Edit-notification sweep (PollEditNotificationSweeper) ────────────────────

    [Fact]
    public async Task Sweeper_QuietPeriodElapsed_NotifiesVotersOnce_NotOwner()
    {
        int blogPostId = await SeedProfileBlogPostAsync(_authorId);
        SetActiveUser(_authorId);
        int pollId;
        using (IServiceScope scope = NewScope())
        {
            pollId = await scope.ServiceProvider.GetRequiredService<IPollWriteService>()
                .CreateBlogPostPollAsync(blogPostId, NewDto());
        }

        PollDto poll = await GetPollAsync(pollId, _authorId);
        int optionId = poll.Options[0].PollOptionId;
        await VoteAsync(pollId, _voterId, [optionId]);
        await VoteAsync(pollId, _voter2Id, [optionId]);
        await VoteAsync(pollId, _authorId, [optionId]); // owner votes too — must be drop-self'd

        // Arm the sweep with an already-elapsed quiet period (bypasses the write service so the
        // test controls the clock).
        using (IServiceScope scope = NewScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Polls.Where(p => p.PollId == pollId)
                .ExecuteUpdateAsync(s => s.SetProperty(
                    p => p.LastEditedAt, DateTime.UtcNow - PollEditNotificationSweeper.QuietPeriod - TimeSpan.FromMinutes(1)));
        }

        using (IServiceScope scope = NewScope())
        {
            PollEditNotificationSweeper sweeper =
                scope.ServiceProvider.GetRequiredService<PollEditNotificationSweeper>();
            (await sweeper.SweepAsync()).Should().Be(1);

            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var notifications = await db.Notifications
                .Where(n => n.NotificationTypeId == NotificationTypeEnum.PollUpdated)
                .Select(n => new { n.RecipientUserId, n.RelatedEntityId })
                .ToListAsync();

            notifications.Select(n => n.RecipientUserId)
                .Should().BeEquivalentTo([_voterId, _voter2Id], "owner is drop-self'd");
            notifications.Should().OnlyContain(n => n.RelatedEntityId == blogPostId,
                "blog-post polls navigate to their post");

            (await db.Polls.Where(p => p.PollId == pollId).Select(p => p.EditNotifiedAt).SingleAsync())
                .Should().NotBeNull();

            // Idempotent: a second sweep with no new edit does nothing.
            (await sweeper.SweepAsync()).Should().Be(0);
            (await db.Notifications.CountAsync(n => n.NotificationTypeId == NotificationTypeEnum.PollUpdated))
                .Should().Be(2);
        }
    }

    [Fact]
    public async Task Sweeper_QuietPeriodNotElapsed_DoesNothing()
    {
        int pollId = await CreateSitePollAsync();
        PollDto poll = await GetPollAsync(pollId, _voterId);
        await VoteAsync(pollId, _voterId, [poll.Options[0].PollOptionId]);

        using (IServiceScope scope = NewScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Polls.Where(p => p.PollId == pollId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.LastEditedAt, DateTime.UtcNow)); // just edited
        }

        using (IServiceScope scope = NewScope())
        {
            PollEditNotificationSweeper sweeper =
                scope.ServiceProvider.GetRequiredService<PollEditNotificationSweeper>();
            (await sweeper.SweepAsync()).Should().Be(0, "the 30-minute quiet period hasn't elapsed");
        }
    }

    // ── Ownerless polls (owner ruling: owner deleted → owner_id NULL = nobody) ──

    /// <summary>Simulates the owner's account deletion (SET NULL) without deleting a user.</summary>
    private async Task ClearOwnerAsync(int pollId)
    {
        using IServiceScope scope = NewScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.ExecuteSqlAsync($"UPDATE base_polls SET owner_id = NULL WHERE poll_id = {pollId}");
    }

    private async Task<int> CreateBlogPollAsync(int blogPostId, PollEditDto? dto = null)
    {
        SetActiveUser(_authorId);
        using IServiceScope scope = NewScope();
        return await scope.ServiceProvider.GetRequiredService<IPollWriteService>()
            .CreateBlogPostPollAsync(blogPostId, dto ?? NewDto());
    }

    [Fact]
    public async Task OwnerlessBlogPoll_IsManageableByNoOne_NeitherAUserNorAnonymous()
    {
        // C# `null != null` is false: the pre-ruling gate (`UserId != OwnerId`) would have let an anonymous
        // caller through on an ownerless poll. NULL owner = nobody.
        int pollId = await CreateBlogPollAsync(await SeedProfileBlogPostAsync(_authorId));
        await ClearOwnerAsync(pollId);

        foreach ((FakeActiveUserContext caller, Type refusal) in new[]
                 {
                     (FakeActiveUserContext.AuthenticatedUser(_voterId, false), typeof(UnauthorizedAccessException)),
                     (FakeActiveUserContext.Anonymous(), typeof(InvalidOperationException)),
                 })
        {
            SetActiveUser(caller);
            using IServiceScope scope = NewScope();
            IPollWriteService service = scope.ServiceProvider.GetRequiredService<IPollWriteService>();

            foreach (Func<Task> manage in new Func<Task>[]
                     {
                         () => service.UpdatePollAsync(pollId, NewDto("Renamed")),
                         () => service.ClosePollAsync(pollId),
                         () => service.DeletePollAsync(pollId),
                     })
                (await manage.Should().ThrowAsync<Exception>()).Which.Should().BeOfType(refusal);
        }

        PollDto poll = await GetPollAsync(pollId, _voterId);
        poll.PollName.Should().Be("Favorite starter?");
        poll.Status.Should().Be(PollStatus.Open);
    }

    [Fact]
    public async Task OwnerlessSitePoll_IsStillManagedByModerators()
    {
        int pollId = await CreateSitePollAsync();
        await ClearOwnerAsync(pollId);
        int otherModId = await SeedUserAsync("OtherMod");

        SetActiveUser(FakeActiveUserContext.Moderator(otherModId));
        using (IServiceScope scope = NewScope())
            await scope.ServiceProvider.GetRequiredService<IPollWriteService>().ClosePollAsync(pollId);

        (await GetPollAsync(pollId, _voterId)).Status.Should().Be(PollStatus.Closed);
    }

    [Fact]
    public async Task OwnerlessOpenAfterClosePoll_AnonymousViewer_IsNotTreatedAsTheOwner()
    {
        // The read-side twin of the gate above: `UserId == OwnerId` is true for two nulls, which would
        // have shown an anonymous viewer the owner's live tallies of an AfterClose poll.
        int pollId = await CreateBlogPollAsync(await SeedProfileBlogPostAsync(_authorId),
            NewDto(visibility: PollResultsVisibility.AfterClose));
        PollDto seeded = await GetPollAsync(pollId, _authorId);
        await VoteAsync(pollId, _voterId, [seeded.Options[0].PollOptionId]);
        await ClearOwnerAsync(pollId);

        PollDto poll = await GetPollAsync(pollId, asUserId: null);

        poll.ResultsVisibleToViewer.Should().BeFalse();
        poll.Options.Should().OnlyContain(o => o.VoteCount == 0);
        poll.TotalVoterCount.Should().Be(0);
        poll.OwnerId.Should().BeNull();
        poll.OwnerUserName.Should().BeNull();
    }

    [Fact]
    public async Task Sweeper_WithAnAnonymizedVote_NotifiesOnlyLiveVoters_AndStamps()
    {
        // Owner ruling (WU-UserDeletion): a deleted voter's vote survives with user_id NULL. The
        // sweep must not try to notify it (a NULL recipient fails the insert, and the poll would retry
        // forever) — the live voter alone is told.
        int blogPostId = await SeedProfileBlogPostAsync(_authorId);
        int pollId = await CreateBlogPollAsync(blogPostId);
        PollDto seeded = await GetPollAsync(pollId, _authorId);
        await VoteAsync(pollId, _voterId, [seeded.Options[0].PollOptionId]);
        await VoteAsync(pollId, _voter2Id, [seeded.Options[0].PollOptionId]);
        using (IServiceScope scope = NewScope())
            (await scope.ServiceProvider.GetRequiredService<UserDeletionService>().DeleteUserAsync(_voter2Id))
                .Should().BeTrue();

        using (IServiceScope scope = NewScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.PollVotes.CountAsync(v => v.UserId == null)).Should().Be(1, "the deleted voter's vote survived");
            await db.Polls.Where(p => p.PollId == pollId)
                .ExecuteUpdateAsync(s => s.SetProperty(
                    p => p.LastEditedAt, DateTime.UtcNow - PollEditNotificationSweeper.QuietPeriod - TimeSpan.FromMinutes(1)));
        }

        using (IServiceScope scope = NewScope())
        {
            (await scope.ServiceProvider.GetRequiredService<PollEditNotificationSweeper>().SweepAsync()).Should().Be(1);

            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Notifications
                    .Where(n => n.NotificationTypeId == NotificationTypeEnum.PollUpdated)
                    .Select(n => n.RecipientUserId).ToListAsync())
                .Should().Equal([_voterId]);
            (await db.Polls.Where(p => p.PollId == pollId).Select(p => p.EditNotifiedAt).SingleAsync())
                .Should().NotBeNull("the poll is stamped, not left to rescan");
        }
    }

    [Fact]
    public async Task MultiChoicePoll_ADeletedVoterWithTwoPicks_CountsTwoVoters_TheDocumentedUpperBound()
    {
        // Pins the behavior: nothing groups an anonymized voter's
        // rows, so on an AllowMultiple poll one deleted voter who ticked k options counts k voters.
        int pollId = await CreateBlogPollAsync(await SeedProfileBlogPostAsync(_authorId), NewDto(allowMultiple: true));
        PollDto seeded = await GetPollAsync(pollId, _authorId);
        int[] both = [seeded.Options[0].PollOptionId, seeded.Options[1].PollOptionId];
        await VoteAsync(pollId, _voterId, both);
        await VoteAsync(pollId, _voter2Id, [both[0]]);
        (await GetPollAsync(pollId, _authorId)).TotalVoterCount.Should().Be(2, "two live voters, counted distinctly");

        using (IServiceScope scope = NewScope())
            await scope.ServiceProvider.GetRequiredService<UserDeletionService>().DeleteUserAsync(_voterId);

        PollDto after = await GetPollAsync(pollId, _authorId);
        after.TotalVoterCount.Should().Be(3, "one live voter plus one per anonymized row (an upper bound)");
        after.Options[0].VoteCount.Should().Be(2);
        after.Options[1].VoteCount.Should().Be(1);
    }

    [Fact]
    public async Task Sweeper_OnAnOwnerlessEditedPoll_NotifiesVotersNullSourced_AndStamps()
    {
        // The owner edited, then deleted their account before the quiet period ran out (owner ruling). The
        // notification goes out with no source — an owner ruling's "actor since deleted" null.
        int blogPostId = await SeedProfileBlogPostAsync(_authorId);
        int pollId = await CreateBlogPollAsync(blogPostId);
        PollDto seeded = await GetPollAsync(pollId, _authorId);
        await VoteAsync(pollId, _voterId, [seeded.Options[0].PollOptionId]);
        await ClearOwnerAsync(pollId);

        using (IServiceScope scope = NewScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Polls.Where(p => p.PollId == pollId)
                .ExecuteUpdateAsync(s => s.SetProperty(
                    p => p.LastEditedAt, DateTime.UtcNow - PollEditNotificationSweeper.QuietPeriod - TimeSpan.FromMinutes(1)));
        }

        using (IServiceScope scope = NewScope())
        {
            (await scope.ServiceProvider.GetRequiredService<PollEditNotificationSweeper>().SweepAsync()).Should().Be(1);

            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var notification = await db.Notifications
                .Where(n => n.NotificationTypeId == NotificationTypeEnum.PollUpdated)
                .Select(n => new { n.RecipientUserId, n.SourceUserId, n.RelatedEntityId })
                .SingleAsync();
            notification.RecipientUserId.Should().Be(_voterId);
            notification.SourceUserId.Should().BeNull();
            notification.RelatedEntityId.Should().Be(blogPostId);
            (await db.Polls.Where(p => p.PollId == pollId).Select(p => p.EditNotifiedAt).SingleAsync())
                .Should().NotBeNull();
        }
    }
}
