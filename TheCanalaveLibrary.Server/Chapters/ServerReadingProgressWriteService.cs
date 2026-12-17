using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Buffered reading-progress writer (L2). Pings land in the in-process
/// <see cref="ReadingProgressBuffer"/> (O(1) coalescing merge, no DB hit);
/// <see cref="SignalFlushWorker{TFlusher}"/> batch-flushes on its cadence. Contract per the
/// interface: eventually-durable, loss window = one flush interval.
/// </summary>
public class ServerReadingProgressWriteService(
    ReadingProgressBuffer buffer,
    IActiveUserContext activeUser) : IReadingProgressWriteService
{
    public Task RecordProgressAsync(int chapterId, float progress)
    {
        // Checked ahead of the anonymous no-op too, so a bad value gets the same 400 from every caller.
        ReadingProgressBuffer.ThrowIfOutOfRange(progress);

        // Anonymous viewers no-op (interface contract).
        if (activeUser.UserId is int userId)
            buffer.Record(userId, chapterId, progress);
        return Task.CompletedTask;
    }
}
