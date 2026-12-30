using AngleSharp.Html.Parser;
using FluentAssertions;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// Unit tests for <see cref="ServerHtmlSanitizationService"/> — the XSS allow-list that mirrors
/// <c>EditorView</c>'s toolbar (WU5/WU6). Verified WU6 by only a throwaway dev-diagnostics endpoint
/// that was removed; these tests are the standing regression net for the allow-list (see
/// <c>canalave-conventions/testing.md</c> §"The test tiers").
///
/// The service has no dependencies (constructed directly — no host, no DB) and is registered
/// Singleton in production, so <c>new ServerHtmlSanitizationService()</c> is the correct test setup.
/// </summary>
public class HtmlSanitizationServiceTests
{
    private readonly ServerHtmlSanitizationService _sut = new();

    // ── null / empty guard ──────────────────────────────────────────────────────

    [Fact]
    public void Sanitize_OfNull_ReturnsEmptyString()
    {
        _sut.Sanitize(null).Should().Be(string.Empty);
    }

    [Fact]
    public void Sanitize_OfEmptyString_ReturnsEmptyString()
    {
        _sut.Sanitize(string.Empty).Should().Be(string.Empty);
    }

    [Fact]
    public void Sanitize_OfWhitespaceOnly_ReturnsEmptyString()
    {
        _sut.Sanitize("   ").Should().Be(string.Empty);
    }

    // ── XSS / dangerous tags stripped ──────────────────────────────────────────

    [Fact]
    public void Sanitize_ScriptTag_IsStrippedCompletely()
    {
        // This is the WU6 behavior that was verified by a removed throwaway endpoint.
        var input = "<p>Hello</p><script>alert('xss')</script>";
        var result = _sut.Sanitize(input);
        result.Should().NotContain("<script");
        result.Should().NotContain("alert(");
        result.Should().Contain("<p>Hello</p>");
    }

    [Theory]
    [InlineData("<iframe src='evil'></iframe>")]
    [InlineData("<object data='evil'></object>")]
    [InlineData("<form action='evil'></form>")]
    [InlineData("<input type='hidden' value='evil'>")]
    [InlineData("<style>body{display:none}</style>")]
    public void Sanitize_DisallowedTag_IsStripped(string disallowedHtml)
    {
        var result = _sut.Sanitize(disallowedHtml);
        result.Should().NotMatchRegex(@"<iframe|<object|<form|<input|<style", "disallowed tags must not survive sanitization");
    }

    // ── allowed tags survive ────────────────────────────────────────────────────

    [Theory]
    [InlineData("<p>paragraph</p>")]
    [InlineData("<strong>bold</strong>")]
    [InlineData("<em>italic</em>")]
    [InlineData("<u>underline</u>")]
    [InlineData("<s>strikethrough</s>")]
    [InlineData("<h2>Heading two</h2>")]
    [InlineData("<h3>Heading three</h3>")]
    [InlineData("<blockquote>quote</blockquote>")]
    [InlineData("<ul><li>item</li></ul>")]
    [InlineData("<ol><li>item</li></ol>")]
    [InlineData("<br>")]
    public void Sanitize_AllowedTag_Survives(string allowedHtml)
    {
        // Extract the tag name for the assertion
        var tagMatch = System.Text.RegularExpressions.Regex.Match(allowedHtml, @"<(\w+)");
        tagMatch.Success.Should().BeTrue();
        var tagName = tagMatch.Groups[1].Value;

        var result = _sut.Sanitize(allowedHtml);
        result.Should().Contain($"<{tagName}", $"<{tagName}> is in the EditorView allow-list and must survive sanitization");
    }

    // ── what the site does not keep loses its look, not its words ────────────────

    /// <summary>What Quill makes of formatting pasted from another page, of which its toolbar offers none.</summary>
    [Theory]
    [InlineData("<p>a <span style=\"color: red;\">b</span> <span style=\"background-color: red;\">c</span> <span class=\"ql-font-monospace\">d</span> <span class=\"ql-size-huge\">e</span></p>",
        "<p>a b c d e</p>")]
    [InlineData("<p>x<sub>2</sub> y<sup>3</sup> <code>z = 1 &lt; 2</code></p>", "<p>x2 y3 z = 1 &lt; 2</p>")]
    [InlineData("<p><span style=\"color: red;\"><strong onclick=\"x()\">a</strong> <a href=\"https://example.com/\">b</a></span></p>",
        "<p><strong>a</strong> <a href=\"https://example.com/\" target=\"_blank\" rel=\"noopener noreferrer\">b</a></p>")]
    [InlineData("<h1 class=\"ql-align-center\">a <em>b</em></h1><h2>c</h2><h3>d</h3><h4>e</h4><h5>f</h5><h6>g</h6>",
        "<h2>a <em>b</em></h2><h2>c</h2><h3>d</h3><h3>e</h3><h3>f</h3><h3>g</h3>")]
    [InlineData("<p>a</p><div class=\"ql-code-block-container\" spellcheck=\"false\"><div class=\"ql-code-block\" data-language=\"plain\">b</div>" +
                "<div class=\"ql-code-block\" data-language=\"plain\"><br></div><div class=\"ql-code-block\" data-language=\"plain\">c</div></div><p>d</p>",
        "<p>a</p><p>b</p><p><br></p><p>c</p><p>d</p>")]
    [InlineData("<p>a</p><table><tbody><tr><td data-row=\"1\">b</td><td data-row=\"1\"><br></td><td data-row=\"1\"><strong>c</strong> <span style=\"color: red;\">d</span></td></tr>" +
                "<tr><td data-row=\"2\"><br></td><td data-row=\"2\">e</td></tr><tr><td data-row=\"3\"><br></td></tr></tbody></table><p>f</p>",
        "<p>a</p><p>b · <strong>c</strong> d</p><p>e</p><p>f</p>")]
    [InlineData("<ol><li data-list=\"bullet\"><span class=\"ql-ui\" contenteditable=\"false\"></span><span style=\"color: red;\">a</span></li></ol>",
        "<ul><li>a</li></ul>")]
    public void Sanitize_AForeignLook_LeavesItsWordsInPlace(string pasted, string expected)
    {
        _sut.Sanitize(pasted).Should().Be(expected);
        _sut.Sanitize(expected).Should().Be(expected, "the next save of the same text changes nothing");
    }

    /// <summary>What the editor never writes, but a caller of the API may send.</summary>
    [Theory]
    [InlineData("<div>a<div><b>b</b> <i>c</i></div></div><section></section>", "a<p><strong>b</strong> <em>c</em></p>")]
    [InlineData("<h1><div>a</div></h1><h2><div>b</div></h2>", "<h2>a</h2><h2>b</h2>")]
    [InlineData("<table><caption>a</caption><tr><th>b</th><td><p>c</p><p>d</p></td></tr></table>", "<p>a</p><p>b</p><p>c</p><p>d</p>")]
    [InlineData("<table><tr><td>a</td><td><table><tr><td>b</td><td>c</td></tr></table></td></tr></table>", "<p>a</p><p>b · c</p>")]
    [InlineData("<dl><dt>a</dt><dd>b</dd></dl><center>c</center><address>d</address>", "<p>a</p><p>b</p><p>c</p><p>d</p>")]
    [InlineData("<form><fieldset><legend>a</legend><details><summary>b</summary><figure><img src=\"x\"><figcaption>c</figcaption></figure></details></fieldset></form>",
        "<p>a</p><p>b</p><p>c</p>")]
    [InlineData("<div><font><p>a</p></font><span><font><center>b</center></font></span></div>", "<p>a</p><p>b</p>")]
    public void Sanitize_ABlock_IsKeptAsParagraphs(string html, string expected)
    {
        _sut.Sanitize(html).Should().Be(expected);
    }

    [Theory]
    [InlineData("<script>x</script>")]
    [InlineData("<style>x</style>")]
    [InlineData("<title>x</title>")]
    [InlineData("<iframe><p>x</p></iframe>")]
    [InlineData("<object><p>x</p></object>")]
    [InlineData("<noscript><p>x</p></noscript>")]
    [InlineData("<template><p>x</p></template>")]
    [InlineData("<noframes><p>x</p></noframes>")]
    [InlineData("<noembed><p>x</p></noembed>")]
    [InlineData("<video><p>x</p></video>")]
    [InlineData("<audio><p>x</p></audio>")]
    [InlineData("<canvas><p>x</p></canvas>")]
    [InlineData("<datalist><option>x</option></datalist>")]
    [InlineData("<svg><style>x</style><text>x</text><a href=\"https://example.com/\">x</a><foreignObject><p>x</p></foreignObject></svg>")]
    [InlineData("<math><mi>x</mi><a href=\"https://example.com/\">x</a><mtext><strong>x</strong></mtext></math>")]
    [InlineData("<!-- x -->")]
    public void Sanitize_WhatIsNoTextOfThePage_GoesWhole(string html)
    {
        _sut.Sanitize($"<p>a</p><div>b{html}</div><span>{html}c</span>").Should().Be("<p>a</p><p>b</p>c");
    }

    /// <summary>Quill's mark for a style pressed before anything was typed is no text, but what is being composed in it is.</summary>
    [Theory]
    [InlineData("<p>a<strong><span class=\"ql-cursor\">\uFEFF</span></strong></p>", "<p>a<strong></strong></p>")]
    [InlineData("<p><span class=\"ql-cursor\">\uFEFFb</span></p>", "<p>b</p>")]
    public void Sanitize_TheEditorsCaretMark_IsNotStored(string html, string expected)
    {
        _sut.Sanitize(html).Should().Be(expected);
    }

    [Fact]
    public void Sanitize_ALongTable_TakesNoTimeToSpeakOf()
    {
        string rows = string.Concat(Enumerable.Repeat("<tr><td>a</td><td>b</td><td>c</td><td>d</td></tr>", 5000));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        _sut.Sanitize($"<table><tbody>{rows}</tbody></table>").Should().StartWith("<p>a · b · c · d</p><p>");

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20), "it took 90 s where AngleSharp was given several nodes to move at once");
    }

    // ── anchor handling: href survives, other attrs/schemes are stripped ────────

    [Fact]
    public void Sanitize_AnchorWithHref_SurvivesWithHrefOnly()
    {
        var input = "<a href=\"https://example.com\" onclick=\"evil()\" style=\"color:red\">link</a>";
        var result = _sut.Sanitize(input);
        result.Should().Contain("href=", "href is the one allowed anchor attribute");
        result.Should().NotContain("onclick", "onclick is not an allowed attribute");
        result.Should().NotContain("style=", "style is not an allowed attribute on anchors");
    }

    [Fact]
    public void Sanitize_AnchorWithHttpsHref_GetsTargetBlankAndNoopenerNoreferrer()
    {
        var input = "<a href=\"https://example.com\">link</a>";
        var result = _sut.Sanitize(input);
        result.Should().Contain("target=\"_blank\"", "all anchors must get target=_blank");
        result.Should().Contain("rel=\"noopener noreferrer\"", "all anchors must get rel=noopener noreferrer");
    }

    [Theory]
    [InlineData("javascript:alert(1)", "javascript: scheme must be rejected")]
    [InlineData("vbscript:msgbox(1)", "vbscript: scheme must be rejected")]
    [InlineData("data:text/html,<h1>x</h1>", "data: scheme must be rejected")]
    public void Sanitize_AnchorWithDisallowedScheme_HrefIsRemoved(string dangerousHref, string reason)
    {
        var input = $"<a href=\"{dangerousHref}\">link</a>";
        var result = _sut.Sanitize(input);
        result.Should().NotContain(dangerousHref, reason);
    }

    [Theory]
    [InlineData("https://example.com")]
    [InlineData("http://example.com")]
    [InlineData("mailto:user@example.com")]
    public void Sanitize_AnchorWithAllowedScheme_HrefSurvives(string allowedHref)
    {
        var input = $"<a href=\"{allowedHref}\">link</a>";
        var result = _sut.Sanitize(input);
        result.Should().Contain(allowedHref, $"{allowedHref.Split(':')[0]}: is an allowed scheme");
    }

    [Theory]
    [InlineData("HTTPS://example.com/a")]
    [InlineData(@"https:\\example.com\a")]
    [InlineData("//example.com/page")]
    [InlineData(@"\\example.com\page")]
    [InlineData("/story/1")]
    public void Sanitize_AnchorThatNamesItsSiteOrAPathOfThisOne_IsStoredAsItIs(string href)
    {
        _sut.Sanitize($"<p><a href=\"{href}\">x</a></p>").Should()
            .Be($"<p><a href=\"{href}\" target=\"_blank\" rel=\"noopener noreferrer\">x</a></p>");
    }

    /// <summary>The link box completes what is typed there as <c>example.com/page</c>, whose link the save would leave out.</summary>
    [Fact]
    public Task TheLinkBoxCompletesAnAddressTypedWithoutItsScheme() => SingleClickTests.ScriptTestPasses("rich-text-editor.test.mjs");

    [Theory]
    [InlineData("href=\"#_ftn1\"")]
    [InlineData("href=\"chapter2.html\"")]
    [InlineData("href=\"example.com/page\"")]
    [InlineData("href=\"https:page.html\"")]
    [InlineData("href=\"\"")]
    [InlineData("href=\"about:blank\"")]
    [InlineData("href=\"javascript:alert(1)\"")]
    [InlineData("")]
    public void Sanitize_AnchorThatNamesNoSite_LeavesItsText(string attribute)
    {
        _sut.Sanitize($"<p>a <a {attribute}>b <em>c</em></a><a {attribute}></a> d</p>").Should().Be("<p>a b <em>c</em> d</p>");
    }

    // ── CSS / class attributes are stripped ────────────────────────────────────

    [Fact]
    public void Sanitize_StyleAttribute_IsStripped()
    {
        var input = "<p style=\"color:red;font-size:9999px\">text</p>";
        var result = _sut.Sanitize(input);
        result.Should().NotContain("style=");
    }

    [Fact]
    public void Sanitize_ClassAttribute_IsStripped()
    {
        var input = "<p class=\"ql-align-center\">text</p>";
        var result = _sut.Sanitize(input);
        result.Should().NotContain("class=");
    }

    // ── plain text content is preserved ────────────────────────────────────────

    [Fact]
    public void Sanitize_PlainTextInAllowedElement_TextContentSurvives()
    {
        var input = "<p>The Canalave Library</p>";
        var result = _sut.Sanitize(input);
        result.Should().Contain("The Canalave Library");
    }

    // ── parser mXSS: the AngleSharp advisories ──────────────────────
    //
    // Both are parse/serialize disagreements: the sanitizer walks AngleSharp's DOM and approves
    // it, but the serialized output re-parses (in a browser) into a different tree with a live
    // <img onerror>.
    // - CVE-2026-54570 / GHSA-pgww-w46g-26qg (< 1.5.0): content inside
    //   <annotation-xml encoding="text/html"> is HTML (an integration point), not MathML.
    // - GHSA-cgp3-27rh-pcp2 (1.3.1 – 1.8.1): an SVG <style>'s text was serialized raw, so an
    //   escaped "&lt;/style>" came back out as a real end tag.
    // The allow-list strips both vectors whatever the parser does; the two canaries pin the parser
    // itself past both fixes (the first fails on 0.17.1, the second on 1.7.2).

    private const string AnnotationXmlPayload =
        "<math><annotation-xml encoding=\"text/html\">" +
        "<title><a encoding=\"</title><img src=x onerror=alert(1)>\">" +
        "</annotation-xml></math>";

    private const string SvgStylePayload =
        "<svg><style>&lt;/style>&lt;img src=x onerror=alert(1)></style></svg>";

    [Theory]
    [InlineData(AnnotationXmlPayload)]
    [InlineData("<math><annotation-xml encoding=\"text/html\">" +
                "<style><a encoding=\"</style><img src=x onerror=alert(1)>\">" +
                "</annotation-xml></math>")]
    [InlineData("<math><annotation-xml encoding=\"text/html\">" +
                "<style><img src=x onerror=alert(1)></style></annotation-xml></math>")]
    [InlineData(SvgStylePayload)]
    public void Sanitize_ParserMxssPayload_LeavesNoLiveMarkup(string payload)
    {
        var result = _sut.Sanitize($"<p>before</p>{payload}<p>after</p>");

        result.Should().NotContain("<img").And.NotContain("onerror").And.NotContain("annotation-xml")
            .And.NotContain("<math").And.NotContain("<svg").And.NotContain("<style")
            .And.NotContain("<title");
        result.Should().Contain("<p>before</p>").And.Contain("<p>after</p>",
            "allowed siblings of the stripped vector survive untouched");
    }

    [Fact]
    public void SanitizerParser_TreatsAnnotationXmlTextHtmlAsAnHtmlIntegrationPoint()
    {
        // GHSA-pgww's own PoC check. A browser's parse of this payload has a live <img>; the
        // parser the sanitizer walks must see it too, or the sanitizer is judging a different tree.
        var document = new HtmlParser().ParseDocument(AnnotationXmlPayload);

        document.QuerySelectorAll("img").Should().ContainSingle(
            "AngleSharp >= 1.5.0 parses annotation-xml[encoding=text/html] content as HTML");
    }

    [Fact]
    public void SanitizerParser_RoundTripsSvgStyleTextWithoutMintingElements()
    {
        // GHSA-cgp3's own PoC check: the first parse holds only inert text, so serializing and
        // re-parsing must not produce an element.
        var parser = new HtmlParser();
        var first = parser.ParseDocument(SvgStylePayload);
        first.QuerySelectorAll("img").Should().BeEmpty();

        var reparsed = parser.ParseDocument(first.Body!.InnerHtml);

        reparsed.QuerySelectorAll("img").Should().BeEmpty(
            "AngleSharp >= 1.8.2 escapes an SVG <style>'s text when it serializes it");
    }

    // ── lists: Quill 2 writes bullets as <ol><li data-list="bullet"> ──────────────

    [Theory]
    [InlineData("<ol><li data-list=\"bullet\">a</li><li data-list=\"bullet\">b</li></ol>",
        "<ul><li>a</li><li>b</li></ul>")]
    [InlineData("<ol><li data-list=\"ordered\">a</li><li data-list=\"ordered\">b</li></ol>",
        "<ol><li>a</li><li>b</li></ol>")]
    [InlineData("<ol><li data-list=\"bullet\">a</li><li data-list=\"ordered\">b</li><li data-list=\"bullet\">c</li></ol>",
        "<ul><li>a</li></ul><ol><li>b</li></ol><ul><li>c</li></ul>")]
    [InlineData("<ul><li>a</li></ul><ol><li>b</li></ol>", "<ul><li>a</li></ul><ol><li>b</li></ol>")]
    [InlineData("<ol><li data-list=\"checked\">a</li></ol>", "<ol><li>a</li></ol>")]
    [InlineData("<ol>\n<li data-list=\"bullet\">a</li>\n<li data-list=\"ordered\">b</li>\n</ol>",
        "<ul>\n<li>a</li>\n</ul><ol><li>b</li>\n</ol>")]
    public void Sanitize_List_KeepsEachRunsKindAndDropsDataList(string input, string expected)
    {
        _sut.Sanitize(input).Should().Be(expected);
    }

    [Fact]
    public void Sanitize_DataListOutsideAList_IsStripped()
    {
        _sut.Sanitize("<p data-list=\"bullet\">x</p>").Should().Be("<p>x</p>");
    }
}
