using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Of two decisions on one recommendation, credit, lineage link, spotlight slot or poll at once, or on the ratings of a
/// story and its chapters' default versions, the second is answered as it is once the first is stored: refused, with
/// nothing changed, counted or told. Decided on a row read before the first landed, a revision put a removed
/// recommendation back to live, an acceptance replaced a refusal and a default version stood above its story's rating. A
/// new decision that can meet another is a row here; <c>UnlockedDecisionTests</c> finds one that takes no lock. Tier:
/// Integration.
/// </summary>
[Collection("Postgres")]
public class SimultaneousDecisionTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    /// <summary>The author of the story that is recommended, credits the other member and is asked for a link, who also
    /// moderates; and the member who recommends it, is credited on it, asks for the link and holds the slot.</summary>
    private int _authorId, _memberId;
    private int _storyId, _membersStoryId, _recommendationId, _slotId, _pollId;

    /// <summary>The chapter of the author's story, its default version and the other one, both rated as the story is.</summary>
    private int _chapterId;
    private long _defaultId, _otherId;
    private readonly Tag _setting = new() { TagName = "Sinnoh", TagTypeId = TagTypeEnum.Setting }, _genre = new() { TagName = "Drama", TagTypeId = TagTypeEnum.Genre };

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _authorId = await SeedUserAsync("Author");
        _memberId = await SeedUserAsync("Member");
        _storyId = await SeedStoryAsync(_authorId);
        _membersStoryId = await SeedStoryAsync(_memberId);
        _recommendationId = await SeedRecommendationAsync(_memberId, _storyId);

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        SpotlightSlot slot = new() { GrantedToUserId = _memberId, Status = SpotlightSlotStatus.Available, GrantedUtc = DateTime.UtcNow };
        db.AddRange(slot, _setting, _genre,
            new StoryAcknowledgment { StoryId = _storyId, AcknowledgedUserId = _memberId, AcknowledgmentRoleId = 1, StatusId = StoryAcknowledgmentStatus.Pending, DateAcknowledged = DateTime.UtcNow },
            new StoryLineage { SourceStoryId = _membersStoryId, TargetStoryId = _storyId, RelationshipTypeId = 1, StatusId = StoryLineageStatus.Pending, DateCreated = DateTime.UtcNow });
        await db.SaveChangesAsync();
        _slotId = slot.SlotId;

        SetActiveUser(FakeActiveUserContext.Moderator(_authorId));
        IServiceProvider services = scope.ServiceProvider;
        _pollId = await services.GetRequiredService<IPollWriteService>().CreateSitePollAsync(new()
        {
            PollName = "Starter?", ResultsVisibility = PollResultsVisibility.Always, AnonymityMode = PollAnonymityMode.Anonymous,
            Options = [new(null, "Turtwig"), new(null, "Piplup")],
        });
        IChapterWriteService chapters = services.GetRequiredService<IChapterWriteService>();
        _chapterId = await chapters.CreateChapterAsync(NewChapter(null));
        _otherId = await chapters.AddAlternateVersionAsync(_chapterId, NewChapter(null));
        _defaultId = await CountAsync($"SELECT primary_content_id::int AS \"Value\" FROM chapters");
    }

    private CreateChapterDto NewChapter(Rating? rating) => new() { StoryId = _storyId, ChapterText = "<p>text</p>", Rating = rating };

    private static readonly string
        Remove = SetRecommendation(RecommendationStatusEnum.Rejected),
        Ask = $"UPDATE recommendations SET status_id = {(short)RecommendationStatusEnum.NeedsRevision}, revision_request_note = 'Reword it'",
        Correct = "SELECT 1 FROM recommendations FOR NO KEY UPDATE; UPDATE recommendation_details SET text = '<p>corrected</p>'",
        Accept = $"UPDATE story_acknowledgments SET status_id = {(short)StoryAcknowledgmentStatus.Accepted}",
        Decline = $"UPDATE story_acknowledgments SET status_id = {(short)StoryAcknowledgmentStatus.Declined}",
        Approve = $"UPDATE story_lineages SET status_id = {(short)StoryLineageStatus.Approved}",
        Reject = $"UPDATE story_lineages SET status_id = {(short)StoryLineageStatus.Rejected}",
        Redeem = $"{SpotlightLocks.BookingLockSql}; UPDATE spotlight_slots SET status = {(short)SpotlightSlotStatus.Redeemed}",
        SwitchDefault = "SELECT 1 FROM stories FOR NO KEY UPDATE; " +
            "UPDATE chapters SET primary_content_id = (SELECT chapter_content_id FROM chapter_contents WHERE sort_order = 1)";

    private static string SetRecommendation(RecommendationStatusEnum status) =>
        $"UPDATE recommendations SET status_id = {(short)status}, revision_request_note = NULL";

    private static string RateStory(Rating rating) => $"UPDATE stories SET rating = {(short)rating}";

    private static string RateVersion(int sortOrder) => "SELECT 1 FROM stories FOR NO KEY UPDATE; " +
        $"UPDATE chapter_contents SET rating = {(short)Rating.M} WHERE sort_order = {sortOrder}";

    /// <summary>Each pair with what is stored before it, the statements of the decision that lands first, and the call
    /// that meets it.</summary>
    private static readonly Dictionary<string, (string Before, string First, Func<SimultaneousDecisionTests, Task> Second)> Pairs = new()
    {
        ["a revision beside a removal"] = (SetRecommendation(RecommendationStatusEnum.NeedsRevision), Remove, t => t.EditAsync()),
        ["an edit beside a removal"] = ("", Remove, t => t.EditAsync()),
        ["an edit beside a request for a revision"] = ("", Ask, t => t.EditAsync()),
        ["a delete beside a removal"] = ("", Remove, t => t.RecommendAsync(t._memberId, s => s.DeleteAsync(t._recommendationId))),
        ["a Hidden Gem beside a removal"] = ("", Remove, t => t.RecommendAsync(t._memberId, s => s.SetHiddenGemAsync(t._recommendationId, true))),
        ["a spotlight beside a removal"] = ("", Remove, t => t.RecommendAsync(t._authorId, s => s.SetHighlightedByAuthorAsync(t._recommendationId, true))),
        ["a request for a revision beside a removal"] = ("", Remove, t => t.AskRevisionAsync()),
        ["a request for a revision beside an edit"] = ("", Correct, t => t.AskRevisionAsync()),
        ["two at once that unblock"] = (Remove, SetRecommendation(RecommendationStatusEnum.Approved), t => t.RecommendAsync(t._authorId, s => s.UnblockAsync(t._recommendationId))),
        ["a removal beside a delete"] = ("", "DELETE FROM recommendations", t => t.RemoveAsync()),
        ["a removal beside an edit"] = ("", Correct, t => t.RemoveAsync()),
        ["an accepted credit beside a declined one"] = ("", Decline, t => t.CreditAsync(s => s.AcceptAsync(t._storyId, 1))),
        ["a declined credit beside an accepted one"] = ("", Accept, t => t.CreditAsync(s => s.DeclineAsync(t._storyId, 1))),
        ["an accepted credit beside its revocation"] = ("", "DELETE FROM story_acknowledgments", t => t.CreditAsync(s => s.AcceptAsync(t._storyId, 1))),
        ["an approved link beside a rejected one"] = ("", Reject, t => t.LinkAsync(s => s.ApproveLineageAsync(t._membersStoryId, t._storyId, 1))),
        ["a rejected link beside an approved one"] = ("", Approve, t => t.LinkAsync(s => s.RejectLineageAsync(t._membersStoryId, t._storyId, 1))),
        ["a rejected link beside its removal"] = ("", "DELETE FROM story_lineages", t => t.LinkAsync(s => s.RejectLineageAsync(t._membersStoryId, t._storyId, 1))),
        ["a slot's revocation beside its booking"] = ("", Redeem, t => t.CallAsync<ISpotlightSlotAllocator>(
            FakeActiveUserContext.Moderator(t._authorId), s => s.RevokeSlotAsync(t._slotId))),
        ["a poll's close beside another"] = ("", "UPDATE base_polls SET date_closed = date_opened + interval '1 microsecond'", t => t.ClosePollAsync()),
        ["a poll's close beside its opening moved on"] = ("", "UPDATE base_polls SET date_opened = date_opened + interval '1 day'", t => t.ClosePollAsync()),
        ["a new default version beside its rating above the story"] = ("", RateVersion(1), t => t.MakeDefaultAsync()),
        ["a new default version beside the story rated below it"] =
            ($"{RateStory(Rating.M)}; {RateVersion(1)}", RateStory(Rating.T), t => t.MakeDefaultAsync()),
        ["a story rated below a version beside that made the default"] =
            ($"{RateStory(Rating.M)}; {RateVersion(1)}", SwitchDefault, t => t.RateStoryLowerAsync()),
        ["a story rated lower beside its default version's rating"] = (RateStory(Rating.M), RateVersion(0), t => t.RateStoryLowerAsync()),
        ["a default version's rating beside the story rated below it"] = (RateStory(Rating.M), RateStory(Rating.T), t => t.WriteAsync(
            s => s.UpdateChapterContentAsync(new() { ChapterContentId = t._defaultId, ChapterText = "<p>new</p>", Rating = Rating.M }))),
        ["a new chapter's rating beside the story rated below it"] = (RateStory(Rating.M), RateStory(Rating.T), t => t.WriteAsync(
            s => s.CreateChapterAsync(t.NewChapter(Rating.M)))),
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
                (SELECT json_agg(n) FROM notifications n), (SELECT json_agg(b) FROM user_badges b),
                (SELECT json_agg(p) FROM base_polls p), (SELECT json_agg(t ORDER BY story_id) FROM stories t),
                (SELECT json_agg(c) FROM chapters c), (SELECT json_agg(v ORDER BY chapter_content_id) FROM chapter_contents v))
            """;
        string stored = (string)(await command.ExecuteScalarAsync())!;
        command.CommandText = close;
        if (close != "") await command.ExecuteNonQueryAsync();
        return stored;
    }

    private Task EditAsync() => RecommendAsync(_memberId, s => s.EditAsync(
        new(_recommendationId, $"<p>{new string('a', RecommendationConstants.MinLength)}</p>", null)));

    private Task AskRevisionAsync() => RecommendAsync(_authorId, s => s.RequestRevisionAsync(_recommendationId, "Too short", SeededRecommendation));

    private Task RemoveAsync() => RecommendAsync(_authorId, s => s.RemoveAsync(_recommendationId, SeededRecommendation));

    private Task RecommendAsync(int userId, Func<IRecommendationWriteService, Task> call) => CallAsync(SignedIn(userId), call);

    private Task CreditAsync(Func<IStoryAcknowledgmentWriteService, Task> call) => CallAsync(SignedIn(_memberId), call);

    private Task LinkAsync(Func<IStoryLineageWriteService, Task> call) => CallAsync(SignedIn(_authorId), call);

    private Task ClosePollAsync() => CallAsync<IPollWriteService>(FakeActiveUserContext.Moderator(_authorId), s => s.ClosePollAsync(_pollId));

    private Task WriteAsync(Func<IChapterWriteService, Task> call) => CallAsync(SignedIn(_authorId), call);

    private Task MakeDefaultAsync() => WriteAsync(s => s.SetPrimaryVersionAsync(_chapterId, _otherId));

    private Task RateStoryLowerAsync() => CallAsync<IStoryWriteService>(SignedIn(_authorId), s => s.UpdateStoryAsync(new()
    {
        StoryId = _storyId, Title = "Title", ShortDescription = "text", LongDescription = "<p>text</p>",
        Rating = Rating.T, PostApprovalStatus = StoryStatusEnum.InProgress,
        StoryTags =
        [
            new StoryTagDTO { TagId = _setting.TagId, Priority = TagPriority.Primary, TagTypeEnum = TagTypeEnum.Setting },
            new StoryTagDTO { TagId = _genre.TagId, Priority = TagPriority.Primary, TagTypeEnum = TagTypeEnum.Genre },
        ],
    }));

    private static FakeActiveUserContext SignedIn(int userId) => FakeActiveUserContext.AuthenticatedUser(userId, showMatureContent: false);

    private async Task CallAsync<TService>(FakeActiveUserContext caller, Func<TService, Task> call) where TService : notnull
    {
        SetActiveUser(caller);
        using IServiceScope scope = Factory.Services.CreateScope();
        await call(scope.ServiceProvider.GetRequiredService<TService>());
    }
}
