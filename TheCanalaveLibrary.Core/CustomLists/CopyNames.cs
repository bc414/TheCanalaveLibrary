namespace TheCanalaveLibrary.Core;

/// <summary>The naming rule shared by a cloned custom list and a copied saved tag selection.</summary>
public static class CopyNames
{
    /// <summary>
    /// Produces a name for a copy: the first of "{source} (copy)", "(copy 2)", "(copy 3)", … not in
    /// <paramref name="existing"/>, cut to <paramref name="maxLength"/>. Pure — the caller supplies
    /// the user's full current-name set, built with <see cref="StringComparer.OrdinalIgnoreCase"/>
    /// to match the case-insensitive duplicate-name rule.
    /// </summary>
    public static string Disambiguate(string source, HashSet<string> existing, int maxLength)
    {
        string candidate = $"{source} (copy)";
        for (int suffix = 2; existing.Contains(candidate); suffix++)
            candidate = $"{source} (copy {suffix})";
        return candidate.Length > maxLength ? candidate[..maxLength] : candidate;
    }
}
