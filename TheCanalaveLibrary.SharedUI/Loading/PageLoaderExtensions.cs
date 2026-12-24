namespace TheCanalaveLibrary.SharedUI;

/// <summary>What a section of a page takes from its <see cref="PageLoader"/>, which speaks of the whole page.</summary>
public static class PageLoaderExtensions
{
    /// <summary><see cref="PageLoader.OutOfDate"/> with the <paramref name="section"/> named in the page's place, verb
    /// included, as in "the links shown here are". Empty while nothing is out of date.</summary>
    public static IReadOnlyList<string> OutOfDateAs(this PageLoader loader, string section) =>
        [.. (loader.OutOfDate ?? []).Select(message => message
            .Replace("What this page shows is", char.ToUpperInvariant(section[0]) + section[1..])
            .Replace("what this page shows is", section))];
}
