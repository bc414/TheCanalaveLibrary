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
