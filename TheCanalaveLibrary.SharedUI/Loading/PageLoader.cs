using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// One read of a page, which the page may ask for again before it is answered: a move, a page turn, the reload after an
/// action. Only the last one asked for is shown, and after a failed reload the page says that what it shows is out of
/// date, until a read has succeeded. On trial (owner ruling).
/// <para>
/// A read keeps its answers in locals and returns what puts them on the page, which runs only if no later read has been
/// asked for. Each call ends with the last read asked for, so what comes after it sees what the page shows by then. What
/// the page changed by itself while a read was on its way, as a new name just saved, that read's answer has to keep.
/// </para>
/// </summary>
/// <param name="what">What is read, for the log: a literal, whose named placeholders <paramref name="ids"/> fills.</param>
public sealed class PageLoader(ILogger logger, string what, Func<object?[]> ids)
{
    private int _asked;
    private readonly List<TaskCompletionSource<(Exception? Failure, bool Own)>> _calls = []; // waiting for the last read's end
    private bool _accepted; // an action was, since what is shown was read

    /// <summary>What a failed reload has to say: a list, to follow the refusal of an action in one <see cref="ErrorAlert"/>.</summary>
    public IReadOnlyList<string>? OutOfDate { get; private set; }

    public bool OutOfDateIsSessionExpired { get; private set; }

    /// <summary>Reads something else to show: the page's first load, another entity, another page or sort. Throws only what
    /// this read itself failed with, for the caller to say or for the error boundary.</summary>
    public async Task ShowAsync(Func<Task<Action>> read)
    {
        if (await AskAsync(read) is (Exception failure, true)) ExceptionDispatchInfo.Throw(failure);
    }

    /// <summary>Reads again what is shown, after an action that was accepted or <paramref name="refused"/>. Never throws: a
    /// failure leaves what is shown and becomes <see cref="OutOfDate"/>.</summary>
    public async Task ReloadAsync(Func<Task<Action>> read, bool refused = false)
    {
        _accepted |= !refused;
        if (await AskAsync(read) is not (Exception failure, bool own)) return;
        // A later read's failure is logged where that read was asked for.
        ILogger log = own ? logger : NullLogger.Instance;
        OutOfDate = [$"{(_accepted ? "Your action went through, but what" : "What")} this page shows is out of date. "
            + log.ReloadMessageFor(failure, $"Reading {what} again failed unexpectedly", ids())];
        OutOfDateIsSessionExpired = failure is SessionExpiredException;
    }

    private Task<(Exception? Failure, bool Own)> AskAsync(Func<Task<Action>> read)
    {
        TaskCompletionSource<(Exception?, bool)> call = new();
        _calls.Add(call);
        _ = ReadAsync(read, ++_asked);
        return call.Task;
    }

    private async Task ReadAsync(Func<Task<Action>> read, int own)
    {
        Exception? failure = null;
        object?[] asked = ids(); // the page may be on another entity once this fails
        try
        {
            Action show = await read();
            if (own != _asked) return;
            (OutOfDate, OutOfDateIsSessionExpired, _accepted) = (null, false, false);
            show();
        }
        catch (Exception ex)
        {
            failure = ex;
            if (own != _asked)
            {
                logger.LogUnshown(ex, $"Reading {what} failed after a later read had been asked for", asked);
                return;
            }
        }

        // Each call has a source of its own: of several that await one task, all but one resume later than its end.
        TaskCompletionSource<(Exception?, bool)>[] calls = [.. _calls];
        _calls.Clear();
        foreach (TaskCompletionSource<(Exception?, bool)> call in calls) call.SetResult((failure, call == calls[^1]));
    }
}
