using Npgsql;

namespace TheCanalaveLibrary.Server;

/// <summary>Tests a write's failure against a named constraint, for the services' race backstops.</summary>
internal static class DbErrors
{
    /// <summary>
    /// True when <paramref name="ex"/> (a <c>DbUpdateException</c> from <c>SaveChanges</c>, or the
    /// <see cref="PostgresException"/> a set-based write throws directly) is <paramref name="sqlState"/>
    /// on the named constraint. Matching the name keeps every other violation a genuine fault.
    /// </summary>
    internal static bool IsViolationOf(Exception ex, string sqlState, string constraintName) =>
        Refusal(ex) is { } pg
        && pg.SqlState == sqlState
        && pg.ConstraintName == constraintName;

    /// <summary>True for any unique index or key: <see cref="WriteTransaction"/> answers none of them, it only starts
    /// the write over.</summary>
    internal static bool IsUniqueViolation(Exception ex) => Refusal(ex)?.SqlState == PostgresErrorCodes.UniqueViolation;

    private static PostgresException? Refusal(Exception ex) => ex as PostgresException ?? ex.InnerException as PostgresException;
}
