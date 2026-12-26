using System.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Runs a write in one transaction the execution strategy owns, never applied twice however often a
/// transient failure makes the strategy retry it. A write of several statements calls <see cref="RunAsync{T}"/>;
/// a save outside one already runs this way, in <see cref="ApplicationDbContext.SaveChangesAsync(bool, CancellationToken)"/>.
/// A write of one statement calls it too, since on its own the statement commits itself and a lost reply loses
/// what follows it: every <c>ExecuteSql</c>, which EF never retries, so the call fails though the change landed;
/// and an <c>ExecuteUpdate</c>, an <c>ExecuteDelete</c> or a returned row that decides what follows, which the
/// strategy runs again to find its change already made, so it answers 0 rows.
/// <para>
/// A commit can land and still fail for the caller, when the connection drops before its acknowledgement
/// arrives. Replaying it would add the row again, or be refused by the change it made. So before a retry the
/// strategy asks Postgres how that very transaction ended, by its id, rather than infer it from rows: another
/// tab may have changed those since, and they cannot show a commit that is still running.
/// </para>
/// </summary>
internal static class WriteTransaction
{
    /// <summary>How long a commit that outlived its connection may still run before the write fails.</summary>
    private static readonly TimeSpan CommitWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Runs <paramref name="write"/>, commits it and returns the committed attempt's result. Each attempt
    /// starts on an empty change tracker, so the delegate loads what it changes, and a retry never works from
    /// what a rolled-back attempt left tracked. Emptying it is safe because a circuit's
    /// <see cref="WriteGate"/> runs one call at a time on this context, and a request makes one. Post-commit
    /// work (counters, notifications, blob deletes) follows the call, never inside the delegate.
    /// <para>
    /// A row the delegate read and another write deleted before its save starts it over too, on what is there now,
    /// so the call answers as it would after that delete: the rest of its work done, or its own refusal. So does a row
    /// the delegate looked for in vain and another write stored before its save, which then breaks a unique key: the next
    /// attempt finds that row and refuses the name, takes the next free one or changes the row. It finds it only by
    /// comparing as the key does. Bounded, so a write that meets either again and again still ends in the exception.
    /// </para>
    /// </summary>
    internal static async Task<T> RunAsync<T>(ApplicationDbContext writeDb, Func<Task<T>> write)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await CommitAsync(writeDb, _ =>
                {
                    writeDb.ChangeTracker.Clear();
                    return write();
                }, CancellationToken.None);
            }
            catch (Exception ex) when (attempt < 3 && (ex is RowDeletedException || DbErrors.IsUniqueViolation(ex)))
            {
                // Rolled back: the next attempt reads again.
            }
        }
    }

    /// <inheritdoc cref="RunAsync{T}"/>
    internal static Task RunAsync(ApplicationDbContext writeDb, Func<Task> write) =>
        RunAsync(writeDb, async () =>
        {
            await write();
            return true;
        });

    /// <summary>
    /// <see cref="RunAsync{T}"/> without emptying the change tracker, for the context's own save, whose write is
    /// what it tracks, and for a statement run while a caller's tracked changes still wait for theirs. Everything
    /// else calls <see cref="RunAsync{T}"/>. Inside a transaction already open, the write is a part of that one.
    /// </summary>
    internal static Task<T> CommitOnceAsync<T>(
        ApplicationDbContext writeDb, Func<CancellationToken, Task<T>> write, CancellationToken cancellationToken) =>
        writeDb.Database.CurrentTransaction is null ? CommitAsync(writeDb, write, cancellationToken) : write(cancellationToken);

    private static async Task<T> CommitAsync<T>(
        ApplicationDbContext writeDb, Func<CancellationToken, Task<T>> write, CancellationToken cancellationToken)
    {
        string transactionId = "";
        return await writeDb.Database.CreateExecutionStrategy().ExecuteInTransactionAsync(
            async ct =>
            {
                T result = await write(ct);
                transactionId = await writeDb.Database
                    .SqlQuery<string>($"""SELECT pg_current_xact_id()::text AS "Value" """).SingleAsync(ct);
                return result;
            },
            ct => LandedAsync(writeDb, transactionId, ct),
            cancellationToken);
    }

    /// <summary>
    /// Whether the transaction committed. Postgres finishes a commit whose connection dropped, so while it
    /// runs the answer is not no: a replay then would wait on its locks and be applied on top of it.
    /// </summary>
    private static async Task<bool> LandedAsync(ApplicationDbContext writeDb, string transactionId, CancellationToken ct)
    {
        long start = Stopwatch.GetTimestamp();
        while (true)
        {
            string status = await writeDb.Database
                .SqlQuery<string>($"""SELECT pg_xact_status({transactionId}::xid8) AS "Value" """).SingleAsync(ct);
            if (status != "in progress") return status == "committed";

            // Not a transient error, so the strategy gives up here instead of replaying. The server may take
            // far longer to notice a dead connection, and until then nothing says whether the write lands.
            if (Stopwatch.GetElapsedTime(start) > CommitWait)
                throw new DbUpdateException(
                    $"Transaction {transactionId} was still in progress {CommitWait.TotalSeconds:0} seconds after its commit failed, so whether it lands is unknown and it is not retried.");
            await Task.Delay(100, ct);
        }
    }
}
