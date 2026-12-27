using System.Data.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A write that was stored answers as accepted when nothing can be read after it. A failed read of what the answer is
/// made of reached the caller as the write's own failure, so a message was sent twice, a like that was stored was shown
/// as not given, and a moderator who saved a tag again was told that it is already there. That no write reads after its
/// commit is <c>PostCommitReadTests</c>' (Unit) to find. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class AnswerReadFailureTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _authorId;
    private int _memberId;
    private int _storyId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _authorId = await SeedUserAsync("Author");
        _memberId = await SeedUserAsync("Member");
        _storyId = await SeedStoryAsync(_authorId);
        SetActiveUser(_memberId);
    }

    [Fact]
    public async Task ALike_IsAnsweredWithoutItsCount()
    {
        int chapterId = await SeedChapterAsync(_storyId), postId = await SeedProfileBlogPostAsync(_authorId);
        int recommendationId = await SeedRecommendationAsync(_authorId, _storyId);
        long commentId = await WithAsync<ICommentWriteService, long>(s => s.PostChapterCommentAsync(new() { ChapterId = chapterId, CommentText = "<p>Hi.</p>" }));
        LikeResultDto liked = new(LikeCount: null, IsLiked: true);

        (await AnswerAsync<ServerCommentWriteService, LikeResultDto>(s => s.SetLikeAsync(commentId, true), warns: true)).Should().Be(liked);
        (await AnswerAsync<ServerBlogPostWriteService, LikeResultDto>(s => s.SetLikeAsync(postId, true), warns: true)).Should().Be(liked);
        (await AnswerAsync<ServerRecommendationWriteService, LikeResultDto>(s => s.SetLikeAsync(recommendationId, true), warns: true)).Should().Be(liked);

        (await CountAsync($"SELECT like_count AS \"Value\" FROM base_comments")).Should().Be(1);
        (await CountAsync($"SELECT like_count AS \"Value\" FROM base_blog_posts")).Should().Be(1);
        (await CountAsync($"SELECT like_count AS \"Value\" FROM recommendations")).Should().Be(1);
    }

    [Fact]
    public async Task AVote_IsAnsweredWithoutThePoll()
    {
        SetActiveUser(FakeActiveUserContext.Moderator(_authorId));
        int pollId = await WithAsync<IPollWriteService, int>(s => s.CreateSitePollAsync(new()
        {
            PollName = "Favorite starter?", Options = [new(null, "Turtwig"), new(null, "Chimchar")],
        }));
        int optionId = await CountAsync($"SELECT MIN(poll_option_id) AS \"Value\" FROM poll_options");
        SetActiveUser(_memberId);

        (await AnswerAsync<ServerPollWriteService, PollDto?>(s => s.VoteAsync(pollId, [optionId], false, new PollEditDto().AnonymityMode), warns: true)).Should().BeNull();

        (await CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM poll_votes WHERE poll_option_id = {optionId}")).Should().Be(1);
    }

    /// <summary>Its post was hidden once the vote had passed the check of it.</summary>
    [Fact]
    public async Task AVoteOnAPollHiddenSince_IsAnsweredWithoutThePoll()
    {
        int postId = await SeedProfileBlogPostAsync(_authorId);
        SetActiveUser(_authorId);
        int pollId = await WithAsync<IPollWriteService, int>(s => s.CreateBlogPostPollAsync(postId, new()
        {
            PollName = "Favorite starter?", Options = [new(null, "Turtwig"), new(null, "Chimchar")],
        }));
        int optionId = await CountAsync($"SELECT MIN(poll_option_id) AS \"Value\" FROM poll_options");
        SetActiveUser(_memberId);
        InterleavingCommandInterceptor hides = new(ConnectionString, "INSERT INTO poll_votes",
            "UPDATE profile_blog_posts SET is_published = false", interceptReaders: true);
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerPollWriteService polls, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerPollWriteService>(scope, ConnectionString, hides);

        await using (writeDb)
            (await polls.VoteAsync(pollId, [optionId], false, new PollEditDto().AnonymityMode)).Should().BeNull();

        hides.Fired.Should().BeTrue();
        (await CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM poll_votes WHERE poll_option_id = {optionId}")).Should().Be(1);
    }

    [Fact]
    public async Task AMessage_IsAnsweredWithItsSender()
    {
        int conversationId = await WithAsync<IMessagingWriteService, int>(s => s.StartConversationAsync(new(_authorId, "Hello", "<p>first</p>")));

        MessageDto sent = await AnswerAsync<ServerMessagingWriteService, MessageDto>(s => s.SendMessageAsync(conversationId, "<p>second</p>"));

        sent.SenderUsername.Should().StartWith("Member");
        (await CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM private_messages")).Should().Be(2);
    }

    [Fact]
    public async Task ATag_IsAnsweredWithTheWarningOfItsMissingSprite()
    {
        SetActiveUser(FakeActiveUserContext.Moderator(_memberId));

        TagSaveResult created = await AnswerAsync<ServerTagWriteService, TagSaveResult>(s => s.CreateTagAsync(
            new() { TagName = "Missingno", TagTypeId = TagTypeEnum.Character, SpriteIdentifier = "0" }));
        string? updated = await AnswerAsync<ServerTagWriteService, string?>(s => s.UpdateTagAsync(
            new() { TagId = created.TagId, TagName = "MissingNo.", TagTypeId = TagTypeEnum.Character, SpriteIdentifier = "0" }));

        created.SpriteWarning.Should().Contain("No sprite asset found");
        updated.Should().Be(created.SpriteWarning);
        (await CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM tags WHERE tag_name = 'MissingNo.'")).Should().Be(1);
    }

    [Fact]
    public async Task ANewVerificationCode_IsAnsweredAsItIsStored()
    {
        string code = await AnswerAsync<ServerExternalVerificationWriteService, string>(s => s.EnsureMyVerificationCodeAsync());

        (await WithAsync<IExternalVerificationWriteService, string>(s => s.EnsureMyVerificationCodeAsync())).Should().Be(code);
    }

    /// <summary>The look is a part of the removal, which fails with it.</summary>
    [Fact]
    public async Task AVouchThatCannotBeLookedForAfterItsRemoval_IsStillThere()
    {
        await SeedVouchAsync(_memberId, _authorId);
        InterleavingCommandInterceptor fails = new(ConnectionString, "SELECT EXISTS", failWith: new InvalidDataException(), interceptReaders: true);
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerFollowingWriteService following, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerFollowingWriteService>(scope, ConnectionString, fails);

        await using (writeDb)
            await following.Invoking(s => s.RemoveVouchAsync(_authorId, withNote: false)).Should().ThrowAsync<InvalidDataException>();

        (await CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM vouches")).Should().Be(1);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────

    /// <summary>What <paramref name="write"/> answers while nothing can be read once it has committed.</summary>
    private async Task<TAnswer> AnswerAsync<TService, TAnswer>(Func<TService, Task<TAnswer>> write, bool warns = false) where TService : notnull
    {
        NoReadAfterTheCommit reads = new();
        FakeLogger<TService> logger = new();
        using IServiceScope scope = Factory.Services.CreateScope();
        ReadContexts contexts = new(scope.ServiceProvider.GetRequiredService<IDbContextFactory<ReadOnlyApplicationDbContext>>(), reads);
        (TService service, ApplicationDbContext writeDb) = InterleavingCommandInterceptor.CreateService<TService>(scope, ConnectionString, reads,
            contexts, typeof(TService) == typeof(ServerTagWriteService) ? new NoSprite(reads) : logger);
        TAnswer answer;
        await using (writeDb) answer = await write(service);

        reads.Committed.Should().BeTrue();
        logger.Collector.GetSnapshot().Where(r => r.Level > LogLevel.Information).Select(r => r.Level)
            .Should().Equal(warns ? [LogLevel.Warning] : []);
        return answer;
    }

    private async Task<TAnswer> WithAsync<TService, TAnswer>(Func<TService, Task<TAnswer>> call) where TService : notnull
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await call(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private sealed class NoReadAfterTheCommit : DbCommandInterceptor, IDbTransactionInterceptor
    {
        public bool Committed { get; private set; }

        public void Read()
        {
            if (Committed) throw new InvalidDataException("Nothing can be read.");
        }

        public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            Committed = true;
            return Task.CompletedTask;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Read();
            return new(result);
        }
    }

    private sealed class ReadContexts(IDbContextFactory<ReadOnlyApplicationDbContext> contexts, NoReadAfterTheCommit reads)
        : IDbContextFactory<ReadOnlyApplicationDbContext>
    {
        public ReadOnlyApplicationDbContext CreateDbContext()
        {
            reads.Read();
            return contexts.CreateDbContext();
        }
    }

    private sealed class NoSprite(NoReadAfterTheCommit reads) : ISpriteAssetProbe
    {
        public Task<bool> ExistsAsync(string themeSlug, string spriteIdentifier, CancellationToken ct = default)
        {
            reads.Read();
            return Task.FromResult(false);
        }
    }
}
