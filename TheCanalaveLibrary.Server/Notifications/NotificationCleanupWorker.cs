namespace TheCanalaveLibrary.Server;

/// <summary>
/// Hosted driver for the notification cleanup sweep (<see cref="NotificationCleanupSweeper"/>
/// holds the body — worker/body split per the <c>SpotlightGoLiveWorker</c>/<c>SpotlightGoLiveSweeper</c>
/// pattern). A daily cadence is plenty for a 60-day-retention prune; the sweep is one set-based
/// <c>DELETE</c>, so a missed cycle just means slightly more rows next time. <c>TestAppFactory</c>
/// removes this worker; integration tests call the sweeper directly.
/// </summary>
public sealed class NotificationCleanupWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<NotificationCleanupWorker> logger)
    : ScopedSweepWorker<NotificationCleanupSweeper>(
        scopeFactory, logger, TimeSpan.FromHours(24), "Notification cleanup sweep")
{
    protected override Task SweepAsync(NotificationCleanupSweeper sweeper, CancellationToken stoppingToken) =>
        sweeper.SweepAsync(stoppingToken);
}
