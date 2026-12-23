using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Drains the <see cref="ReadingProgressBuffer"/> into one batched PostgreSQL upsert
/// (L2 — the signal-buffering pattern's flush half, layer2-services.md).
///
/// Batch mechanics: <c>unnest(array...)</c> feeding <c>INSERT … ON CONFLICT DO UPDATE</c> — the
/// PostgreSQL replacement for SQL-Server-era TVP+MERGE (<c>MERGE</c> would demand PG 15+; this
/// needs nothing). The upsert is <b>idempotent</b> (GREATEST / OR merge semantics), so a batch that
/// landed but lost its reply, restored to the buffer as failed, is safely written again.
///
/// Normally invoked by <see cref="SignalFlushWorker{TFlusher}"/> on its cadence; tests call
/// <see cref="SignalFlusher{TEntry}.FlushAsync"/> directly for deterministic flushes (testing.md — the
/// timer alone would be flaky under the per-test Respawn reset).
/// </summary>
public sealed class ReadingProgressFlusher(
    ReadingProgressBuffer buffer,
    IServiceScopeFactory scopeFactory,
    ILogger<ReadingProgressFlusher> logger)
    : SignalFlusher<(int UserId, int ChapterId, float MaxProgress, DateTime LastTimestampUtc)>(
        buffer.Drain, buffer.Restore, scopeFactory, logger,
        CanalaveTelemetry.ReadingProgress.Source,
        spanName: "ReadingProgress.Flush",
        batchSizeTag: "canalave.readingprogress.batch_size",
        CanalaveTelemetry.ReadingProgress.FlushBatchSize, CanalaveTelemetry.ReadingProgress.FlushDuration,
        failureTemplate: "Reading-progress flush failed; {BatchSize} entries restored to the buffer for retry.")
{
    // The joins drop pings whose chapter/user was deleted mid-read — without them one stale ping would
    // FK-fail the whole batch. They lock each chapter and user as the FK checks do, so a delete under way
    // is waited for and none can start before the commit. is_read is computed in C# (same float comparison
    // as the old direct write), never re-derived in SQL where real→double promotion shifts the 0.9 edge.
    //
    // The chapter join also carries the kind-(g) parent check (WU-ParentVisibility, settled
    // 2026-07-26: "validate at drain time"), joining through to the owning story so progress is only
    // ever persisted for a published chapter of a published, non-taken-down story. Buffer entry stays
    // a pure in-memory write with no added latency, which is the point of the signal-buffer axiom.
    // Only the confidentiality axis applies here: the flush runs in a background scope with no viewer,
    // so per-viewer consent has nothing to evaluate against. DiscoveryMartSchema.VisibleStory is the
    // existing SQL spelling of that predicate — reused rather than restated so the two cannot drift.
    private static readonly string UpsertSql =
        $"""
        INSERT INTO user_chapter_interactions (user_id, chapter_id, read_progress, last_interaction_date, is_read)
        SELECT x.user_id, x.chapter_id, x.read_progress, x.last_interaction_date, x.is_read
        FROM unnest(@user_ids, @chapter_ids, @progresses, @stamps, @is_reads)
             AS x(user_id, chapter_id, read_progress, last_interaction_date, is_read)
        JOIN chapters c ON c.chapter_id = x.chapter_id
        JOIN stories s ON s.story_id = c.story_id
        JOIN "AspNetUsers" u ON u.id = x.user_id
        WHERE c.is_published AND {DiscoveryMartSchema.VisibleStory}
        ORDER BY c.chapter_id, u.id FOR KEY SHARE OF c, u
        ON CONFLICT (user_id, chapter_id) DO UPDATE SET
            read_progress         = GREATEST(user_chapter_interactions.read_progress, EXCLUDED.read_progress),
            last_interaction_date = GREATEST(user_chapter_interactions.last_interaction_date, EXCLUDED.last_interaction_date),
            is_read               = user_chapter_interactions.is_read OR EXCLUDED.is_read
        """;

    protected override Task WriteAsync(
        ApplicationDbContext writeDb,
        List<(int UserId, int ChapterId, float MaxProgress, DateTime LastTimestampUtc)> batch,
        CancellationToken cancellationToken)
    {
        var userIds = new int[batch.Count];
        var chapterIds = new int[batch.Count];
        var progresses = new float[batch.Count];
        var stamps = new DateTime[batch.Count];
        var isReads = new bool[batch.Count];
        for (int i = 0; i < batch.Count; i++)
        {
            (userIds[i], chapterIds[i], progresses[i], stamps[i]) = batch[i];
            isReads[i] = batch[i].MaxProgress >= 0.9f;
        }

        return writeDb.Database.ExecuteSqlRawAsync(
            UpsertSql,
            [
                new NpgsqlParameter("user_ids", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = userIds },
                new NpgsqlParameter("chapter_ids", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = chapterIds },
                new NpgsqlParameter("progresses", NpgsqlDbType.Array | NpgsqlDbType.Real) { Value = progresses },
                new NpgsqlParameter("stamps", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz) { Value = stamps },
                new NpgsqlParameter("is_reads", NpgsqlDbType.Array | NpgsqlDbType.Boolean) { Value = isReads },
            ],
            cancellationToken);
    }
}
