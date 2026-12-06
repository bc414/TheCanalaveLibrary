namespace TheCanalaveLibrary.Server;

/// <summary>
/// The hosted loop of a worker/body sweep pair: after a 5 s startup delay it sweeps once per
/// <c>sweepInterval</c>, each cycle in a fresh DI scope that resolves <typeparamref name="TSweeper"/>. A
/// failed cycle is logged at Error as <c>sweepName</c> and the loop survives it, sweeping again next tick.
/// </summary>
public abstract class ScopedSweepWorker<TSweeper>(
    IServiceScopeFactory scopeFactory,
    ILogger logger,
    TimeSpan sweepInterval,
    string sweepName) : BackgroundService
    where TSweeper : notnull
{
    protected ILogger Logger { get; } = logger;

    /// <summary>One cycle's sweep, against the sweeper resolved from this cycle's scope.</summary>
    protected abstract Task SweepAsync(TSweeper sweeper, CancellationToken stoppingToken);

    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let startup (migrations, seeding) settle before touching the database.
        try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
        catch (OperationCanceledException) { return; }

        using var timer = new PeriodicTimer(sweepInterval);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                await SweepAsync(scope.ServiceProvider.GetRequiredService<TSweeper>(), stoppingToken);

                if (!await timer.WaitForNextTickAsync(stoppingToken)) return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "{Sweep} failed; retrying next tick", sweepName);
                try { if (!await timer.WaitForNextTickAsync(stoppingToken)) return; }
                catch (OperationCanceledException) { return; }
            }
        }
    }
}
