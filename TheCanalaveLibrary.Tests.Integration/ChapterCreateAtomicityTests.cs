using System.Data.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// <c>CreateChapterAsync</c>'s two saves (insert the chapter and its first version,
/// then point <c>PrimaryContentId</c> at the version) used to commit separately, so a failure between
/// them left a chapter with a NULL primary pointer for good. Since WU-ParityAndRemaining (2026-10-13)
/// both sit in one execution-strategy transaction. The failure is injected on the second save's
/// <c>UPDATE</c> with <see cref="InterleavingCommandInterceptor"/>'s <c>failWith</c> (testing.md
/// "interleave, don't race"). FK parents: the author via <see cref="IntegrationTestBase.SeedUserAsync"/>,
/// the story via <see cref="IntegrationTestBase.SeedStoryAsync"/>. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class ChapterCreateAtomicityTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailureOnThePrimaryPointerUpdate_RollsBackTheWholeCreate(bool import)
    {
        int authorId = await SeedUserAsync();
        int storyId = await SeedStoryAsync(authorId);
        SetActiveUser(FakeActiveUserContext.AuthenticatedUser(authorId, showMatureContent: true));

        InterleavingCommandInterceptor interceptor = new(ConnectionString, "UPDATE chapters SET primary_content_id",
            failWith: new InvalidOperationException("injected: the second save fails"),
            interceptReaders: true);
        using IServiceScope scope = Factory.Services.CreateScope();
        (IChapterWriteService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateGatedService<IChapterWriteService, ServerChapterWriteService>(scope, ConnectionString, interceptor);
        await using (writeDb)
        {
            ImportedChapterDraft draft = new("Doomed", "<p>Words.</p>", 1, []);
            await FluentActions.Awaiting(() => import
                    ? svc.CreateImportedChaptersAsync(new ImportChaptersDto(storyId, [draft, draft]))
                    : svc.CreateChapterAsync(new CreateChapterDto
                    {
                        StoryId = storyId, Title = "Doomed", ChapterText = "<p>Words.</p>", Rating = Rating.E
                    }))
                .Should().ThrowAsync<Exception>();
            writeDb.ChangeTracker.Entries().Should().BeEmpty(
                "the rolled-back rows are dropped, so the circuit's next save cannot act on them");
        }

        interceptor.Fired.Should().BeTrue("the marker must match the pointer update, or this test proves nothing");
        using IServiceScope check = Factory.Services.CreateScope();
        ApplicationDbContext db = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.Chapters.CountAsync(c => c.StoryId == storyId))
            .Should().Be(0, "a chapter with a NULL PrimaryContentId must never be committed");
        (await db.ChapterContents.CountAsync(cc => cc.Chapter.StoryId == storyId)).Should().Be(0);
    }

    [Fact]
    public async Task ACommitWhoseAcknowledgementIsLost_CreatesOneChapter_AndReturnsItsId()
    {
        // A replay would add the chapter again under the next number.
        StoryDeletionTests.LostCommitAcknowledgement lostAck = new();
        (int storyId, int chapterId) = await CreateThroughAsync(lostAck);

        lostAck.Fired.Should().BeTrue("the first commit's acknowledgement must have been lost");
        using IServiceScope check = Factory.Services.CreateScope();
        (await check.ServiceProvider.GetRequiredService<ApplicationDbContext>().Chapters
                .Where(c => c.StoryId == storyId).Select(c => c.ChapterId).ToListAsync())
            .Should().Equal([chapterId]);
    }

    [Fact]
    public async Task ACommitThatNeverLands_IsRetried_AndCreatesTheChapter()
    {
        // The other side of the check: the transaction rolled back, so taking the failed commit for a
        // landed one would answer success with the id of a chapter that does not exist.
        CommitNeverSent neverSent = new();
        (int storyId, int chapterId) = await CreateThroughAsync(neverSent);

        neverSent.Fired.Should().BeTrue("the first commit must have failed");
        using IServiceScope check = Factory.Services.CreateScope();
        (await check.ServiceProvider.GetRequiredService<ApplicationDbContext>().Chapters
                .Where(c => c.StoryId == storyId).Select(c => c.ChapterId).ToListAsync())
            .Should().Equal([chapterId]);
    }

    [Fact]
    public async Task ACommitStillRunningWhenItsConnectionDrops_IsWaitedFor_AndCreatesOneChapter()
    {
        // Postgres finishes a commit whose client is gone, so "in progress" is not a no: a replay would add
        // the chapter again once the first commit lets it through.
        await using NpgsqlConnection other = new(ConnectionString);
        CommitStillRunning running = new(await OpenTransactionAsync(other), checksWhileRunning: 2);
        (int storyId, int chapterId) = await CreateThroughAsync(running);

        running.Checks.Should().Be(3, "the check is repeated until the commit has ended");
        using IServiceScope check = Factory.Services.CreateScope();
        (await check.ServiceProvider.GetRequiredService<ApplicationDbContext>().Chapters
                .Where(c => c.StoryId == storyId).Select(c => c.ChapterId).ToListAsync())
            .Should().Equal([chapterId]);
    }

    [Fact]
    public async Task ACommitThatNeverEnds_FailsTheCreate_AndIsNotReplayed()
    {
        // A dead connection the server has not noticed can stay in progress for hours. The outcome is
        // unknown, so the create fails, and the chapter this commit did land is the only one.
        await using NpgsqlConnection other = new(ConnectionString);
        CommitStillRunning running = new(await OpenTransactionAsync(other), checksWhileRunning: int.MaxValue);

        await FluentActions.Awaiting(() => CreateThroughAsync(running)).Should().ThrowAsync<DbUpdateException>();

        using IServiceScope check = Factory.Services.CreateScope();
        (await check.ServiceProvider.GetRequiredService<ApplicationDbContext>().Chapters.CountAsync()).Should().Be(1);
    }

    /// <summary>Leaves a transaction open on <paramref name="connection"/> and returns its id.</summary>
    internal static async Task<string> OpenTransactionAsync(NpgsqlConnection connection)
    {
        await connection.OpenAsync();
        await connection.BeginTransactionAsync();
        await using NpgsqlCommand id = new("SELECT pg_current_xact_id()::text", connection);
        return (string)(await id.ExecuteScalarAsync())!;
    }

    private async Task<(int StoryId, int ChapterId)> CreateThroughAsync(IInterceptor interceptor)
    {
        int authorId = await SeedUserAsync();
        int storyId = await SeedStoryAsync(authorId);
        SetActiveUser(authorId);
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerChapterWriteService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerChapterWriteService>(scope, ConnectionString, interceptor);
        await using (writeDb)
            return (storyId, await svc.CreateChapterAsync(new CreateChapterDto { StoryId = storyId, ChapterText = "<p>Words.</p>" }));
    }

    /// <summary>Fails the first commit with a transient error before it is sent, so its transaction rolls back.</summary>
    internal sealed class CommitNeverSent : DbTransactionInterceptor
    {
        public bool Fired { get; private set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Fired) return ValueTask.FromResult(result);
            Fired = true;
            throw new NpgsqlException("The connection dropped before the commit.", new IOException("connection reset"));
        }
    }

    /// <summary>Loses the first commit's acknowledgement, and points the first
    /// <paramref name="checksWhileRunning"/> checks of how it ended at <paramref name="openTransactionId"/>, a
    /// transaction still open, so Postgres itself gives the answer it gives for a commit still running.</summary>
    internal sealed class CommitStillRunning(string openTransactionId, int checksWhileRunning)
        : DbCommandInterceptor, IDbTransactionInterceptor
    {
        private bool _lost;

        public int Checks { get; private set; }

        public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (_lost) return Task.CompletedTask;
            _lost = true;
            throw new NpgsqlException("The connection dropped during the commit.", new IOException("connection reset"));
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("pg_xact_status") && ++Checks <= checksWhileRunning)
                command.Parameters[0].Value = openTransactionId;
            return ValueTask.FromResult(result);
        }
    }
}
