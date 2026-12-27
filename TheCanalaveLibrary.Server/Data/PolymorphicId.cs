namespace TheCanalaveLibrary.Server;

/// <summary>
/// The one step from the <c>bigint</c> id of a polymorphic column (a report's target, a notification's
/// related entity) to the <c>int</c> key of the table it names, so the SQL compares <c>int = int</c> and
/// keeps the key's index.
/// </summary>
public static class PolymorphicId
{
    /// <summary>Null for an id outside the <c>int</c> range: it names no row, where a cast would cut it to
    /// another row's id.</summary>
    public static int? ToIntKey(long id) => id is >= int.MinValue and <= int.MaxValue ? (int)id : null;
}
