namespace TheCanalaveLibrary.Server;

/// <summary>
/// Hosted driver for the spotlight go-live sweep (<see cref="SpotlightGoLiveSweeper"/> holds the
/// body — worker/body split per the <c>SiteDailyStatWorker</c>/<c>SiteDailyStatAggregator</c>
/// pattern). A one-minute cadence bounds notification lateness; the sweep query is a single
/// indexed range scan, so the idle cost is negligible. <c>TestAppFactory</c> removes this worker;
/// integration tests call the sweeper directly.
/// </summary>
public sealed class SpotlightGoLiveWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<SpotlightGoLiveWorker> logger)
    : ScopedSweepWorker<SpotlightGoLiveSweeper>(
        scopeFactory, logger, TimeSpan.FromMinutes(1), "Spotlight go-live sweep")
{
    protected override async Task SweepAsync(SpotlightGoLiveSweeper sweeper, CancellationToken stoppingToken)
    {
        int stamped = await sweeper.SweepAsync(stoppingToken);
        if (stamped > 0)
            Logger.LogInformation("Spotlight go-live sweep notified {Count} placement(s)", stamped);
    }
}
