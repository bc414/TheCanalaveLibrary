namespace TheCanalaveLibrary.Server;

/// <summary>
/// Hosted driver for the poll edit-notification sweep (<see cref="PollEditNotificationSweeper"/>
/// holds the body — worker/body split per the <c>SpotlightGoLiveWorker</c> pattern). A one-minute
/// cadence bounds notification lateness past the 30-minute quiet period; the sweep query is a
/// partial-index range scan (<c>ix_base_polls_last_edited_at</c>), so the idle cost is negligible.
/// <c>TestAppFactory</c> removes this worker; integration tests call the sweeper directly.
/// </summary>
public sealed class PollEditNotificationWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<PollEditNotificationWorker> logger)
    : ScopedSweepWorker<PollEditNotificationSweeper>(
        scopeFactory, logger, TimeSpan.FromMinutes(1), "Poll edit sweep")
{
    protected override async Task SweepAsync(PollEditNotificationSweeper sweeper, CancellationToken stoppingToken)
    {
        int stamped = await sweeper.SweepAsync(stoppingToken);
        if (stamped > 0)
            Logger.LogInformation("Poll edit sweep notified voters of {Count} poll(s)", stamped);
    }
}
