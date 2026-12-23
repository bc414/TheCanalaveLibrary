using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Drains the <see cref="ViewCountBuffer"/> into one batched upsert on <c>daily_story_stats</c>
/// (L2 — the signal-buffering pattern's flush half; sibling of
/// <see cref="ReadingProgressFlusher"/>). The table is migration-managed raw DDL with no EF model —
/// an <b>accumulated stat table (ground truth, not a rebuildable mart)</b>; today's row per story
/// gains the window's coalesced views, and lifetime total = SUM over the story's rows.
///
/// Unlike the reading-progress flush's GREATEST/OR merge, the additive <c>+=</c> upsert is <b>not</b> idempotent when a
/// batch that landed but lost its reply is restored and written again — an accepted rare over-count on a
/// metric that is lossy/approximate by contract (and never a sort key).
/// </summary>
public sealed class ViewCountFlusher(
    ViewCountBuffer buffer,
    IServiceScopeFactory scopeFactory,
    ILogger<ViewCountFlusher> logger)
    : SignalFlusher<(int StoryId, int Views)>(
        buffer.Drain, buffer.Restore, scopeFactory, logger,
        CanalaveTelemetry.ViewCount.Source,
        spanName: "ViewCount.Flush",
        batchSizeTag: "canalave.viewcount.batch_size",
        CanalaveTelemetry.ViewCount.FlushBatchSize, CanalaveTelemetry.ViewCount.FlushDuration,
        failureTemplate: "View-count flush failed; {BatchSize} story entries restored to the buffer for retry.")
{
    // The join drops views of stories deleted mid-window (mirrors the daily_story_stats FK, which
    // exists for CASCADE cleanup), so one stale ping cannot fail the batch. It locks each story as that
    // FK's check does, so a delete under way is waited for and none can start before the commit.
    //
    // It also carries the kind-(g) parent check (WU-ParentVisibility, settled 2026-07-26:
    // "validate at drain time"). RecordViewAsync is anonymous-reachable and buffer-only by design —
    // a per-request guard would add a database round-trip to the hottest endpoint on the site and
    // negate the buffer's whole reason for existing. Validating here costs nothing extra: the join
    // was already in the statement, so this is one more predicate on a query that had to run anyway.
    //
    // Only the CONFIDENTIALITY axis is meaningful at drain time. Flushes run in a background scope
    // with no viewer, so per-viewer consent (rating ceiling, reveals) has nobody to be evaluated
    // against — whereas "published and not taken down" is viewer-independent. DiscoveryMartSchema
    // .VisibleStory is the codebase's existing SQL spelling of exactly that predicate; reused rather
    // than restated so the two cannot drift.
    private static readonly string UpsertSql =
        $"""
        INSERT INTO daily_story_stats (story_id, stat_date, view_count)
        SELECT x.story_id, @stat_date, x.view_count
        FROM unnest(@story_ids, @view_counts) AS x(story_id, view_count)
        JOIN stories s ON s.story_id = x.story_id
        WHERE {DiscoveryMartSchema.VisibleStory}
        ORDER BY s.story_id FOR KEY SHARE OF s
        ON CONFLICT (story_id, stat_date) DO UPDATE SET
            view_count = daily_story_stats.view_count + EXCLUDED.view_count
        """;

    protected override Task WriteAsync(ApplicationDbContext writeDb, List<(int StoryId, int Views)> batch, CancellationToken cancellationToken)
    {
        var storyIds = new int[batch.Count];
        var viewCounts = new int[batch.Count];
        for (int i = 0; i < batch.Count; i++)
            (storyIds[i], viewCounts[i]) = batch[i];

        return writeDb.Database.ExecuteSqlRawAsync(
            UpsertSql,
            [
                new NpgsqlParameter("story_ids", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = storyIds },
                new NpgsqlParameter("view_counts", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = viewCounts },
                new NpgsqlParameter("stat_date", NpgsqlDbType.Date) { Value = DateOnly.FromDateTime(DateTime.UtcNow) },
            ],
            cancellationToken);
    }
}
