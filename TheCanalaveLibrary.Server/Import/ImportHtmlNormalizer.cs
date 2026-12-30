using System.Net;
using System.Text;
using AngleSharp.Dom;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Rewrites reader output toward the 13-tag sanitizer allowlist BEFORE sanitization (WU38d).
/// Two-stage rationale: the sanitizer keeps the words of what it does not allow too, but says nothing of what it
/// takes, and <see cref="ChapterSplitter"/> needs the headings and paragraphs before it runs. This normalizer maps
/// known equivalents (<see cref="ServerHtmlSanitizationService.KeptAs"/>, containers unwrapped, tables flattened) and
/// counts what's genuinely lost (images, links), so the sanitizer's final pass — still always run, the
/// trust boundary — has almost nothing left to remove. <c>&lt;hr&gt;</c> survives normalization
/// deliberately: it's the page-break split marker (mode 4); per-segment sanitization strips it.
/// </summary>
public static class ImportHtmlNormalizer
{
    public sealed record Result(string Html, IReadOnlyList<ImportWarning> Warnings);

    private static readonly HashSet<string> PassThroughTags =
        ["P", "BLOCKQUOTE", "UL", "OL", "LI", "H2", "H3", "STRONG", "EM", "U", "S"];

    public static Result Normalize(string rawHtml)
    {
        var counters = new Counters();
        var sb = new StringBuilder(rawHtml.Length);
        foreach (INode node in ExportDom.ParseFragment(rawHtml))
        {
            EmitNode(sb, node, counters);
        }

        var warnings = new List<ImportWarning>();
        if (counters.ImagesDropped > 0)
        {
            warnings.Add(new ImportWarning(ImportWarningKind.ImagesDropped,
                $"{counters.ImagesDropped} image{(counters.ImagesDropped == 1 ? "" : "s")} dropped — chapters don't support embedded images."));
        }
        if (counters.LinksDropped > 0)
        {
            warnings.Add(new ImportWarning(ImportWarningKind.LinksDropped,
                $"{counters.LinksDropped} link{(counters.LinksDropped == 1 ? "" : "s")} left out, with the text kept — only links to a full web or email address are imported."));
        }
        if (counters.DeepHeadingsDemoted > 0)
        {
            warnings.Add(new ImportWarning(ImportWarningKind.UnsupportedFormatting,
                "Headings deeper than two levels were flattened to the smallest supported heading."));
        }
        if (counters.TablesFlattened > 0)
        {
            warnings.Add(new ImportWarning(ImportWarningKind.UnsupportedFormatting,
                $"{counters.TablesFlattened} table{(counters.TablesFlattened == 1 ? "" : "s")} flattened to plain paragraphs — chapters don't support tables."));
        }

        return new Result(sb.ToString(), warnings);
    }

    private sealed class Counters
    {
        public int ImagesDropped;
        public int LinksDropped;
        public int DeepHeadingsDemoted;
        public int TablesFlattened;
    }

    private static void EmitNode(StringBuilder sb, INode node, Counters counters)
    {
        if (node.NodeType == NodeType.Text)
        {
            sb.Append(WebUtility.HtmlEncode(node.TextContent));
            return;
        }

        if (node is not IElement element)
        {
            return; // comments, processing instructions — dropped
        }

        string tag = element.TagName;

        if (ServerHtmlSanitizationService.NoTextTags.Contains(tag))
        {
            return;
        }

        if (ServerHtmlSanitizationService.KeptAs.TryGetValue(tag, out string? keptAs))
        {
            if (keptAs == "h3")
            {
                counters.DeepHeadingsDemoted++;
            }
            EmitWrapped(sb, keptAs, element, counters);
            return;
        }

        switch (tag)
        {
            case "BR":
                sb.Append("<br>");
                return;
            case "HR":
                sb.Append("<hr>"); // split marker — kept through normalization, stripped per-segment
                return;
            case "IMG":
                counters.ImagesDropped++;
                return;
            case "A" when element.GetAttribute("href") is { } href:
                if (!ServerHtmlSanitizationService.NamesItsSite(href))
                {
                    counters.LinksDropped++;
                    break; // unwrapped below, as an <a> without an address is
                }
                sb.Append($"<a href=\"{WebUtility.HtmlEncode(href)}\">");
                EmitChildren(sb, element, counters);
                sb.Append("</a>");
                return;
            case "TABLE":
            {
                counters.TablesFlattened++;
                foreach (IElement caption in element.Children.Where(c => c.TagName == "CAPTION"))
                {
                    EmitNode(sb, caption, counters);
                }
                foreach (IElement row in element.QuerySelectorAll("tr"))
                {
                    string rowText = string.Join(" · ", row.Children
                        .Where(c => c.TagName is "TD" or "TH")
                        .Select(c => c.TextContent.Trim())
                        .Where(t => t.Length > 0));
                    if (rowText.Length > 0)
                    {
                        sb.Append("<p>").Append(WebUtility.HtmlEncode(rowText)).Append("</p>");
                    }
                }
                return;
            }
            case "PRE":
                // No code blocks in the allowlist — keep the text as a paragraph.
                sb.Append("<p>").Append(WebUtility.HtmlEncode(element.TextContent.Trim())).Append("</p>");
                return;
        }

        if (PassThroughTags.Contains(tag))
        {
            string lower = tag.ToLowerInvariant();
            sb.Append('<').Append(lower).Append('>');
            EmitChildren(sb, element, counters);
            sb.Append("</").Append(lower).Append('>');
            return;
        }

        // Container blocks (div/section/…): unwrap when they hold a block or are all of a heading; otherwise
        // the content is inline-only — wrap it in a paragraph so text doesn't float bare.
        if (ServerHtmlSanitizationService.BlockLevelTags.Contains(tag))
        {
            if (ServerHtmlSanitizationService.HoldsBlock(element) || IsWholeHeading(element))
            {
                EmitChildren(sb, element, counters);
            }
            else
            {
                var inner = new StringBuilder(); // read without text too: a picture in it is counted
                EmitChildren(inner, element, counters);
                if (element.TextContent.Trim().Length > 0)
                {
                    sb.Append("<p>").Append(inner).Append("</p>");
                }
            }
            return;
        }

        // Unknown inline (span/font/…): unwrap, keep children.
        EmitChildren(sb, element, counters);
    }

    /// <summary>
    /// Whether <paramref name="block"/> holds all the words of the heading it is in. A block with words beside it in
    /// the heading stays a paragraph, or the two lines would run together.
    /// </summary>
    private static bool IsWholeHeading(IElement block) =>
        block.Closest("h1, h2, h3, h4, h5, h6") is { } heading && heading.TextContent.Trim() == block.TextContent.Trim();

    private static void EmitWrapped(StringBuilder sb, string tag, IElement element, Counters counters)
    {
        sb.Append('<').Append(tag).Append('>');
        EmitChildren(sb, element, counters);
        sb.Append("</").Append(tag).Append('>');
    }

    private static void EmitChildren(StringBuilder sb, IElement element, Counters counters)
    {
        foreach (INode child in element.ChildNodes)
        {
            EmitNode(sb, child, counters);
        }
    }
}
