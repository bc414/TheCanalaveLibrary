using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace TheCanalaveLibrary.Core;

/// <summary>
/// The one test for "this plain text holds nothing", as <see cref="RichTextContent"/> is for a rich one, which asks this
/// once its tags are out. <c>string.IsNullOrWhiteSpace</c> is not that test: it takes a zero-width space or a direction
/// mark for text, so a group was stored with a name nobody could see.
/// </summary>
public static class PlainTextContent
{
    /// <summary>True when <paramref name="text"/> is null or holds only characters that show nothing.</summary>
    public static bool IsBlank([NotNullWhen(false)] string? text) => text is null || text.EnumerateRunes().All(ShowsNothing);

    /// <summary>For an optional text: <paramref name="text"/>, or null when it <see cref="IsBlank"/>.</summary>
    public static string? NullIfBlank(string? text) => IsBlank(text) ? null : text;

    /// <summary>White space, a control character, one of those Unicode has a font leave undrawn
    /// (<c>Default_Ignorable_Code_Point</c>, which .NET has no test for), or the blank Braille pattern, U+2800.</summary>
    private static bool ShowsNothing(Rune c) => Rune.IsWhiteSpace(c) || Rune.IsControl(c) || c.Value is
        0x00AD or 0x034F or 0x061C or 0x115F or 0x1160 or 0x17B4 or 0x17B5 or (>= 0x180B and <= 0x180F)
        or (>= 0x200B and <= 0x200F) or (>= 0x202A and <= 0x202E) or (>= 0x2060 and <= 0x206F) or 0x2800 or 0x3164
        or (>= 0xFE00 and <= 0xFE0F) or 0xFEFF or 0xFFA0 or (>= 0xFFF0 and <= 0xFFF8)
        or (>= 0x1BCA0 and <= 0x1BCA3) or (>= 0x1D173 and <= 0x1D17A) or (>= 0xE0000 and <= 0xE0FFF);
}
