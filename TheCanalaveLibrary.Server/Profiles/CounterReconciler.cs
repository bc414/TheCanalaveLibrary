using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// The one counter-correction pass behind <see cref="ContentCounterRecalculator"/> and
/// <see cref="UserStatRecalculator"/>, so a fix to it reaches every counter.
/// </summary>
internal static class CounterReconciler
{
    /// <summary>
    /// Corrects <paramref name="table"/>.<paramref name="counterColumn"/>, keyed by
    /// <paramref name="keyColumn"/>, against an aggregate projecting <c>(<paramref name="aggregateKey"/>,
    /// value)</c>; returns the rows corrected. Two statements: the first fixes rows whose ground truth
    /// differs from the persisted value, <c>IS DISTINCT FROM</c>-guarded so rows-affected means
    /// "actually corrected"; the second zeroes rows with no ground-truth row at all, which an inner join
    /// against the aggregate's GROUP BY output would never visit (a count drifted positive after every
    /// underlying row went). Identifiers are interpolated straight into the SQL: every caller passes its
    /// own constant specs, never input.
    /// </summary>
    public static async Task<long> ApplyAsync(DatabaseFacade db, string table, string keyColumn,
        string counterColumn, string aggregateSql, string aggregateKey, CancellationToken ct)
    {
        string updateMatched =
            $"""
            UPDATE {table} t
            SET {counterColumn} = agg.value
            FROM ({aggregateSql}) agg
            WHERE t.{keyColumn} = agg.{aggregateKey}
              AND t.{counterColumn} IS DISTINCT FROM agg.value
            """;

        string zeroUnmatched =
            $"""
            UPDATE {table} t
            SET {counterColumn} = 0
            WHERE t.{counterColumn} <> 0
              AND NOT EXISTS (SELECT 1 FROM ({aggregateSql}) agg WHERE agg.{aggregateKey} = t.{keyColumn})
            """;

        int matched = await db.ExecuteSqlRawAsync(updateMatched, ct);
        int zeroed = await db.ExecuteSqlRawAsync(zeroUnmatched, ct);
        return matched + zeroed;
    }
}
