using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Ganss.Xss;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Configured <see cref="HtmlSanitizer"/> allow-list — the mirror of <c>EditorView</c>'s toolbar
/// (<c>SharedUI/RichText/EditorView.razor</c>; see canalave-conventions/layer2-services.md "The
/// allow-list is the inverse of the toolbar"). All configuration happens once here, at construction;
/// <see cref="HtmlSanitizer"/>.Sanitize is thread-safe thereafter provided properties aren't mutated
/// concurrently, so this is registered <c>AddSingleton</c> in Program.cs.
/// </summary>
public partial class ServerHtmlSanitizationService : IHtmlSanitizationService
{
    /// <summary>What an element the allow-list does not have is kept as, in a text that is saved as in one that is imported.</summary>
    internal static readonly Dictionary<string, string> KeptAs = new()
    {
        ["B"] = "strong", ["I"] = "em", ["INS"] = "u", ["STRIKE"] = "s", ["DEL"] = "s",
        ["H1"] = "h2", ["H4"] = "h3", ["H5"] = "h3", ["H6"] = "h3"
    };

    /// <summary>
    /// The elements that go with all that is in them, which is no text of the page: a browser never shows it, or only
    /// where it cannot show the element itself. An SVG's tag names are in lower case.
    /// </summary>
    internal static readonly HashSet<string> NoTextTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "SCRIPT", "STYLE", "HEAD", "TITLE", "META", "LINK", "IFRAME", "OBJECT", "EMBED", "SVG", "NOSCRIPT",
        "NOFRAMES", "NOEMBED", "VIDEO", "AUDIO", "CANVAS", "DATALIST"
    };

    /// <summary>The elements that a browser puts on lines of their own, and a table's parts.</summary>
    internal static readonly HashSet<string> BlockLevelTags =
        ["P", "DIV", "SECTION", "ARTICLE", "ASIDE", "FIGURE", "FIGCAPTION", "MAIN", "HEADER", "FOOTER", "NAV", "HGROUP", "SEARCH",
         "ADDRESS", "CENTER", "DETAILS", "SUMMARY", "DIALOG", "FORM", "FIELDSET", "LEGEND",
         "BLOCKQUOTE", "UL", "OL", "LI", "MENU", "DIR", "DL", "DT", "DD",
         "H1", "H2", "H3", "H4", "H5", "H6", "HR", "PRE", "LISTING", "XMP", "PLAINTEXT",
         "TABLE", "CAPTION", "THEAD", "TBODY", "TFOOT", "TR", "TH", "TD"];

    private readonly HtmlSanitizer _sanitizer;

    public ServerHtmlSanitizationService()
    {
        _sanitizer = new HtmlSanitizer();

        // Exactly what EditorView's toolbar (desktop set) can produce — extend both together.
        _sanitizer.AllowedTags.Clear();
        _sanitizer.AllowedTags.UnionWith(
        [
            "p", "br", "strong", "em", "u", "s", "h2", "h3", "blockquote", "ul", "ol", "li", "a"
        ]);

        _sanitizer.AllowedAttributes.Clear();
        _sanitizer.AllowedAttributes.Add("href");
        // Quill 2 writes every list as <ol> and marks bullet items with data-list="bullet"; it is let
        // through only so PostProcessDom can turn those runs into <ul>, and is then removed.
        _sanitizer.AllowedAttributes.Add("data-list");

        _sanitizer.AllowedSchemes.Clear();
        _sanitizer.AllowedSchemes.UnionWith(["http", "https", "mailto"]);

        _sanitizer.AllowedCssProperties.Clear();
        _sanitizer.AllowedClasses.Clear();

        _sanitizer.RemovingTag += (_, args) => args.Cancel = KeepContent(args.Tag);
        _sanitizer.PostProcessDom += (_, args) =>
        {
            foreach (IElement anchor in args.Document.QuerySelectorAll("a").ToList())
            {
                // Any other address was written for another page or file, and the browser would look for it on this site.
                if (anchor.GetAttribute("href") is { } href && (NamesItsSite(href) || href.StartsWith('/')))
                {
                    // Quill's link button only ever sets href — rel/target are normalized here rather than
                    // trusted from client-supplied markup.
                    anchor.SetAttribute("target", "_blank");
                    anchor.SetAttribute("rel", "noopener noreferrer");
                }
                else
                {
                    anchor.Replace(anchor.ChildNodes.ToArray());
                }
            }
            foreach (IElement list in args.Document.QuerySelectorAll("ol, ul").ToList())
                SplitListByItemKind(list);
            foreach (IElement item in args.Document.QuerySelectorAll("[data-list]").ToList())
                item.RemoveAttribute("data-list");
        };
    }

    /// <summary>
    /// Puts what is in <paramref name="element"/>, which the allow-list does not have, in its place, so that a save takes
    /// a look off and never words: a block's as a paragraph, such as a line of code or a table's row. The sanitizer calls
    /// it before it looks at what is inside and at any attribute. False where the element is to go with its content.
    /// </summary>
    private static bool KeepContent(IElement element)
    {
        // SVG and MathML go whole: a browser reads the same tags otherwise once they are outside them.
        if (NoTextTags.Contains(element.TagName) || element.NamespaceUri != NamespaceNames.HtmlUri)
            return false;

        // Quill's mark where a style was pressed before anything was typed.
        if (element.ClassName == "ql-cursor")
            element.TextContent = element.TextContent.Replace("\uFEFF", "");
        if (element.TagName == "TR")
            JoinCells(element);

        bool isParagraph = BlockLevelTags.Contains(element.TagName) && element.HasChildNodes && !HoldsBlock(element)
                           && element.ParentElement is not { LocalName: "p" or "h2" or "h3" };
        if ((KeptAs.GetValueOrDefault(element.TagName) ?? (isParagraph ? "p" : null)) is { } keptAs)
        {
            IElement kept = element.Owner!.CreateElement(keptAs);
            foreach (INode node in element.ChildNodes.ToArray())
                kept.AppendChild(node);
            element.Replace(kept);
        }
        else
        {
            Unwrap(element);
        }
        return true;
    }

    /// <summary>
    /// Whether <paramref name="element"/> holds a block, so that a paragraph around it would add empty ones: one that is
    /// its child, or, deeper inside a font or a link, one around its first word and one around its last. A first or
    /// last word outside those keeps the paragraph, without which it runs together with the line beside it.
    /// </summary>
    internal static bool HoldsBlock(IElement element)
    {
        if (element.Children.Any(child => BlockLevelTags.Contains(child.TagName)))
            return true;

        List<IText> words = element.Descendants<IText>().Where(text => !string.IsNullOrWhiteSpace(text.Data)).ToList();
        bool IsInBlock(IText text) => text.Ancestors<IElement>().TakeWhile(ancestor => ancestor != element)
            .Any(ancestor => BlockLevelTags.Contains(ancestor.TagName));
        return words.Count > 0 && IsInBlock(words[0]) && IsInBlock(words[^1]);
    }

    /// <summary>
    /// Moves one node at a time: AngleSharp goes through the whole document for each call that is given several, which
    /// took a minute and a half for a table of 5000 rows.
    /// </summary>
    private static void Unwrap(IElement element)
    {
        foreach (INode node in element.ChildNodes.ToArray())
            element.Parent?.InsertBefore(node, element);
        element.Remove();
    }

    /// <summary>Makes one line of the cells of <paramref name="row"/> that hold text, unless one holds paragraphs of its own.</summary>
    private static void JoinCells(IElement row)
    {
        List<IElement> cells = row.Children.ToList();
        if (cells.Any(HoldsBlock))
            return;

        List<IElement> filled = cells.Where(cell => !string.IsNullOrWhiteSpace(cell.TextContent)).ToList();
        foreach (IElement cell in filled.Skip(1))
            row.InsertBefore(row.Owner!.CreateTextNode(" · "), cell);
        foreach (IElement cell in cells.Except(filled))
            cell.Remove();
        filled.ForEach(Unwrap);
    }

    /// <summary>
    /// Whether a link to <paramref name="href"/> leads to the same place from every page, a browser taking a backslash
    /// for a slash. <c>https:page.html</c> does not: on an https site it is read as a page of that site.
    /// </summary>
    public static bool NamesItsSite(string href) => SiteAddress().IsMatch(href);

    [GeneratedRegex(@"^\s*((https?:)?[/\\]{2}|mailto:)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SiteAddress();

    /// <summary>
    /// Replaces <paramref name="list"/> with one list per run of items of the same kind, each item's
    /// kind being its <c>data-list</c> (<c>bullet</c> → <c>ul</c>, <c>ordered</c> → <c>ol</c>) or else
    /// the list's own tag, so Quill's bullets come out as <c>ul</c> and a bulleted run beside a
    /// numbered one stays two lists.
    /// </summary>
    private static void SplitListByItemKind(IElement list)
    {
        string KindOf(IElement item) => item.GetAttribute("data-list") switch
        {
            "bullet" => "ul",
            "ordered" => "ol",
            _ => list.LocalName,
        };

        List<INode> children = list.ChildNodes.ToList();
        List<string> kinds = children.OfType<IElement>().Select(KindOf).ToList();
        if (kinds.All(kind => kind == list.LocalName))
            return;

        IElement? current = null;
        foreach (INode child in children)
        {
            // Text (whitespace) joins the run it sits in, or the first item's run when it comes before it.
            string kind = child is IElement item ? KindOf(item) : current?.LocalName ?? kinds[0];
            if (current is null || current.LocalName != kind)
            {
                current = list.Owner!.CreateElement(kind);
                list.Parent!.InsertBefore(current, list);
            }
            current.AppendChild(child);
        }
        list.Remove();
    }

    public string Sanitize(string? html) =>
        string.IsNullOrWhiteSpace(html) ? string.Empty : _sanitizer.Sanitize(html);
}
