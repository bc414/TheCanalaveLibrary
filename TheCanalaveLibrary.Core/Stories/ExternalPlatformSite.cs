namespace TheCanalaveLibrary.Core;

/// <summary>
/// The one rule of what is on an outside platform's site, for the saves' checks and for the platform the story form
/// picks for a pasted address.
/// </summary>
public static class ExternalPlatformSite
{
    /// <summary>Whether an address is on a platform's site: on its domain, or on a name under it, such as <c>www.</c> or
    /// <c>forums.</c>, never on one that only holds it.</summary>
    public static bool Contains(string domain, Uri address)
    {
        try
        {
            // IdnHost is the name a browser opens: Host keeps an invisible character copied along with it.
            return $".{address.IdnHost}".EndsWith($".{domain}", StringComparison.OrdinalIgnoreCase);
        }
        catch (UriFormatException)
        {
            // sanctioned-silent: thrown for a name that no site can have, so it is on none.
            return false;
        }
    }
}
