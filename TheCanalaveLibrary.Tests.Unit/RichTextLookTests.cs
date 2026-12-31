using System.Text.RegularExpressions;
using FluentAssertions;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// Tailwind's preflight takes the browser's own look from headings, quotes, links and more, and the space from every block,
/// so each of them that the save lets through reads as plain text until <c>app.css</c> gives it one under <c>.rich-text</c>.
/// Lists alone had theirs, given by <c>RichTextView</c> itself, and nobody saw that a word of a chapter was a link
/// (2026-12-24). The scan reads text: it finds that there is a rule, not what it looks like.
/// Tier: Unit.
/// </summary>
public class RichTextLookTests
{
    private static readonly string[] Reset = ["h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "a", "pre", "code", "hr", "dl", "small", "sub", "sup"];
    private static readonly string[] Blocks = ["p", "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "ol", "ul", "pre", "hr", "dl"];

    private static readonly string Css =
        File.ReadAllText(Path.Combine(BareTransactionTests.RepoRoot(), "TheCanalaveLibrary.Server", "Styles", "app.css"));

    private static string[] KeptOf(string[] tags)
    {
        ServerHtmlSanitizationService save = new();
        return [.. tags.Where(tag => save.Sanitize($"<{tag} href=\"https://example.com\">x</{tag}>").Contains($"<{tag}"))];
    }

    [Fact]
    public void WhatTheSaveLetsThroughHasALook()
    {
        string rules = Regex.Match(Css, @"(?s)\n\.rich-text \{.*?\n\}").Value;

        KeptOf(Reset).Should().Contain(["h2", "h3", "blockquote", "a"])
            .And.OnlyContain(tag => rules.Contains($"& {tag} {{"), "any other is shown as the text around it");
    }

    [Fact]
    public void EveryBlockTheSaveLetsThroughHasASpaceBeforeIt()
    {
        string[] spaced = Regex.Match(Css, @"\n:is\(\.rich-text, [^{]*\{\s*& :is\(([^)]*)\)[^{]*\{\s*margin-top: ").Groups[1].Value.Split(", ");

        KeptOf(Blocks).Should().Contain(["p", "h2", "h3", "blockquote", "ol", "ul"])
            .And.OnlyContain(tag => spaced.Contains(tag), "any other runs on from the block before it");
    }

    // In the text editor the two are one list.
    [Theory]
    [InlineData("bullet", "ordered")]
    [InlineData("ordered", "bullet")]
    public void ListsThatReadersGetApartHaveTheirSpaceInTheEditor(string above, string below)
    {
        Regex.Match(Css, @"(?s)\n\.ql-container\.ql-snow \.ql-editor \{.*?\}([^{}]*)\{\s*margin-top: ").Groups[1].Value
            .Should().Contain($"[data-list={above}]:not([class*=ql-indent]) + [data-list={below}]:not([class*=ql-indent])");
    }

    // The first kept a bulleted list as a numbered one, and none of its levels.
    [Fact]
    public void NoScriptTakesTheTextAsQuillHoldsIt()
    {
        Directory.EnumerateFiles(Path.Combine(BareTransactionTests.RepoRoot(), "TheCanalaveLibrary.SharedUI", "wwwroot", "js"), "*.js")
            .Where(script => Regex.IsMatch(File.ReadAllText(script), @"root\.innerHTML|getSemanticHTML\("))
            .Should().BeEmpty("canalaveEditor.htmlOf gives the lists as readers get them");
    }
}
