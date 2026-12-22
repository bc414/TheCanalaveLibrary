using System.Net;
using System.Text.RegularExpressions;

namespace TheCanalaveLibrary.Core;

/// <summary>
/// Text-cleaning for social meta descriptions (<c>og:description</c> / <c>meta name="description"</c>):
/// <see cref="Clean"/> for a field that holds sanitized HTML, which an <c>EditorView</c> wrote (e.g.
/// <see cref="StoryDetailsDTO.LongDescription"/>, <see cref="BlogPostDto.Content"/>), and
/// <see cref="FromPlainText"/> for one typed in a plain text box (e.g.
/// <see cref="StoryListingDto.ShortDescription"/>), whose signs are the author's own and no markup. Kept
/// standalone in Core (no DI) so callers compose it directly and it stays Unit-testable in isolation.
/// </summary>
public static class SocialDescriptionHelper
{
    public const int DefaultMaxLength = 200;

    private static readonly Regex TagPattern = new("<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex WhitespacePattern = new(@"\s+", RegexOptions.Compiled);

    /// <summary>
    /// The text of <paramref name="html"/>, its tags stripped and its entities decoded, shortened as
    /// <see cref="FromPlainText"/> does. Returns <c>null</c> for null/whitespace-only/tags-only input, so
    /// callers can chain a fallback with <c>??</c>.
    /// </summary>
    public static string? Clean(string? html, int maxLength = DefaultMaxLength) =>
        html is null ? null : FromPlainText(WebUtility.HtmlDecode(TagPattern.Replace(html, " ")), maxLength);

    /// <summary>
    /// <paramref name="text"/> with its whitespace collapsed, truncated to <paramref name="maxLength"/>
    /// characters at a word boundary (an ellipsis is appended when truncated). Returns <c>null</c> for
    /// null/whitespace-only input.
    /// </summary>
    public static string? FromPlainText(string? text, int maxLength = DefaultMaxLength)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string collapsed = WhitespacePattern.Replace(text, " ").Trim();

        if (collapsed.Length <= maxLength)
        {
            return collapsed;
        }

        // Truncate at the last word boundary within maxLength so a word is never cut mid-way.
        int cut = collapsed.LastIndexOf(' ', maxLength - 1);
        string truncated = cut > 0 ? collapsed[..cut] : collapsed[..maxLength];
        return truncated.TrimEnd() + "…";
    }
}
