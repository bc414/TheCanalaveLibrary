using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;
using TheCanalaveLibrary.Server.Data.Configurations;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// The owner ruling's poll restructure (WU-PollVoteIntegrity, 2026-10-13): single-choice is a database
/// constraint, and the <c>ConfigLocked</c> rider freezes <c>AllowMultiple</c> in the data
/// (<c>layer2-services.md</c> §"Check-then-act posture"); and a vote beside another write of its voter's votes or
/// of its poll, where each is decided on what the first stored.
/// <list type="bullet">
///   <item><description><b>Schema</b> — one raw statement per rule on its own connection, asserting the
///   SQLSTATE and the exact constraint name (<c>testing.md</c> §"A CHECK, FK or unique index is pinned
///   with one raw statement").</description></item>
///   <item><description><b>Service</b> — the competing write, with the locks the service gives it, is still
///   uncommitted when the one under test comes (<see cref="IntegrationTestBase.WhileUncommittedAsync"/>).</description></item>
/// </list>
/// <b>Seeding plan (canalave-conventions/testing.md's integration rules):</b> <c>InitializeAsync</c> seeds a moderator (site-poll
/// owner) and two voters via <c>SeedUserAsync</c>. Polls are site polls created through the service (no
/// blog-post parent needed); options come from the service. Raw vote inserts name their poll, option and
/// the poll's mode, as the composite FKs require. No count-sensitive limits.
/// Tier: Integration (Testcontainers Postgres; Respawn reset per test).
/// </summary>
[Collection("Postgres")]
public class PollVoteIntegrityTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private const string OptionForeignKey = "fk_poll_votes_poll_options_poll_id_poll_option_id";

    private int _modId;
    private int _voterId;
    private int _voter2Id;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _modId    = await SeedUserAsync("Mod");
        _voterId  = await SeedUserAsync("Voter");
        _voter2Id = await SeedUserAsync("Voter2");
    }

    // ── Schema: the rules hold against a writer that skips the service ──────────

    [Fact]
    public async Task SingleChoice_ASecondLiveRowForTheSameVoter_IsRefusedByTheGuard()
    {
        (int pollId, int[] options) = await CreateSitePollAsync(allowMultiple: false);
        await InsertVoteAsync(pollId, options[0], _voterId, allowMultiple: false);

        await ExpectViolationAsync(VoteSql(pollId, options[1], _voterId, allowMultiple: false),
            PostgresErrorCodes.UniqueViolation, PollVoteConfiguration.SingleChoiceIndex);

        // Another voter is unaffected, and the guard is the poll id on a single-choice row.
        await InsertVoteAsync(pollId, options[1], _voter2Id, allowMultiple: false);
        (await GuardsAsync(pollId)).Should().OnlyContain(g => g == pollId);
    }

    [Fact]
    public async Task SingleChoice_AnonymizedRowsCoexist_OnOneOptionAndAcrossOptions()
    {
        // NULLS DISTINCT on the guard index: the owner ruling's anonymized votes (user_id NULL) are never one voter.
        (int pollId, int[] options) = await CreateSitePollAsync(allowMultiple: false);

        await InsertVoteAsync(pollId, options[0], userId: null, allowMultiple: false);
        await InsertVoteAsync(pollId, options[0], userId: null, allowMultiple: false);
        await InsertVoteAsync(pollId, options[1], userId: null, allowMultiple: false);

        (await GuardsAsync(pollId)).Should().HaveCount(3);
    }

    [Fact]
    public async Task MultiChoice_SeveralRowsForOneVoter_AreAllowed_AndTheOptionUserIndexStillHolds()
    {
        (int pollId, int[] options) = await CreateSitePollAsync(allowMultiple: true);
        await InsertVoteAsync(pollId, options[0], _voterId, allowMultiple: true);
        await InsertVoteAsync(pollId, options[1], _voterId, allowMultiple: true);

        (await GuardsAsync(pollId)).Should().HaveCount(2).And.OnlyContain(g => g == null,
            "the guard is NULL on a multi-choice row, so the unique index never sees it");
        await ExpectViolationAsync(VoteSql(pollId, options[0], _voterId, allowMultiple: true),
            PostgresErrorCodes.UniqueViolation, PollVoteConfiguration.OptionUserIndex);
    }

    [Fact]
    public async Task TheGuard_IsGenerated_AWriterCannotSetIt()
    {
        (int pollId, int[] options) = await CreateSitePollAsync(allowMultiple: false);

        Func<Task> act = () => ExecuteAsync(
            "INSERT INTO poll_votes (poll_id, poll_option_id, user_id, allow_multiple, is_anonymous, single_choice_poll_id) " +
            $"VALUES ({pollId}, {options[0]}, {_voterId}, false, false, NULL)");

        // 428C9 generated_always ("cannot insert a non-DEFAULT value"); Npgsql's PostgresErrorCodes has no name for it.
        (await act.Should().ThrowAsync<PostgresException>()).Which.SqlState
            .Should().Be("428C9", "a NULL guard on a single-choice row would bypass the rule");
    }

    [Fact]
    public async Task AllowMultiple_CannotChangeWhileAVoteReferencesIt_AndCanOnceNoneDoes()
    {
        (int pollId, int[] options) = await CreateSitePollAsync(allowMultiple: false);
        await InsertVoteAsync(pollId, options[0], _voterId, allowMultiple: false);

        string flip = $"UPDATE base_polls SET allow_multiple = true WHERE poll_id = {pollId}";
        await ExpectViolationAsync(flip, PostgresErrorCodes.ForeignKeyViolation, PollVoteConfiguration.PollModeForeignKey);

        await ExecuteAsync($"DELETE FROM poll_votes WHERE poll_id = {pollId}");
        await ExecuteAsync(flip);
        (await PollModeAsync(pollId)).Should().BeTrue("with no vote left, the mode is editable again");
    }

    [Fact]
    public async Task AVote_NamingAnotherPollsOption_OrAModeThePollDoesNotHave_IsRefused()
    {
        (int pollId, int[] options) = await CreateSitePollAsync(allowMultiple: false);
        (int otherPollId, _) = await CreateSitePollAsync(allowMultiple: false);

        await ExpectViolationAsync(VoteSql(otherPollId, options[0], _voterId, allowMultiple: false),
            PostgresErrorCodes.ForeignKeyViolation, OptionForeignKey);
        await ExpectViolationAsync(VoteSql(pollId, options[0], _voterId, allowMultiple: true),
            PostgresErrorCodes.ForeignKeyViolation, PollVoteConfiguration.PollModeForeignKey);
    }

    // ── Service: of two writes at once, the second is decided on what the first stored ──

    /// <summary>The member's other vote, an anonymous one, is being stored when this one comes, which is not. Without the
    /// lock a poll that allows several choices counted what both had sent, or, in the second case, neither.</summary>
    [Theory]
    [InlineData(true,  new int[0],     new[] { 1 }, new[] { 0 })]
    [InlineData(true,  new[] { 0, 1 }, new[] { 1 }, new[] { 0 })]
    [InlineData(true,  new[] { 0 },    new int[0],  new[] { 0, 1 })]
    [InlineData(true,  new int[0],     new[] { 0 }, new[] { 0 })]
    [InlineData(false, new int[0],     new[] { 1 }, new[] { 0 })]
    [InlineData(false, new int[0],     new[] { 0 }, new[] { 0 })]
    [InlineData(false, new[] { 0 },    new int[0],  new[] { 1 })]
    [InlineData(false, new[] { 0 },    new int[0],  new int[0])]
    public async Task Vote_WhileTheSameVotersOtherVoteIsStored_ReplacesItWhole(bool allowMultiple, int[] before, int[] theirs, int[] mine)
    {
        (int pollId, int[] options) = await CreateSitePollAsync(allowMultiple, PollAnonymityMode.VoterChoice);
        await VoteAsync(pollId, _voterId, [.. before.Select(i => options[i])], PollAnonymityMode.VoterChoice);

        await WhileUncommittedAsync(
            $"SELECT 1 FROM \"AspNetUsers\" WHERE id = {_voterId} FOR NO KEY UPDATE;"
            + $"DELETE FROM poll_votes WHERE poll_option_id <> ALL(ARRAY[{string.Join(',', theirs.Select(i => options[i]))}]::int[]);"
            + string.Concat(theirs.Select(i => VoteSql(pollId, options[i], _voterId, allowMultiple, isAnonymous: true)
                + " ON CONFLICT (poll_option_id, user_id) DO UPDATE SET is_anonymous = TRUE;")),
            () => VoteAsync(pollId, _voterId, [.. mine.Select(i => options[i])], PollAnonymityMode.VoterChoice));

        (await LiveVotesAsync(pollId, _voterId)).Should().Equal(mine.Select(i => options[i]));
        (await VoteAnonymityAsync(pollId, _voterId)).Should().OnlyContain(anonymous => !anonymous);
    }

    /// <summary>The owner's edit of the poll, or its delete, has the poll's row and not yet the rest when a vote comes. The
    /// vote waits before it holds anything the other still wants, where the two deadlocked.</summary>
    [Theory]
    [InlineData("UPDATE base_polls SET allow_multiple = TRUE", null, null)]
    [InlineData("UPDATE base_polls SET anonymity_mode = 0", typeof(PollValidationException), "This poll no longer shows the names *")]
    [InlineData("DELETE FROM poll_options WHERE sort_order = 0", typeof(PollValidationException), "One of the selected options does not belong to this poll.")]
    [InlineData("DELETE FROM poll_options; DELETE FROM base_polls", typeof(KeyNotFoundException), "Poll * not found.")]
    public async Task Vote_WhileThePollIsEditedOrDeleted_GoesByWhatThatLeft(string change, Type? refusal, string? message)
    {
        (int pollId, int[] options) = await CreateSitePollAsync(allowMultiple: false);

        await WhileUncommittedAsync("SELECT 1 FROM base_polls FOR NO KEY UPDATE", async () =>
        {
            Func<Task> vote = () => VoteAsync(pollId, _voterId, [options[0]]);
            if (refusal is null) await vote.Should().NotThrowAsync();
            else (await vote.Should().ThrowAsync<Exception>()).WithMessage(message).Which.Should().BeOfType(refusal);
        }, then: change);

        (await LiveVotesAsync(pollId, _voterId)).Should().Equal(refusal is null ? [options[0]] : Array.Empty<int>());
    }

    [Fact]
    public async Task UpdatePoll_ModeChangedWhileTheFirstVoteIsStored_IsRefusedAsLocked_AndNothingIsWritten()
    {
        (int pollId, int[] options) = await CreateSitePollAsync(allowMultiple: false);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using IServiceScope scope = Factory.Services.CreateScope();
        await WhileUncommittedAsync(
            $"SELECT 1 FROM base_polls FOR SHARE; {VoteSql(pollId, options[0], _voterId, allowMultiple: false)}",
            async () => (await FluentActions.Awaiting(() => scope.ServiceProvider.GetRequiredService<IPollWriteService>()
                    .UpdatePollAsync(pollId, EditDto("Renamed", allowMultiple: true, options)))
                    .Should().ThrowAsync<PollValidationException>())
                .WithMessage(ServerPollWriteService.VoteModeLockedMessage));

        ApplicationDbContext writeDb = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        writeDb.ChangeTracker.Entries().Should().BeEmpty("a refused edit leaves nothing pending for the circuit's next save");
        (await PollModeAsync(pollId)).Should().BeFalse("the vote was cast under single choice");
        (await LiveVotesAsync(pollId, _voterId)).Should().Equal([options[0]]);
        (await writeDb.Polls.Where(p => p.PollId == pollId).Select(p => p.PollName).SingleAsync())
            .Should().Be("Favorite starter?", "the refused edit's new name was not stored either");
    }

    [Fact]
    public async Task UpdatePoll_ModeChangedTwiceThroughOneScope_TheSecondEditSeesTheFirst()
    {
        // The mode is written set-based (it is a key column). One scope models the circuit: without the
        // WriteGate's clear, the second call loads the tracked poll still holding single choice, sees no
        // change and writes nothing, leaving the poll on multiple choice.
        (int pollId, int[] options) = await CreateSitePollAsync(allowMultiple: false);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            IPollWriteService svc = scope.ServiceProvider.GetRequiredService<IPollWriteService>();
            await svc.UpdatePollAsync(pollId, EditDto("Favorite starter?", allowMultiple: true, options));
            (await PollModeAsync(pollId)).Should().BeTrue();

            await svc.UpdatePollAsync(pollId, EditDto("Favorite starter?", allowMultiple: false, options));
        }
        (await PollModeAsync(pollId)).Should().BeFalse();
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────

    private async Task<(int PollId, int[] OptionIds)> CreateSitePollAsync(
        bool allowMultiple, PollAnonymityMode anonymity = PollAnonymityMode.Public)
    {
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using IServiceScope scope = Factory.Services.CreateScope();
        int pollId = await scope.ServiceProvider.GetRequiredService<IPollWriteService>().CreateSitePollAsync(new PollEditDto
        {
            PollName = "Favorite starter?",
            AllowMultiple = allowMultiple,
            ResultsVisibility = PollResultsVisibility.Always,
            AnonymityMode = anonymity,
            Options = [new PollOptionEditDto(null, "Turtwig"), new PollOptionEditDto(null, "Chimchar")],
        });
        int[] options = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().PollOptions
            .Where(o => o.PollId == pollId).OrderBy(o => o.SortOrder).Select(o => o.PollOptionId).ToArrayAsync();
        return (pollId, options);
    }

    /// <summary>An edit that keeps both options (by id) and sets the mode.</summary>
    private static PollEditDto EditDto(string name, bool allowMultiple, int[] options) => new()
    {
        PollName = name,
        AllowMultiple = allowMultiple,
        ResultsVisibility = PollResultsVisibility.Always,
        AnonymityMode = PollAnonymityMode.Public,
        Options = [new PollOptionEditDto(options[0], "Turtwig"), new PollOptionEditDto(options[1], "Chimchar")],
    };

    private async Task VoteAsync(int pollId, int userId, int[] optionIds, PollAnonymityMode shown = PollAnonymityMode.Public)
    {
        SetActiveUser(userId);
        using IServiceScope scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IPollWriteService>().VoteAsync(pollId, optionIds, false, shown);
    }

    private static string VoteSql(int pollId, int optionId, int? userId, bool allowMultiple, bool isAnonymous = false) =>
        "INSERT INTO poll_votes (poll_id, poll_option_id, user_id, allow_multiple, is_anonymous) " +
        $"VALUES ({pollId}, {optionId}, {(userId is int u ? u.ToString() : "NULL")}, " +
        $"{(allowMultiple ? "true" : "false")}, {(isAnonymous ? "true" : "false")})";

    private Task InsertVoteAsync(int pollId, int optionId, int? userId, bool allowMultiple) =>
        ExecuteAsync(VoteSql(pollId, optionId, userId, allowMultiple));

    private async Task<List<int?>> GuardsAsync(int pollId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().PollVotes
            .Where(v => v.PollId == pollId).Select(v => v.SingleChoicePollId).ToListAsync();
    }

    private async Task<List<int>> LiveVotesAsync(int pollId, int userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().PollVotes
            .Where(v => v.PollId == pollId && v.UserId == userId)
            .OrderBy(v => v.PollOptionId).Select(v => v.PollOptionId).ToListAsync();
    }

    private async Task<List<bool>> VoteAnonymityAsync(int pollId, int userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().PollVotes
            .Where(v => v.PollId == pollId && v.UserId == userId)
            .OrderBy(v => v.PollOptionId).Select(v => v.IsAnonymous).ToListAsync();
    }

    private async Task<bool> PollModeAsync(int pollId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Polls
            .Where(p => p.PollId == pollId).Select(p => p.AllowMultiple).SingleAsync();
    }
}
