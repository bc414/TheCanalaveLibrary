using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Drains the <see cref="UserActivityBuffer"/> into one batched upsert on <c>User.LastActiveUtc</c>
/// (WU-SiteDailyStat — the signal-buffering pattern's flush half, layer2-services.md;
/// sibling of <see cref="ReadingProgressFlusher"/>). <c>GREATEST</c> is Postgres's null-tolerant
/// max — a first-ever ping (existing value NULL) just adopts the new stamp, so the merge is
/// idempotent when a batch that landed but lost its reply is restored and written again.
/// </summary>
public sealed class UserActivityFlusher(
    UserActivityBuffer buffer,
    IServiceScopeFactory scopeFactory,
    ILogger<UserActivityFlusher> logger)
    : SignalFlusher<(int UserId, DateTime LastActiveUtc)>(
        buffer.Drain, buffer.Restore, scopeFactory, logger,
        CanalaveTelemetry.UserActivity.Source,
        spanName: "UserActivity.Flush",
        batchSizeTag: "canalave.useractivity.batch_size",
        CanalaveTelemetry.UserActivity.FlushBatchSize, CanalaveTelemetry.UserActivity.FlushDuration,
        failureTemplate: "User-activity flush failed; {BatchSize} entries restored to the buffer for retry.")
{
    // Locked by id, as a notification locks its recipients, or the two could deadlock. A user_id that no longer
    // exists (mid-window account deletion) drops out of the join rather than failing the batch.
    private const string UpsertSql =
        """
        UPDATE "AspNetUsers" u
        SET last_active_utc = GREATEST(u.last_active_utc, x.last_active_utc)
        FROM (
            SELECT a.id, p.last_active_utc
            FROM unnest(@user_ids, @stamps) AS p(user_id, last_active_utc)
            JOIN "AspNetUsers" a ON a.id = p.user_id
            ORDER BY a.id FOR NO KEY UPDATE OF a) x
        WHERE u.id = x.id
        """;

    protected override Task WriteAsync(ApplicationDbContext writeDb, List<(int UserId, DateTime LastActiveUtc)> batch, CancellationToken cancellationToken)
    {
        var userIds = new int[batch.Count];
        var stamps = new DateTime[batch.Count];
        for (int i = 0; i < batch.Count; i++)
            (userIds[i], stamps[i]) = batch[i];

        return writeDb.Database.ExecuteSqlRawAsync(
            UpsertSql,
            [
                new NpgsqlParameter("user_ids", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = userIds },
                new NpgsqlParameter("stamps", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz) { Value = stamps },
            ],
            cancellationToken);
    }
}
