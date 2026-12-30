using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// Slim presentation property bag for the viewer's reader-display preferences — deliberately NOT a
/// *Dto: it never crosses the service boundary. The layout-level ReaderDisplayProvider converts the
/// viewer's <see cref="ReaderSettingsDto"/> to this bag once and provides it via CascadingValue, so
/// leaves like RichTextView see only the fields they render — not the behavior settings
/// (CollapseCommentThreads, etc.) they have no business consuming.
/// See canalave-conventions/layer3.5-structure.md "Ambient Viewer Settings via Cascading Slim Bags".
/// </summary>
public class ReaderDisplaySettings
{
    public string FontName { get; set; } = "Georgia";
    public int FontSize { get; set; } = 16;
    public float LineHeight { get; set; } = 1.5f;
    public int TextWidth { get; set; } = 800;
    public bool JustifyText { get; set; } = false;

    /// <summary>
    /// Reader's Content Surface background override (Phase E, 2026-07-10). Consumed by
    /// ContentSurface (the material), not RichTextView (the typography) — the two halves of
    /// reader ownership live in the components that own each concern.
    /// </summary>
    public ReadingBackgroundEnum ReadingBackground { get; set; } = ReadingBackgroundEnum.SiteDefault;

    /// <summary>
    /// The style of a reading page's column, which has <c>px-4</c> at its sides: wide enough for the reader's text width
    /// inside ContentSurface's Reading padding and rails, and never narrower than the site's other pages of this kind,
    /// since a chapter's navigation and the comments stand in it too.
    /// </summary>
    public static string ReadingColumn(ReaderDisplaySettings? display) =>
        $"max-width: max(42rem, {(display ?? new()).TextWidth}px + 7rem + 8px)";
}
