using System.Diagnostics.CodeAnalysis;

namespace TheCanalaveLibrary.Core;

/// <summary>
/// The one parse of an address someone typed: the framework's own throws for some, where it should answer false.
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
            return relativeTo is null
                ? Uri.TryCreate(text, UriKind.Absolute, out uri)
                : Uri.TryCreate(relativeTo, text, out uri);
        }
        catch (IndexOutOfRangeException)
        {
            // sanctioned-silent: thrown for a \\, // or file:// address whose host is only a text-direction
            // mark (U+202E). It leads nowhere, so the answer is the one any other bad address gets.
            uri = null;
            return false;
        }
    }
}
