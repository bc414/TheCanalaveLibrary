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
/// EF Core's own failed-command and failed-save lines are Debug on the write context
/// (<c>ApplicationDbContext.OnConfiguring</c>; logging.md §"Unhandled exceptions"): a constraint race a
/// service catches and answers by design writes no Error line, and an unhandled failure is logged at
/// Error once, by whatever catches it last.
/// Tier: Integration (a real 23505 from Testcontainers Postgres).
/// </summary>
[Collection("Postgres")]
public class DatabaseFailureLoggingTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Fact]
    public async Task AFailedSave_LogsEfCoresFailureLinesAtDebug_NeverAtError()
    {
        int follower = await SeedUserAsync("Follower");
        int followed = await SeedUserAsync("Followed");
        await SeedFollowAsync(follower, followed);

        using FakeLoggerProvider provider = new();
        using ILoggerFactory loggers = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Debug).AddProvider(provider));
        DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(ConnectionString)
            .UseSnakeCaseNamingConvention()
            .UseLoggerFactory(loggers)
            .Options;
        using IServiceScope scope = Factory.Services.CreateScope();
        await using ApplicationDbContext db = new(options, scope.ServiceProvider.GetRequiredService<IActiveUserContext>());

        // The pre-fix FollowAsync's loser: a tracked insert onto pk_followed_users.
        db.FollowedUsers.Add(new FollowedUser { UserId = follower, FollowedUserId = followed, DateFollowed = DateTime.UtcNow });
        await FluentActions.Awaiting(() => db.SaveChangesAsync()).Should().ThrowAsync<DbUpdateException>();

        IReadOnlyList<FakeLogRecord> records = provider.Collector.GetSnapshot();
        records.Should().Contain(r => r.Id.Id == RelationalEventId.CommandError.Id && r.Level == LogLevel.Debug);
        records.Should().Contain(r => r.Id.Id == CoreEventId.SaveChangesFailed.Id && r.Level == LogLevel.Debug);
        records.Should().NotContain(r => r.Level >= LogLevel.Error, "the caller's catch, or the outermost one, owns the Error line");
    }
}
