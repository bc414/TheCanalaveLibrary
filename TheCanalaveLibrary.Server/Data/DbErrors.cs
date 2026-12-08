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
        (ex as PostgresException ?? ex.InnerException as PostgresException) is { } pg
        && pg.SqlState == sqlState
        && pg.ConstraintName == constraintName;
}
