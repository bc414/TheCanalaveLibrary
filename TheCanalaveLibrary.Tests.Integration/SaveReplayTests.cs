using System.Xml.Linq;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A save outside a <c>WriteTransaction</c> is applied once however its commit ends. EF's own replays one
/// whose acknowledgement was lost, so a conversation was started twice and a removed sign-in answered a
/// concurrency failure. Every save goes through <c>ApplicationDbContext.SaveChangesAsync</c>, so one graph
/// create, one <c>UserManager</c> delete and the key ring's synchronous save stand for all of them.
/// Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class SaveReplayTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Fact]
    public async Task ACreateWhoseAcknowledgementIsLost_IsSavedOnce_AndReturnsItsId()
    {
        StoryDeletionTests.LostCommitAcknowledgement lostAck = new();
        await StartConversationThroughAsync(lostAck);
        lostAck.Commits.Should().Be(1, "the commit landed, its acknowledgement was lost, and nothing was replayed");
    }

    [Fact]
    public async Task ACreateWhoseCommitNeverLands_IsRetried_AndSavesEveryRow()
    {
        // The rolled-back attempt had saved the whole graph, so its rows must still count as unsaved.
        ChapterCreateAtomicityTests.CommitNeverSent neverSent = new();
        await StartConversationThroughAsync(neverSent);
        neverSent.Fired.Should().BeTrue("the first commit must have failed");
    }

    [Fact]
    public async Task ACreateWhoseCommitIsStillRunning_IsWaitedFor_AndSavedOnce()
    {
        await using NpgsqlConnection other = new(ConnectionString);
        ChapterCreateAtomicityTests.CommitStillRunning running =
            new(await ChapterCreateAtomicityTests.OpenTransactionAsync(other), checksWhileRunning: 2);
        await StartConversationThroughAsync(running);
        running.Checks.Should().Be(3, "the check is repeated until the commit has ended");
    }

    [Fact]
    public async Task AUserManagerDeleteWhoseAcknowledgementIsLost_AnswersSuccess()
    {
        // The save deletes the sign-in and changes the user's concurrency stamp: a replay fails on both.
        int userId = await SeedUserAsync();
        StoryDeletionTests.LostCommitAcknowledgement lostAck = new();
        using IServiceScope scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.ExecuteSqlAsync(
            $"""INSERT INTO "AspNetUserLogins" (login_provider, provider_key, user_id) VALUES ('Google', 'key', {userId})""");

        (CanalaveUserStore store, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<CanalaveUserStore>(scope, ConnectionString, lostAck);
        await using (writeDb)
        {
            UserManager<User> users = ActivatorUtilities.CreateInstance<UserManager<User>>(scope.ServiceProvider, store);
            User user = (await users.FindByIdAsync(userId.ToString()))!;
            (await users.RemoveLoginAsync(user, "Google", "key")).Succeeded.Should().BeTrue();
            (await users.GetLoginsAsync(user)).Should().BeEmpty();
        }
        lostAck.Commits.Should().Be(1, "the commit landed, its acknowledgement was lost, and nothing was replayed");
    }

    [Fact]
    public async Task AKeyWhoseAcknowledgementIsLost_IsStoredOnce()
    {
        StoryDeletionTests.LostCommitAcknowledgement lostAck = new();
        await using ServiceProvider services = new ServiceCollection()
            .AddSingleton<IActiveUserContext>(FakeActiveUserContext.Anonymous())
            .AddDbContext<ApplicationDbContext>(options => options
                .UseNpgsql(ConnectionString, npgsql => npgsql.EnableRetryOnFailure())
                .UseSnakeCaseNamingConvention()
                .AddInterceptors(lostAck))
            .BuildServiceProvider();

        // Not a <key>: the tests' reset leaves the key ring's table alone, and the shared host reads it.
        new EntityFrameworkCoreXmlRepository<ApplicationDbContext>(services, NullLoggerFactory.Instance)
            .StoreElement(new XElement("notAKey"), nameof(SaveReplayTests));

        using IServiceScope check = Factory.Services.CreateScope();
        (await check.ServiceProvider.GetRequiredService<ApplicationDbContext>().DataProtectionKeys
                .Where(k => k.FriendlyName == nameof(SaveReplayTests)).ExecuteDeleteAsync())
            .Should().Be(1);
        lostAck.Fired.Should().BeTrue("the first commit's acknowledgement must have been lost");
    }

    /// <summary>Starts a conversation over a write context carrying <paramref name="interceptor"/>, then
    /// asserts that it is stored once, whole, under the returned id.</summary>
    private async Task StartConversationThroughAsync(IInterceptor interceptor)
    {
        int senderId = await SeedUserAsync();
        int recipientId = await SeedUserAsync();
        SetActiveUser(senderId);

        int conversationId;
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            (ServerMessagingWriteService svc, ApplicationDbContext writeDb) =
                InterleavingCommandInterceptor.CreateService<ServerMessagingWriteService>(scope, ConnectionString, interceptor);
            await using (writeDb)
                conversationId = await svc.StartConversationAsync(new StartConversationDto(recipientId, "Hello", "<p>Hi.</p>"));
        }

        using IServiceScope check = Factory.Services.CreateScope();
        Conversation stored = await check.ServiceProvider.GetRequiredService<ApplicationDbContext>().Conversations
            .Include(c => c.ConversationParticipants).Include(c => c.PrivateMessages).SingleAsync();
        stored.ConversationId.Should().Be(conversationId);
        stored.ConversationParticipants.Select(p => p.UserId).Should().BeEquivalentTo([senderId, recipientId]);
        stored.PrivateMessages.Should().ContainSingle();
    }
}
