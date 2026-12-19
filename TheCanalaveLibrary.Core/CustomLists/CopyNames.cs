namespace TheCanalaveLibrary.Core;

/// <summary>The naming rule shared by a cloned custom list and a copied saved tag selection.</summary>
public static class CopyNames
{
    /// <summary>
    /// Produces a name for a copy: the first of "{source} (copy)", "(copy 2)", "(copy 3)", … not in
    /// <paramref name="existing"/>, the source cut so each candidate fits <paramref name="maxLength"/>
    /// before it is checked, never between a surrogate pair, so the name returned is the one
    /// checked. Pure — the caller supplies
    /// the user's full current-name set, built with <see cref="StringComparer.OrdinalIgnoreCase"/>
    /// to match the case-insensitive duplicate-name rule.
    /// </summary>
    public static string Disambiguate(string source, HashSet<string> existing, int maxLength)
    {
        for (int n = 1; ; n++)
        {
            string suffix = n == 1 ? " (copy)" : $" (copy {n})";
            int cut = Math.Min(source.Length, maxLength - suffix.Length);
            // A lone high surrogate cannot be encoded to UTF-8, so the save would throw.
            if (cut > 0 && char.IsHighSurrogate(source[cut - 1]))
                cut--;
            string candidate = source[..cut] + suffix;
            if (!existing.Contains(candidate))
                return candidate;
        }
    }
}
