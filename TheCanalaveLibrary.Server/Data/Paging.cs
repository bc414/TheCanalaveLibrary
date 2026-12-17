using System.Linq.Expressions;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// The one paging step for a read whose page or row count a caller supplies. Every offset-paged
/// read pages through <see cref="Page{T, TKey}"/> and every read sized by its caller (a random draw,
/// a result cap, a day count) takes its count through <see cref="Size"/>, so no number a request
/// sends gives Postgres a negative OFFSET or LIMIT or has one request load a whole table.
/// </summary>
public static class Paging
{
    /// <summary>The most rows one page or one caller-sized read returns; no page of the site asks for
    /// more.</summary>
    public const int MaxSize = 100;

    /// <summary>A caller's row count, clamped to 0..<see cref="MaxSize"/>.</summary>
    public static int Size(int size) => Math.Clamp(size, 0, MaxSize);

    /// <summary>
    /// One page of <paramref name="ordered"/>: a page below 1 is page 1, the size goes through
    /// <see cref="Size"/>, and an offset past <see cref="int.MaxValue"/> stops there. The order ends in
    /// <paramref name="uniqueKey"/>, so rows tied on every sort key keep one order from page to page
    /// and none is skipped or shown twice.
    /// </summary>
    public static IQueryable<T> Page<T, TKey>(
        this IOrderedQueryable<T> ordered, Expression<Func<T, TKey>> uniqueKey, int page, int pageSize)
    {
        int size = Size(pageSize);
        long skip = (Math.Max(page, 1) - 1L) * size;
        return ordered.ThenBy(uniqueKey).Skip((int)Math.Min(skip, int.MaxValue)).Take(size);
    }
}
