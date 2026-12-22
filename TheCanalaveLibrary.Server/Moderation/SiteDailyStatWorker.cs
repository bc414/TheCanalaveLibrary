using Microsoft.EntityFrameworkCore;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Hosted driver for the daily <c>site_daily_stats</c> upsert (WU-SiteDailyStat,
/// layer8-data-marts.md). Unlike <see cref="DiscoveryMartWorker"/>, this does not swap staging
/// tables — it upserts one row per completed UTC day via <see cref="SiteDailyStatAggregator"/>.
///
/// At startup, backfills every day up to yesterday that has no row, over a bounded lookback —
/// "bounded" so a long-empty table or a fresh deploy doesn't try to reconstruct years of history it
/// has no data for. Then runs once per day at the configured off-hours hour, aggregating the
/// previous completed UTC day.
///
/// A failed upsert is logged as Error and the days after it are still written; the next startup's
/// backfill fills the day it left out.
/// TestAppFactory removes this worker so integration tests upsert deterministically via
/// <see cref="SiteDailyStatAggregator"/> directly (same treatment as the discovery-mart worker).
/// </summary>
public sealed class SiteDailyStatWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<SiteDailyStatWorker> logger) : BackgroundService
{
    /// <summary>Startup gap-fill never reaches back further than this many days — a long-empty
    /// table (e.g. first deploy of this feature) has no historical source data to reconstruct
    /// anyway; this bounds the bootstrap to "recently missed days," not "all of history."</summary>
    internal const int MaxBackfillDays = 30;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let startup (migrations, seeding) settle before touching the database.
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            await BackfillMissingDaysAsync(scope, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Site-daily-stat startup backfill failed; daily schedule continues");
        }

        int rebuildHourUtc = configuration.GetValue("Marts:RebuildHourUtc", 3);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(DiscoveryMartWorker.DelayUntilNext(rebuildHourUtc, DateTime.UtcNow), stoppingToken);

                await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                SiteDailyStatAggregator aggregator = scope.ServiceProvider.GetRequiredService<SiteDailyStatAggregator>();
                // One clock reading picks the day and decides its active_users measurability.
                DateTime now = DateTime.UtcNow;
                DateOnly yesterday = PreviousCompletedUtcDay(now);
                await aggregator.UpsertDayAsync(yesterday, now, stoppingToken);
                logger.LogInformation("site_daily_stats upserted for {StatDate}", yesterday);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Daily site_daily_stats upsert failed; the next startup's backfill fills the day");
            }
        }
    }

    private async Task BackfillMissingDaysAsync(AsyncServiceScope scope, CancellationToken ct)
    {
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        DateTime now = DateTime.UtcNow;
        DateOnly target = PreviousCompletedUtcDay(now);
        List<DateOnly> existing = await context.SiteDailyStats.Select(s => s.StatDate).ToListAsync(ct);
        List<DateOnly> missingDays = MissingDays(existing, target, MaxBackfillDays);
        if (missingDays.Count == 0) return;

        logger.LogInformation(
            "site_daily_stats backfilling {Count} missing day(s) up to {Target}", missingDays.Count, target);

        SiteDailyStatAggregator aggregator = scope.ServiceProvider.GetRequiredService<SiteDailyStatAggregator>();
        await aggregator.UpsertDaysAsync(missingDays, now, ct);
    }

    /// <summary>The most recent UTC day that has fully elapsed as of <paramref name="nowUtc"/> —
    /// "yesterday" in UTC terms. Public test seam — the repo deliberately has no
    /// InternalsVisibleTo (see <c>ServerWriteRateLimitService</c>/<c>SmtpEmailSender</c>).</summary>
    public static DateOnly PreviousCompletedUtcDay(DateTime nowUtc) =>
        DateOnly.FromDateTime(nowUtc.Date.AddDays(-1));

    /// <summary>
    /// The days with no row in <paramref name="existing"/> among the last <paramref name="maxBackfillDays"/>
    /// up to and including <paramref name="target"/>, oldest first. Gaps before the latest row count: a day
    /// whose upsert failed is followed by days that were written.
    /// Public test seam — the repo deliberately has no InternalsVisibleTo.
    /// </summary>
    public static List<DateOnly> MissingDays(IEnumerable<DateOnly> existing, DateOnly target, int maxBackfillDays) =>
        Enumerable.Range(1 - maxBackfillDays, maxBackfillDays).Select(target.AddDays).Except(existing).ToList();
}
