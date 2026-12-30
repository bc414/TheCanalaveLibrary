namespace TheCanalaveLibrary.Core;

/// <summary>
/// The one rule of which site an address is on, for the saves' checks, for the platform the story form picks for a
/// pasted address and for the name a story's link is shown under.
/// </summary>
public static class ExternalPlatformSite
{
    /// <summary>Whether an address is on a platform's site: on its domain, or on a name under it, such as <c>www.</c> or
    /// <c>forums.</c>, never on one that only holds it.</summary>
    public static bool Contains(string domain, Uri address) =>
        $".{HostOf(address)}".EndsWith($".{domain}", StringComparison.OrdinalIgnoreCase);

    /// <summary>The name a story's link is shown under: its platform's, or, for "Other", which has no domain, that of the
    /// site its address leads to.</summary>
    public static string LinkName(string platformName, string? domain, string address) =>
        domain is null && SafeUri.TryCreate(address, out Uri? uri) && HostOf(uri) is { } host ? host : platformName;

    private static string? HostOf(Uri address)
    {
        try
        {
            // IdnHost is the name a browser opens: Host keeps an invisible character copied along with it.
            return address.IdnHost;
        }
        catch (UriFormatException)
        {
            // sanctioned-silent: thrown for a name that no site can have, so it is on none.
            return null;
        }
    }
}
