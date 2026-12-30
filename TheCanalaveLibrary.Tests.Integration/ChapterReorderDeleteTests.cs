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
/// Integration tests for <see cref="IChapterWriteService.MoveChapterAsync"/> and
/// <see cref="IChapterWriteService.DeleteChapterAsync"/> (WU45 — drag-to-reorder + deletion).
/// Covers: contiguous renumbering both directions (the negative-pass discipline against the
/// unique (story_id, chapter_number) index), author gating, target-range validation, arc-bound
/// shifts under the remove+insert composition (grow when a chapter moves in, shrink when one
/// moves out, slide when the change is before the arc, untouched after), empty-arc auto-delete,
/// arc saves from a list another tab renumbered,
/// delete cascades (contents + read state + TPT-safe comment removal incl. base_comments rows),
/// and Story.WordCount refresh after delete.
///
/// <b>Per-test seeding:</b> author via <c>SeedUserAsync</c>, story via <c>SeedStoryAsync</c>,
/// chapters via <c>IChapterWriteService.CreateChapterAsync</c> (the real append-only write path,
/// so PrimaryContentId/contents rows are realistic), arcs via <c>IStoryArcWriteService</c>.
/// Tier: Integration (Testcontainers Postgres via <see cref="PostgresFixture"/>).
/// </summary>
[Collection("Postgres")]
public class ChapterReorderDeleteTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _authorId;
    private int _otherUserId;
    private int _storyId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _authorId    = await SeedUserAsync("author");
        _otherUserId = await SeedUserAsync("other");
        _storyId     = await SeedStoryAsync(_authorId);
        SetActiveUser(_authorId);
    }

    // ── Move: renumbering ────────────────────────────────────────────────────────

    [Fact]
    public async Task Move_Later_ShiftsInterveningDown_AndLandsAtTarget()
    {
        await SeedChaptersAsync(5); // titles "Ch A".."Ch E" at numbers 1..5

        await MoveAsync(2, 4); // B: 2 → 4

        (await TitlesInOrderAsync()).Should().ContainInOrder("Ch A", "Ch C", "Ch D", "Ch B", "Ch E");
        await AssertContiguousNumberingAsync(5);
    }

    [Fact]
    public async Task Move_Earlier_ShiftsInterveningUp_AndLandsAtTarget()
    {
        await SeedChaptersAsync(5);

        await MoveAsync(4, 2); // D: 4 → 2

        (await TitlesInOrderAsync()).Should().ContainInOrder("Ch A", "Ch D", "Ch B", "Ch C", "Ch E");
        await AssertContiguousNumberingAsync(5);
    }

    [Fact]
    public async Task Move_ToFirstAndLast_Work()
    {
        await SeedChaptersAsync(4);

        await MoveAsync(3, 1);
        (await TitlesInOrderAsync()).Should().ContainInOrder("Ch C", "Ch A", "Ch B", "Ch D");

        await MoveAsync(1, 4);
        (await TitlesInOrderAsync()).Should().ContainInOrder("Ch A", "Ch B", "Ch D", "Ch C");
        await AssertContiguousNumberingAsync(4);
    }

    [Fact]
    public async Task Move_SamePosition_IsNoOp()
    {
        await SeedChaptersAsync(3);
        await MoveAsync(2, 2);
        (await TitlesInOrderAsync()).Should().ContainInOrder("Ch A", "Ch B", "Ch C");
    }

    [Fact]
    public async Task Move_TargetOutOfRange_ThrowsValidation()
    {
        List<int> ids = await SeedChaptersAsync(3);
        using IServiceScope scope = Factory.Services.CreateScope();
        Func<Task> act = () => scope.ServiceProvider.GetRequiredService<IChapterWriteService>()
            .MoveChapterAsync(ids[0], 1, ids[2], 4);
        await act.Should().ThrowAsync<ChapterValidationException>();
    }

    [Fact]
    public async Task Move_NonAuthor_ThrowsUnauthorized()
    {
        await SeedChaptersAsync(3);
        SetActiveUser(_otherUserId);
        Func<Task> act = () => MoveAsync(1, 2);
        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task Move_MissingChapter_ThrowsKeyNotFound()
    {
        List<int> ids = await SeedChaptersAsync(2);
        using IServiceScope scope = Factory.Services.CreateScope();
        Func<Task> act = () => scope.ServiceProvider.GetRequiredService<IChapterWriteService>()
            .MoveChapterAsync(999_999, 1, ids[1], 2);
        await act.Should().ThrowAsync<KeyNotFoundException>();
    }

    // ── Move: a list another tab renumbered ──────────────────────────────────────

    [Fact]
    public async Task Move_FromAStaleList_OverHttp_IsRefused_AndChangesNothing_ThenMovesFromTheNewNumber()
    {
        // The list still shows Ch C as 3, a number Ch D holds since Ch B was deleted elsewhere.
        List<int> ids = await SeedChaptersAsync(4);
        int arcId = await CreateArcAsync(_storyId, "Book 1", 3, 4);
        await DeleteAsync(ids[1]);
        ClientChapterWriteService client = new(Factory.CreateClient());

        Func<Task> stale = () => client.MoveChapterAsync(ids[2], 3, ids[0], 1);

        (await stale.Should().ThrowAsync<ChapterValidationException>())
            .Which.Errors.Should().ContainSingle().Which.Should().Contain("renumbered");
        (await TitlesInOrderAsync()).Should().Equal("Ch A", "Ch C", "Ch D");
        StoryArcDto arc = (await GetArcsAsync(_storyId)).Single(a => a.StoryArcId == arcId);
        (arc.StartChapterNumber, arc.EndChapterNumber).Should().Be((2, 3), "only the delete shifted the arc");

        await client.MoveChapterAsync(ids[2], 2, ids[0], 1);
        (await TitlesInOrderAsync()).Should().Equal("Ch C", "Ch A", "Ch D");
    }

    [Fact]
    public async Task Move_OntoAChapterRenumberedElsewhere_IsRefused_AndChangesNothing()
    {
        // The list still shows Ch C as 3, a number Ch B holds since the two swapped elsewhere.
        List<int> ids = await SeedChaptersAsync(3);
        await MoveAsync(2, 3);
        using IServiceScope scope = Factory.Services.CreateScope();

        Func<Task> stale = () => scope.ServiceProvider.GetRequiredService<IChapterWriteService>()
            .MoveChapterAsync(ids[0], 1, ids[2], 3);

        await stale.Should().ThrowAsync<ChapterValidationException>("it would land on Ch B's place, not Ch C's");
        (await TitlesInOrderAsync()).Should().Equal("Ch A", "Ch C", "Ch B");
    }

    [Fact]
    public async Task Move_DuringAConcurrentRenumbering_WaitsForIt_AndIsRefused()
    {
        List<int> ids = await SeedChaptersAsync(3);

        Func<Task> move = () => DuringAConcurrentSwapAsync(ids[1], ids[2], svc => svc.MoveChapterAsync(ids[1], 2, ids[0], 1));

        await move.Should().ThrowAsync<ChapterValidationException>("Ch B held number 2 only until the other move committed");
        (await TitlesInOrderAsync()).Should().Equal("Ch A", "Ch C", "Ch B");
        await AssertContiguousNumberingAsync(3);
    }

    // ── Move: a transient failure ────────────────────────────────────────────────

    [Fact]
    public async Task Move_ACommitWhoseAcknowledgementIsLost_MovesTheChapterOnce()
    {
        // A replay would be refused: Ch B no longer holds number 2 once the first attempt has landed.
        await SeedChaptersAsync(5);
        StoryDeletionTests.LostCommitAcknowledgement lostAck = new();

        await MoveThroughAsync(lostAck, 2, 4);

        lostAck.Fired.Should().BeTrue("the first commit's acknowledgement must have been lost");
        (await TitlesInOrderAsync()).Should().Equal("Ch A", "Ch C", "Ch D", "Ch B", "Ch E");
        await AssertContiguousNumberingAsync(5);
    }

    [Fact]
    public async Task Move_RetriedAfterAnAttemptThatRolledBack_StartsFromTheDatabasesNumbers()
    {
        // The first attempt fails on its second pass, with the moved range tracked at the negative numbers
        // its first pass wrote and the rollback took back.
        await SeedChaptersAsync(5);
        InterleavingCommandInterceptor failsOnce = new(ConnectionString, "UPDATE chapters SET chapter_number",
            failWith: new NpgsqlException("The connection dropped.", new IOException("connection reset")),
            interceptReaders: true, fireOnMatch: 2);

        await MoveThroughAsync(failsOnce, 2, 4);

        failsOnce.Fired.Should().BeTrue("the second pass must have failed");
        (await TitlesInOrderAsync()).Should().Equal("Ch A", "Ch C", "Ch D", "Ch B", "Ch E");
        await AssertContiguousNumberingAsync(5);
    }

    // ── Move: arc-bound composition (WU45 settled rule) ──────────────────────────

    [Fact]
    public async Task Move_IntoArcSpan_GrowsTheArc()
    {
        await SeedChaptersAsync(8);
        int arcId = await CreateArcAsync(_storyId, "Book 1", 1, 4);

        await MoveAsync(7, 3); // outside chapter dropped inside the arc

        StoryArcDto arc = (await GetArcsAsync(_storyId)).Single(a => a.StoryArcId == arcId);
        (arc.StartChapterNumber, arc.EndChapterNumber).Should().Be((1, 5),
            "a chapter moved into an arc's span joins it — the arc grows by one");
    }

    [Fact]
    public async Task Move_OutOfArc_ShrinksTheArc()
    {
        await SeedChaptersAsync(8);
        int arcId = await CreateArcAsync(_storyId, "Book 1", 1, 4);

        await MoveAsync(2, 8); // arc chapter dragged past the end of the story

        StoryArcDto arc = (await GetArcsAsync(_storyId)).Single(a => a.StoryArcId == arcId);
        (arc.StartChapterNumber, arc.EndChapterNumber).Should().Be((1, 3),
            "a chapter moved out of an arc leaves it — the arc shrinks by one");
    }

    [Fact]
    public async Task Move_WhollyBeforeArc_SlidesTheArc()
    {
        await SeedChaptersAsync(8);
        int arcId = await CreateArcAsync(_storyId, "Book 2", 5, 8);

        await MoveAsync(6, 2); // move happens inside the arc→before-it direction

        StoryArcDto arc = (await GetArcsAsync(_storyId)).Single(a => a.StoryArcId == arcId);
        (arc.StartChapterNumber, arc.EndChapterNumber).Should().Be((6, 8),
            "removing at 6 (inside) then inserting at 2 (before) nets Start+1, End+0");
    }

    [Theory]
    [InlineData(3, 5)]
    [InlineData(3, 2)] // up onto the arc's first place
    [InlineData(5, 6)] // down onto its last
    [InlineData(2, 6)]
    [InlineData(6, 2)]
    public async Task Move_WithinSameArc_LeavesBoundsUnchanged(int from, int to)
    {
        await SeedChaptersAsync(8);
        int arcId = await CreateArcAsync(_storyId, "Book 1", 2, 6);

        await MoveAsync(from, to);

        StoryArcDto arc = (await GetArcsAsync(_storyId)).Single(a => a.StoryArcId == arcId);
        (arc.StartChapterNumber, arc.EndChapterNumber).Should().Be((2, 6),
            "a chapter that only changes its place in the arc stays in it");
    }

    [Fact]
    public async Task Move_VacatesSingleChapterArc_AutoDeletesIt()
    {
        await SeedChaptersAsync(5);
        await CreateArcAsync(_storyId, "Interlude", 3, 3);

        await MoveAsync(3, 5);

        (await GetArcsAsync(_storyId)).Should().BeEmpty(
            "an arc whose only chapter was moved away is empty (Start > End) — auto-deleted");
    }

    // ── Delete ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Delete_RenumbersLaterChaptersDown()
    {
        List<int> chapterIds = await SeedChaptersAsync(4);

        await DeleteAsync(chapterIds[1]); // delete "Ch B" (number 2)

        (await TitlesInOrderAsync()).Should().ContainInOrder("Ch A", "Ch C", "Ch D");
        await AssertContiguousNumberingAsync(3);
    }

    [Fact]
    public async Task Delete_DuringAConcurrentRenumbering_WaitsForIt_AndKeepsItsOrder()
    {
        List<int> ids = await SeedChaptersAsync(3);

        await DuringAConcurrentSwapAsync(ids[1], ids[2], svc => svc.DeleteChapterAsync(ids[0]));

        (await TitlesInOrderAsync()).Should().Equal("Ch C", "Ch B");
        await AssertContiguousNumberingAsync(2);
    }

    [Fact]
    public async Task Delete_CascadesContentsReadStateAndComments_InclBaseRows()
    {
        List<int> chapterIds = await SeedChaptersAsync(2);
        int chapterId = chapterIds[0];
        await SeedChapterCommentAsync(chapterId, _otherUserId, "Great chapter!");
        await SeedReadRowAsync(_otherUserId, chapterId);

        await DeleteAsync(chapterId);

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.ChapterContents.AnyAsync(cc => cc.ChapterId == chapterId)).Should().BeFalse();
        (await db.UserChapterInteractions.AnyAsync(i => i.ChapterId == chapterId)).Should().BeFalse();
        (await db.ChapterComments.AnyAsync(cc => cc.ChapterId == chapterId)).Should().BeFalse();
        // The TPT trap this path specifically guards: no orphaned base_comments row survives.
        (await db.BaseComments.AnyAsync(bc => bc.CommentText == "Great chapter!")).Should().BeFalse(
            "deleting via EF must remove the TPT base row, not just the chapter_comments child row");
    }

    [Fact]
    public async Task Delete_ShrinksCoveringArc_AndAutoDeletesEmptiedArc()
    {
        List<int> chapterIds = await SeedChaptersAsync(6);
        int bookOneId = await CreateArcAsync(_storyId, "Book 1", 1, 3);
        await CreateArcAsync(_storyId, "Interlude", 4, 4);
        int bookTwoId = await CreateArcAsync(_storyId, "Book 2", 5, 6);

        await DeleteAsync(chapterIds[3]); // delete number 4 — the Interlude's only chapter

        IReadOnlyList<StoryArcDto> arcs = await GetArcsAsync(_storyId);
        arcs.Should().HaveCount(2, "the emptied single-chapter arc auto-deletes");
        StoryArcDto bookOne = arcs.Single(a => a.StoryArcId == bookOneId);
        (bookOne.StartChapterNumber, bookOne.EndChapterNumber).Should().Be((1, 3),
            "an arc wholly before the deletion is untouched");
        StoryArcDto bookTwo = arcs.Single(a => a.StoryArcId == bookTwoId);
        (bookTwo.StartChapterNumber, bookTwo.EndChapterNumber).Should().Be((4, 5),
            "an arc wholly after the deletion slides down by one");
    }

    [Fact]
    public async Task Delete_RefreshesStoryWordCount()
    {
        // Story.WordCount counts published chapters only (WU-CounterSymmetry): SeedChaptersAsync
        // creates drafts, which contribute 0, so publish both before measuring.
        List<int> seeded = await SeedChaptersAsync(2); // each chapter body has a known word count
        foreach (int id in seeded) await PublishAsync(id);
        int before = await LoadStoryWordCountAsync();
        before.Should().BeGreaterThan(0, "both published chapters count");

        List<int> ids = await CurrentChapterIdsAsync();
        await DeleteAsync(ids[0]);

        int after = await LoadStoryWordCountAsync();
        after.Should().BeLessThan(before, "the deleted chapter's words leave the story total");
    }

    [Fact]
    public async Task Delete_NonAuthor_ThrowsUnauthorized()
    {
        List<int> ids = await SeedChaptersAsync(1);
        SetActiveUser(_otherUserId);
        Func<Task> act = () => DeleteAsync(ids[0]);
        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task Delete_MissingChapter_ThrowsKeyNotFound()
    {
        Func<Task> act = () => DeleteAsync(999_999);
        await act.Should().ThrowAsync<KeyNotFoundException>();
    }

    // ── An arc saved from a list another tab renumbered ──────────────────────────

    [Fact]
    public async Task SaveArc_FromAStaleList_OverHttp_IsRefused_AndChangesNothing_ThenSavesFromTheNewOne()
    {
        List<int> stale = await SeedChaptersAsync(4);
        int arcId = await CreateArcAsync(_storyId, "Book 1", 2, 2);
        await MoveAsync(1, 3); // elsewhere: Ch B is 1 now, and its arc with it
        ClientStoryArcWriteService client = new(Factory.CreateClient());

        Func<Task> update = () => client.UpdateArcAsync(new(arcId, "Book 1", 2, 2, stale));
        Func<Task> create = () => client.CreateArcAsync(new(_storyId, "Book 2", 3, 9, stale));

        (await update.Should().ThrowAsync<StoryArcValidationException>())
            .Which.Errors.Should().ContainSingle().Which.Should().Contain("renumbered");
        await create.Should().ThrowAsync<StoryArcValidationException>("chapter 3 is Ch A now, not Ch C");
        StoryArcDto arc = (await GetArcsAsync(_storyId)).Should().ContainSingle().Subject;
        (arc.StartChapterNumber, arc.EndChapterNumber).Should().Be((1, 1), "the arc still covers Ch B");

        await client.UpdateArcAsync(new(arcId, "Book 1", 1, 2, await CurrentChapterIdsAsync()));
        (await GetArcsAsync(_storyId)).Single().EndChapterNumber.Should().Be(2);
    }

    [Fact]
    public async Task SaveArc_FromAListAChapterWasDeletedFrom_IsRefused_AndOneOnlyAddedToIsNot()
    {
        List<int> listed = await SeedChaptersAsync(3);
        await CreateArcAsync(_storyId, "Book 1", 1, 9, listed[..2]);

        await DeleteAsync(listed[2]);
        Func<Task> stale = () => CreateArcAsync(_storyId, "Book 2", 10, 12, listed);

        await stale.Should().ThrowAsync<StoryArcValidationException>("chapter 3 is gone, so the next one added takes its number");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SaveArc_DuringAConcurrentRenumbering_WaitsForIt_AndIsRefused(bool existing)
    {
        List<int> ids = await SeedChaptersAsync(3);
        int arcId = existing ? await CreateArcAsync(_storyId, "Book 1", 2, 2) : 0;

        Func<Task> save = () => DuringAConcurrentSwapAsync(ids[1], ids[2], async _ =>
        {
            using IServiceScope scope = Factory.Services.CreateScope();
            IStoryArcWriteService arcs = scope.ServiceProvider.GetRequiredService<IStoryArcWriteService>();
            if (existing) await arcs.UpdateArcAsync(new(arcId, "Renamed", 2, 2, ids));
            else await arcs.CreateArcAsync(new(_storyId, "Renamed", 2, 2, ids));
        });

        await save.Should().ThrowAsync<StoryArcValidationException>("Ch B held number 2 only until the move committed");
        (await GetArcsAsync(_storyId)).Should().NotContain(a => a.Title == "Renamed");
    }

    // ── Private helpers ───────────────────────────────────────────────────────────

    /// <summary>
    /// Creates <paramref name="count"/> chapters through the real append-only write path,
    /// titled "Ch A", "Ch B", … so order assertions read naturally. Returns ChapterIds in
    /// creation (= chapter number) order.
    /// </summary>
    private async Task<List<int>> SeedChaptersAsync(int count)
    {
        List<int> ids = [];
        for (int i = 0; i < count; i++)
        {
            using IServiceScope scope = Factory.Services.CreateScope();
            IChapterWriteService svc = scope.ServiceProvider.GetRequiredService<IChapterWriteService>();
            ids.Add(await svc.CreateChapterAsync(new CreateChapterDto
            {
                StoryId     = _storyId,
                Title       = $"Ch {(char)('A' + i)}",
                ChapterText = $"<p>Body of chapter {(char)('A' + i)} with several words.</p>"
            }));
        }
        return ids;
    }

    /// <summary>Moves the chapter at <paramref name="from"/> onto the one at <paramref name="to"/>, as a list
    /// just loaded would.</summary>
    private async Task MoveAsync(int from, int to)
    {
        List<int> ids = await CurrentChapterIdsAsync();
        using IServiceScope scope = Factory.Services.CreateScope();
        IChapterWriteService svc = scope.ServiceProvider.GetRequiredService<IChapterWriteService>();
        await svc.MoveChapterAsync(ids[from - 1], from, ids[to - 1], to);
    }

    /// <summary>
    /// Runs <paramref name="write"/> while another session's move, its lock taken as the service takes it,
    /// has swapped the two chapters' numbers but not committed; that move commits once the write waits on it.
    /// </summary>
    private async Task DuringAConcurrentSwapAsync(int chapterId, int otherChapterId, Func<IChapterWriteService, Task> write)
    {
        await using NpgsqlConnection competing = new(ConnectionString);
        await competing.OpenAsync();
        await using NpgsqlTransaction tx = await competing.BeginTransactionAsync();
        await using (NpgsqlCommand swap = new($"""
            SELECT 1 FROM stories WHERE story_id = {_storyId} FOR NO KEY UPDATE;
            UPDATE chapters SET chapter_number = -chapter_number WHERE chapter_id IN ({chapterId}, {otherChapterId});
            UPDATE chapters c SET chapter_number = -o.chapter_number FROM chapters o
            WHERE (c.chapter_id, o.chapter_id) IN (({chapterId}, {otherChapterId}), ({otherChapterId}, {chapterId}));
            """, competing, tx))
            await swap.ExecuteNonQueryAsync();

        using IServiceScope scope = Factory.Services.CreateScope();
        Task running = write(scope.ServiceProvider.GetRequiredService<IChapterWriteService>());
        (await WaitUntilAsync(AnyLockWaitAsync)).Should().BeTrue("the write reached what the other move holds");
        await tx.CommitAsync();
        await running;
    }

    private async Task MoveThroughAsync(IInterceptor interceptor, int from, int to)
    {
        List<int> ids = await CurrentChapterIdsAsync();
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerChapterWriteService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerChapterWriteService>(scope, ConnectionString, interceptor);
        await using (writeDb)
            await svc.MoveChapterAsync(ids[from - 1], from, ids[to - 1], to);
    }

    private async Task PublishAsync(int chapterId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IChapterWriteService svc = scope.ServiceProvider.GetRequiredService<IChapterWriteService>();
        await svc.SetPublishedAsync(chapterId, true);
    }

    private async Task DeleteAsync(int chapterId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IChapterWriteService svc = scope.ServiceProvider.GetRequiredService<IChapterWriteService>();
        await svc.DeleteChapterAsync(chapterId);
    }

    private async Task<int> CreateArcAsync(int storyId, string title, int start, int end, IReadOnlyList<int>? listed = null)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IStoryArcWriteService svc = scope.ServiceProvider.GetRequiredService<IStoryArcWriteService>();
        return await svc.CreateArcAsync(new CreateStoryArcDto(storyId, title, start, end, listed ?? []));
    }

    private async Task<IReadOnlyList<StoryArcDto>> GetArcsAsync(int storyId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IStoryArcReadService svc = scope.ServiceProvider.GetRequiredService<IStoryArcReadService>();
        return await svc.GetArcsForStoryAsync(storyId);
    }

    private async Task<List<string>> TitlesInOrderAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Chapters.AsNoTracking()
            .Where(c => c.StoryId == _storyId)
            .OrderBy(c => c.ChapterNumber)
            .Select(c => c.Title)
            .ToListAsync();
    }

    private async Task<List<int>> CurrentChapterIdsAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Chapters.AsNoTracking()
            .Where(c => c.StoryId == _storyId)
            .OrderBy(c => c.ChapterNumber)
            .Select(c => c.ChapterId)
            .ToListAsync();
    }

    private async Task AssertContiguousNumberingAsync(int expectedCount)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        List<int> numbers = await db.Chapters.AsNoTracking()
            .Where(c => c.StoryId == _storyId)
            .OrderBy(c => c.ChapterNumber)
            .Select(c => c.ChapterNumber)
            .ToListAsync();
        numbers.Should().Equal(Enumerable.Range(1, expectedCount),
            "renumbering must always leave a contiguous 1..N sequence");
    }

    private async Task SeedChapterCommentAsync(int chapterId, int commenterId, string text)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.ChapterComments.Add(new ChapterComment
        {
            ChapterId   = chapterId,
            UserId      = commenterId,
            CommentText = text,
            DatePosted  = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private async Task SeedReadRowAsync(int userId, int chapterId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.UserChapterInteractions.Add(new UserChapterInteraction
        {
            UserId              = userId,
            ChapterId           = chapterId,
            IsRead              = true,
            ReadProgress        = 1f,
            LastInteractionDate = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private async Task<int> LoadStoryWordCountAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Stories.AsNoTracking()
            .Where(s => s.StoryId == _storyId)
            .Select(s => s.WordCount)
            .SingleAsync();
    }
}
