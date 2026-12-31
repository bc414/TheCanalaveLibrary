using System.Diagnostics.CodeAnalysis;
using System.Text;
using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Shared AngleSharp helpers for the export writers' DOM walks (WU38c). Input is always sanitized
/// allowlist HTML (13 tags — layer2-services.md §"Export &amp; Import"), so walkers only need to
/// handle that closed set; anything else degrades to its text content.
/// </summary>
public static class ExportDom
{
    /// <summary>
    /// Parses an HTML fragment (chapter body) into its top-level nodes. A list that stands right in a list, as older HTML
    /// files have it, is put where it is shown, in the item before it, and with no item before it its items join the list
    /// around it: whoever goes through a list reads its items alone.
    /// </summary>
    public static INodeList ParseFragment(string html)
    {
        var parser = new HtmlParser();
        var document = parser.ParseDocument("<html><body></body></html>");
        INodeList nodes = parser.ParseFragment(html, document.Body!);
        foreach (IElement list in nodes.QuerySelectorAll("ul > ul, ul > ol, ol > ul, ol > ol").ToList())
        {
            if (list.PreviousElementSibling is { TagName: "LI" } item)
            {
                item.AppendChild(list);
            }
            else
            {
                ServerHtmlSanitizationService.Unwrap(list);
            }
        }
        return nodes;
    }

    /// <summary>
    /// The same HTML with every link's address resolved against <paramref name="siteUrl"/>, as a browser on the
    /// site resolves it: a file opened from disk has no site to resolve <c>/story/1</c> or
    /// <c>//example.com/page</c> against. A mail address, which leads to no page, and one that resolves to
    /// nothing are left as written.
    /// </summary>
    [return: NotNullIfNotNull(nameof(html))]
    public static string? WithSiteLinks(string? html, string siteUrl)
    {
        if (html is null)
        {
            return null;
        }

        var site = new Url(siteUrl);
        INodeList nodes = ParseFragment(html);
        foreach (IElement link in nodes.QuerySelectorAll("a[href]"))
        {
            string href = link.GetAttribute("href")!;
            // Not SafeUri first: the framework makes \\example.com a file share, where the URL standard makes it a site.
            var target = new Url(site, href);
            if (target.Scheme == Uri.UriSchemeMailto)
            {
                continue; // AngleSharp would drop every character outside ASCII from it
            }

            if (!target.IsInvalid)
            {
                link.SetAttribute("href", target.Href);
            }
            // AngleSharp refuses a host such as -name-.example.com, which browsers open.
            else if (SafeUri.TryCreate(href.Replace('\\', '/'), out Uri? uri, relativeTo: new Uri(siteUrl)))
            {
                link.SetAttribute("href", uri.AbsoluteUri);
            }
        }
        return nodes.ToHtml();
    }

    /// <summary>The deepest level that Word and the text editor have, from 0; a list deeper than that, as from an import, is set there too.</summary>
    public const int DeepestLevel = 8;

    /// <summary>
    /// Takes the lists within <paramref name="item"/> out of it: its own line is the text that is left, and theirs come
    /// below it, a level deeper.
    /// </summary>
    public static List<IElement> TakeLists(IElement item)
    {
        List<IElement> lists = item.Children.Where(child => child.TagName is "UL" or "OL").ToList();
        lists.ForEach(list => list.Remove());
        return lists;
    }

    /// <summary>
    /// Text content of an inline subtree with <c>&lt;br&gt;</c> rendered as a newline
    /// (<c>TextContent</c> alone drops line breaks).
    /// </summary>
    public static string InlineText(INode node)
    {
        var sb = new StringBuilder();
        AppendInlineText(sb, node);
        return sb.ToString();
    }

    private static void AppendInlineText(StringBuilder sb, INode node)
    {
        foreach (INode child in node.ChildNodes)
        {
            if (child is IElement { TagName: "BR" })
            {
                sb.Append('\n');
            }
            else if (child.NodeType == NodeType.Text)
            {
                sb.Append(child.TextContent);
            }
            else
            {
                AppendInlineText(sb, child);
            }
        }
    }
}
