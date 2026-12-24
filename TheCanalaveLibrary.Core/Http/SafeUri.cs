using System.Diagnostics.CodeAnalysis;

namespace TheCanalaveLibrary.Core;

/// <summary>
/// The one call of the framework's parse of an address someone typed: for some that lead nowhere, that parse throws or
/// answers true.
/// </summary>
public static class SafeUri
{
    /// <summary>
    /// Parses an absolute address, or, given <paramref name="relativeTo"/>, one that may be relative to it.
    /// It accepts any scheme, so a caller that needs http or https checks that itself.
    /// </summary>
    public static bool TryCreate(string? text, [NotNullWhen(true)] out Uri? uri, Uri? relativeTo = null)
    {
        try
        {
            // The framework takes https:// followed by an invisible character, and gives a host name that is empty
            // (U+202E) or the character itself (U+2066). Four of those count as letters, the Hangul fillers named
            // here. An address that needs no host, such as mailto:, has another type.
            if ((relativeTo is null
                    ? Uri.TryCreate(text, UriKind.Absolute, out uri)
                    : Uri.TryCreate(relativeTo, text, out uri))
                && (uri.HostNameType != UriHostNameType.Dns
                    || uri.Host.Any(c => char.IsLetterOrDigit(c) && c is not ('\u115F' or '\u1160' or '\u3164' or '\uFFA0'))))
            {
                return true;
            }
        }
        catch (IndexOutOfRangeException)
        {
            // sanctioned-silent: thrown for a \\, // or file:// address whose host is only a text-direction
            // mark (U+202E). It leads nowhere, so the answer is the one any other bad address gets.
        }

        uri = null;
        return false;
    }
}
