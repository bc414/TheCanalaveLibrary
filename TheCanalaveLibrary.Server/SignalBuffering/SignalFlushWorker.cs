namespace TheCanalaveLibrary.Server;

/// <summary>The flush half of a signal buffer: drains its buffer once and returns the rows written.</summary>
public interface ISignalFlusher
{
    Task<int> FlushAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Periodic drain worker for one signal buffer (layer2-services.md §"Signal Buffering" — the
/// pattern's cadence half), registered once per flusher. Ticks every <see cref="FlushInterval"/>,
/// delegating each cycle to <typeparamref name="TFlusher"/>; a failed cycle logs (the flusher already
/// restored the batch) and the loop continues.
///
/// <b>Singleton-worker discipline:</b> exactly one instance per flusher per web process. At N≥2 nodes
/// each node drains only its own in-process buffer, which stays correct (per-node coalescing) — global
/// cross-node coalescing is what the deferred shared-store swap buys.
///
/// <b>Graceful shutdown:</b> after cancellation the worker drains one final time so a deploy
/// doesn't eat the loss window — only a hard crash loses the last interval's signals.
///
/// Excluded from the integration-test host (TestAppFactory) — tests flush deterministically via
/// the flusher instead of racing this timer.
/// </summary>
public sealed class SignalFlushWorker<TFlusher>(
    TFlusher flusher,
    ILogger<SignalFlushWorker<TFlusher>> logger) : BackgroundService
    where TFlusher : ISignalFlusher
{
    /// <summary>Flush cadence — the loss window of the eventually-durable contract.</summary>
    public static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(FlushInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await FlushOneCycleAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Host shutdown — fall through to the final drain.
        }

        // Graceful-shutdown drain: CancellationToken.None because stoppingToken is already
        // cancelled; the host's shutdown timeout still bounds this.
        await FlushOneCycleAsync(CancellationToken.None);
    }

    private async Task FlushOneCycleAsync(CancellationToken cancellationToken)
    {
        try
        {
            await flusher.FlushAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Already logged (with batch size) by the flusher, which also restored the batch.
            // Log at Warning here so the worker loop's survival is itself visible in the timeline.
            logger.LogWarning(ex, "{Flusher} flush cycle failed; worker continues.", typeof(TFlusher).Name);
        }
    }
}
