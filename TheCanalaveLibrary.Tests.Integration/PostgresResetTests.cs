using FluentAssertions;
using Npgsql;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>The per-test reset against another connection reading the test database.</summary>
[Collection("Postgres")]
public sealed class PostgresResetTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Fact]
    public async Task Reset_WhileAReaderHoldsATable_WaitsForItWithoutEitherDeadlocking()
    {
        await SeedStoryAsync();
        await using NpgsqlConnection reader = new(ConnectionString);
        await reader.OpenAsync();
        await using NpgsqlTransaction tx = await reader.BeginTransactionAsync();

        async Task ReadAsync(string table)
        {
            await using NpgsqlCommand command = new($"SELECT count(*) FROM {table}", reader, tx);
            await command.ExecuteScalarAsync();
        }

        // site_daily_stats is the last table Respawn's TRUNCATE names, stories one it locks before it.
        await ReadAsync("site_daily_stats");
        Task reset = InitializeAsync(); // the per-test reset itself
        // Time for a reset that locks table by table to take stories and queue on site_daily_stats;
        // the reader's next read would then close the cycle Postgres breaks with 40P01.
        await Task.Delay(200);
        await ReadAsync("stories");
        reset.IsCompleted.Should().BeFalse("the reset waits while the reader holds a table");
        await tx.CommitAsync();
        await reset;

        (await CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM stories")).Should().Be(0);
    }
}
