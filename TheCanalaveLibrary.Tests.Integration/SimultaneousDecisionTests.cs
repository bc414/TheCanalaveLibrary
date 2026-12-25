using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Of two decisions on one recommendation, credit, lineage link or spotlight slot at once, the second is answered as it
/// is once the first is stored: refused, with nothing changed, counted or told. Decided on a row read before the first
/// landed, a revision put a removed recommendation back to live and an acceptance replaced a refusal. A new decision
/// that can meet another is a row here; <c>UnlockedDecisionTests</c> finds one that takes no lock. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class SimultaneousDecisionTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    /// <summary>The author of the story that is recommended, credits the other member and is asked for a link, who also
    /// moderates; and the member who recommends it, is credited on it, asks for the link and holds the slot.</summary>
    private int _authorId, _memberId;
    private int _storyId, _membersStoryId, _recommendationId, _slotId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _authorId = await SeedUserAsync("Author");
        _memberId = await SeedUserAsync("Member");
        await SeedUserStatAsync(_authorId);
        await SeedUserStatAsync(_memberId);
        _storyId = await SeedStoryAsync(_authorId);
        _membersStoryId = await SeedStoryAsync(_memberId);
        _recommendationId = await SeedRecommendationAsync(_memberId, _storyId);

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        SpotlightSlot slot = new() { GrantedToUserId = _memberId, Status = SpotlightSlotStatus.Available, GrantedUtc = DateTime.UtcNow };
        db.AddRange(slot,
            new StoryAcknowledgment { StoryId = _storyId, AcknowledgedUserId = _memberId, AcknowledgmentRoleId = 1, StatusId = StoryAcknowledgmentStatus.Pending, DateAcknowledged = DateTime.UtcNow },
            new StoryLineage { SourceStoryId = _membersStoryId, TargetStoryId = _storyId, RelationshipTypeId = 1, StatusId = StoryLineageStatus.Pending, DateCreated = DateTime.UtcNow });
        await db.SaveChangesAsync();
        _slotId = slot.SlotId;
    }

    private static readonly string
        Remove = SetRecommendation(RecommendationStatusEnum.Rejected),
        Accept = $"UPDATE story_acknowledgments SET status_id = {(short)StoryAcknowledgmentStatus.Accepted}",
        Decline = $"UPDATE story_acknowledgments SET status_id = {(short)StoryAcknowledgmentStatus.Declined}",
        Approve = $"UPDATE story_lineages SET status_id = {(short)StoryLineageStatus.Approved}",
        Reject = $"UPDATE story_lineages SET status_id = {(short)StoryLineageStatus.Rejected}",
        Redeem = $"{SpotlightLocks.BookingLockSql}; UPDATE spotlight_slots SET status = {(short)SpotlightSlotStatus.Redeemed}";

    private static string SetRecommendation(RecommendationStatusEnum status) =>
        $"UPDATE recommendations SET status_id = {(short)status}, revision_request_note = NULL";

    /// <summary>Each pair with what is stored before it, the statements of the decision that lands first, and the call
    /// that meets it.</summary>
    private static readonly Dictionary<string, (string Before, string First, Func<SimultaneousDecisionTests, Task> Second)> Pairs = new()
    {
        ["a revision beside a removal"] = (SetRecommendation(RecommendationStatusEnum.NeedsRevision), Remove, t => t.EditAsync()),
        ["an edit beside a removal"] = ("", Remove, t => t.EditAsync()),
        ["a delete beside a removal"] = ("", Remove, t => t.RecommendAsync(t._memberId, s => s.DeleteAsync(t._recommendationId))),
        ["a Hidden Gem beside a removal"] = ("", Remove, t => t.RecommendAsync(t._memberId, s => s.SetHiddenGemAsync(t._recommendationId, true))),
        ["a spotlight beside a removal"] = ("", Remove, t => t.RecommendAsync(t._authorId, s => s.SetHighlightedByAuthorAsync(t._recommendationId, true))),
        ["a request for a revision beside a removal"] = ("", Remove, t => t.RecommendAsync(t._authorId, s => s.RequestRevisionAsync(t._recommendationId, "Too short"))),
        ["two at once that unblock"] = (Remove, SetRecommendation(RecommendationStatusEnum.Approved), t => t.RecommendAsync(t._authorId, s => s.UnblockAsync(t._recommendationId))),
        ["a removal beside a delete"] = ("", "DELETE FROM recommendations", t => t.RecommendAsync(t._authorId, s => s.RemoveAsync(t._recommendationId))),
        ["an accepted credit beside a declined one"] = ("", Decline, t => t.CreditAsync(s => s.AcceptAsync(t._storyId, 1))),
        ["a declined credit beside an accepted one"] = ("", Accept, t => t.CreditAsync(s => s.DeclineAsync(t._storyId, 1))),
        ["an accepted credit beside its revocation"] = ("", "DELETE FROM story_acknowledgments", t => t.CreditAsync(s => s.AcceptAsync(t._storyId, 1))),
        ["an approved link beside a rejected one"] = ("", Reject, t => t.LinkAsync(s => s.ApproveLineageAsync(t._membersStoryId, t._storyId, 1))),
        ["a rejected link beside an approved one"] = ("", Approve, t => t.LinkAsync(s => s.RejectLineageAsync(t._membersStoryId, t._storyId, 1))),
        ["a rejected link beside its removal"] = ("", "DELETE FROM story_lineages", t => t.LinkAsync(s => s.RejectLineageAsync(t._membersStoryId, t._storyId, 1))),
        ["a slot's revocation beside its booking"] = ("", Redeem, t => t.CallAsync<ISpotlightSlotAllocator>(
            FakeActiveUserContext.Moderator(t._authorId), s => s.RevokeSlotAsync(t._slotId))),
    };

    public static TheoryData<string> PairNames => new(Pairs.Keys);

    [Theory]
    [MemberData(nameof(PairNames))]
    public async Task TheSecondOfTwoDecisionsAtOnce_IsAnsweredAsAfterTheFirst_AndChangesNothing(string name)
    {
        (string before, string first, Func<SimultaneousDecisionTests, Task> second) = Pairs[name];
        if (before != "") await ExecuteAsync(before);
        string firstAlone = await StoredAsync($"BEGIN; {first};", "ROLLBACK");

        Exception atOnce = (await FluentActions.Awaiting(() => WhileUncommittedAsync(first, () => second(this)))
            .Should().ThrowAsync<Exception>()).Which;
        string stored = await StoredAsync();
        Exception after = (await FluentActions.Awaiting(() => second(this)).Should().ThrowAsync<Exception>()).Which;

        stored.Should().Be(firstAlone);
        atOnce.Should().BeOfType(after.GetType());
        atOnce.Message.Should().Be(after.Message);
    }

    /// <summary>All that a decision stores, counts or tells, as text, read between the two statements if given.</summary>
    private async Task<string> StoredAsync(string open = "", string close = "")
    {
        await using Npgsql.NpgsqlConnection connection = new(ConnectionString);
        await connection.OpenAsync();
        await using Npgsql.NpgsqlCommand command = new(open, connection);
        if (open != "") await command.ExecuteNonQueryAsync();
        command.CommandText = """
            SELECT concat_ws(E'\n',
                (SELECT json_agg(r) FROM recommendations r), (SELECT json_agg(d) FROM recommendation_details d),
                (SELECT json_agg(a) FROM story_acknowledgments a), (SELECT json_agg(l) FROM story_lineages l),
                (SELECT json_agg(s) FROM spotlight_slots s), (SELECT json_agg(u ORDER BY user_id) FROM user_stats u),
                (SELECT json_agg(n) FROM notifications n), (SELECT json_agg(b) FROM user_badges b))
            """;
        string stored = (string)(await command.ExecuteScalarAsync())!;
        command.CommandText = close;
        if (close != "") await command.ExecuteNonQueryAsync();
        return stored;
    }

    private Task EditAsync() => RecommendAsync(_memberId, s => s.EditAsync(
        new(_recommendationId, $"<p>{new string('a', RecommendationConstants.MinLength)}</p>")));

    private Task RecommendAsync(int userId, Func<IRecommendationWriteService, Task> call) => CallAsync(SignedIn(userId), call);

    private Task CreditAsync(Func<IStoryAcknowledgmentWriteService, Task> call) => CallAsync(SignedIn(_memberId), call);

    private Task LinkAsync(Func<IStoryLineageWriteService, Task> call) => CallAsync(SignedIn(_authorId), call);

    private static FakeActiveUserContext SignedIn(int userId) => FakeActiveUserContext.AuthenticatedUser(userId, showMatureContent: false);

    private async Task CallAsync<TService>(FakeActiveUserContext caller, Func<TService, Task> call) where TService : notnull
    {
        SetActiveUser(caller);
        using IServiceScope scope = Factory.Services.CreateScope();
        await call(scope.ServiceProvider.GetRequiredService<TService>());
    }
}
