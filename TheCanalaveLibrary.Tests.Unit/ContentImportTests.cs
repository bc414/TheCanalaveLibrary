using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// Unit tests for the chapter import pipeline (WU38d): the normalizer, the splitter,
/// the service guards, and — the backbone — <b>round-trips through the WU38c export writers</b>
/// (export a story → import the bytes → the allowlist content survives). Tier: Unit
/// (directly-constructed Server services, no host/DB — testing.md).
/// </summary>
public class ContentImportTests
{
    private static ServerContentImportService Service() =>
        new(new ServerHtmlSanitizationService(), NullLogger<ServerContentImportService>.Instance);

    /// <summary>Allowlist-rich chapter body WITHOUT h2/h3 (heading demotion tested separately).</summary>
    private const string RichBody =
        "<p>Plain and <strong>bold</strong> and <em>italic</em> and <u>underlined</u> and <s>struck</s>.</p>" +
        "<blockquote>Quoted words.</blockquote>" +
        "<ul><li>Apple</li><li>Berry</li></ul>" +
        "<ol><li>First</li><li>Second</li></ol>" +
        "<p>See <a href=\"https://example.com/fic\">this fic</a>.</p>";

    private static StoryExportModel ExportFixture() => new(
        StoryId: 42,
        Title: "Tin & Flute",
        AuthorName: "AuthorX",
        Rating: Rating.T,
        LongDescriptionHtml: "<p>A story about things.</p>",
        PublishDate: new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
        LastUpdatedDate: new DateTime(2026, 3, 4, 0, 0, 0, DateTimeKind.Utc),
        Chapters:
        [
            new ChapterExportDto(1, "The Harbor", RichBody, null, null),
            new ChapterExportDto(2, "The Lighthouse", "<p>Second chapter text.</p>", null, null)
        ]);

    private static void AssertRichContentSurvived(string html)
    {
        html.Should().Contain("<strong>bold</strong>")
            .And.Contain("<em>italic</em>")
            .And.Contain("<s>struck</s>")
            .And.Contain("Quoted words.")
            .And.Contain("<li>Apple</li>")
            .And.Contain("<li>First</li>")
            .And.Contain("https://example.com/fic");
    }

    // ── Round-trips through the export writers ───────────────────────────────────

    [Fact]
    public async Task RoundTrip_Docx_WholeStory_SplitsAtChapterHeadings_WithContentPreserved()
    {
        byte[] docx = DocxWriter.Write(ExportFixture());

        ImportParseResult result = await Service()
            .ParseDocumentAsync(new MemoryStream(docx), "story.docx", ImportFormat.Docx);

        // Export maps chapter titles → "Heading 1"; import maps Heading 1 → h2 → TopHeading split.
        result.SuggestedStrategy.Should().Be(SplitStrategy.TopHeading);

        // Title-page block (story title is "Title"-styled → h2 boundary too) + 2 chapters.
        result.Drafts.Should().HaveCount(3);
        result.Drafts[0].Title.Should().Be("Tin & Flute", "the title page is a droppable front-matter draft");
        result.Drafts[1].Title.Should().Be("Chapter 1: The Harbor");
        result.Drafts[2].Title.Should().Be("Chapter 2: The Lighthouse");

        AssertRichContentSurvived(result.Drafts[1].Html);
        result.Drafts[1].Html.Should().Contain("<u>underlined</u>", "the u => u style map keeps underline");
        result.Drafts[2].Html.Should().Contain("Second chapter text.");
    }

    [Fact]
    public async Task RoundTrip_Docx_PageBreakStrategy_IsAvailable()
    {
        // DocxWriter emits a page break before each chapter — Mammoth's br[type='page'] => hr map
        // must surface them as split markers (this is the "verify at build" check from the plan).
        byte[] docx = DocxWriter.Write(ExportFixture());

        ImportParseResult result = await Service()
            .ParseDocumentAsync(new MemoryStream(docx), "story.docx", ImportFormat.Docx);

        result.AvailableStrategies.Should().Contain(SplitStrategy.PageBreak);
        IReadOnlyList<ImportedChapterDraft> byPageBreak =
            await Service().ResplitAsync(result, SplitStrategy.PageBreak);
        byPageBreak.Should().HaveCount(3, "title page + one page-break-opened segment per chapter");
    }

    [Fact]
    public async Task RoundTrip_Docx_SingleChapter_ParseSingle_NeverSplits()
    {
        byte[] docx = DocxWriter.Write(ExportFixture());

        ImportedChapterDraft draft = await Service()
            .ParseSingleAsync(new MemoryStream(docx), "story.docx", ImportFormat.Docx);

        // Mode 1/3 contract: one draft, no matter how many headings the doc has.
        AssertRichContentSurvived(draft.Html);
        draft.Html.Should().Contain("Second chapter text.");
        draft.WordCount.Should().BeGreaterThan(20);
    }

    [Fact]
    public async Task RoundTrip_Html_SplitsAtChapterHeadings_WithExactAllowlistMarkup()
    {
        byte[] html = HtmlWriter.Write(ExportFixture());

        ImportParseResult result = await Service()
            .ParseDocumentAsync(new MemoryStream(html), "story.html", ImportFormat.Html);

        result.SuggestedStrategy.Should().Be(SplitStrategy.TopHeading);
        ImportedChapterDraft harbor = result.Drafts.Single(d => d.Title == "Chapter 1: The Harbor");
        AssertRichContentSurvived(harbor.Html);
        harbor.Html.Should().Contain("<u>underlined</u>");
    }

    [Fact]
    public async Task RoundTrip_Markdown_RebuildsAllowlistHtml()
    {
        byte[] md = MarkdownWriter.Write(ExportFixture());

        ImportParseResult result = await Service()
            .ParseDocumentAsync(new MemoryStream(md), "story.md", ImportFormat.Markdown);

        result.SuggestedStrategy.Should().Be(SplitStrategy.TopHeading);
        ImportedChapterDraft harbor = result.Drafts.Single(d => d.Title == "Chapter 1: The Harbor");
        harbor.Html.Should().Contain("<strong>bold</strong>")
            .And.Contain("<em>italic</em>")
            .And.Contain("Quoted words.")
            .And.Contain("<li>Apple</li>")
            .And.Contain("https://example.com/fic");
        // Documented lossy corner: u has no Markdown form — text survives, tag doesn't.
        harbor.Html.Should().Contain("underlined").And.NotContain("<u>");
    }

    [Fact]
    public async Task RoundTrip_Txt_ParseSingle_ProducesParagraphs()
    {
        byte[] txt = TxtWriter.Write(ExportFixture());

        ImportedChapterDraft draft = await Service()
            .ParseSingleAsync(new MemoryStream(txt), "story.txt", ImportFormat.Txt);

        draft.Html.Should().StartWith("<p>").And.Contain("Quoted words.").And.Contain("Second chapter text.");
        draft.WordCount.Should().BeGreaterThan(20);
    }

    [Fact]
    public async Task RoundTrip_Epub_SpineDefinesChapters_NavDefinesTitles()
    {
        byte[] epub = EpubWriter.Write(ExportFixture());

        ImportParseResult result = await Service().ParseEpubAsync(new MemoryStream(epub));

        result.BookTitle.Should().Be("Tin & Flute");
        result.BookAuthor.Should().Be("AuthorX");
        result.AvailableStrategies.Should().BeEmpty("EPUB chapters are spine-defined — no delimiter picker");

        // Title page + 2 chapters (title page has text → kept, droppable in review).
        result.Drafts.Should().HaveCount(3);
        ImportedChapterDraft harbor = result.Drafts.Single(d => d.Title == "Chapter 1: The Harbor");
        AssertRichContentSurvived(harbor.Html);
    }

    // ── Splitter ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Splitter_TopHeading_ConsumesBoundary_AndKeepsFrontMatter()
    {
        const string html = "<p>Front matter.</p><h2>One</h2><p>a</p><h2>Two</h2><p>b</p>";

        IReadOnlyList<ChapterSplitter.Segment> segments =
            ChapterSplitter.Split(html, SplitStrategy.TopHeading);

        segments.Should().HaveCount(3);
        segments[0].Title.Should().BeNull("front matter has no boundary title");
        segments[0].Html.Should().Contain("Front matter.");
        segments[1].Title.Should().Be("One");
        segments[1].Html.Should().Contain("<p>a</p>").And.NotContain("<h2>", "the boundary heading is consumed");
        segments[2].Title.Should().Be("Two");
    }

    /// <summary>As in a file whose lines are broken by <c>br</c> alone, with a centred line between them.</summary>
    [Fact]
    public async Task ParseDocument_WordsInAngleBrackets_StayWhereTheyStandInNoParagraph()
    {
        const string html = "<h2>One</h2><div>She said &lt;Can you hear me?&gt;<br>&amp;lt;<center>* * *</center>&lt;b&gt;Later</div><h2>Two</h2><p>b</p>";

        ImportParseResult result = await Service()
            .ParseDocumentAsync(new MemoryStream(Encoding.UTF8.GetBytes(html)), "story.html", ImportFormat.Html);

        result.Drafts[0].Html.Should().Be("She said &lt;Can you hear me?&gt;<br>&amp;lt;<p>* * *</p>&lt;b&gt;Later");
    }

    [Fact]
    public void Splitter_ChapterTextPattern_MatchesShortChapterLines_NotProse()
    {
        const string html =
            "<p>Chapter 1</p><p>Body one.</p>" +
            "<p>The chapter 2 of his life was long — this prose sentence must not split anything even though it mentions chapters.</p>" +
            "<p>Chapter 2: The Return</p><p>Body two.</p>";

        IReadOnlyList<ChapterSplitter.Segment> segments =
            ChapterSplitter.Split(html, SplitStrategy.ChapterTextPattern);

        segments.Should().HaveCount(2);
        segments[0].Title.Should().Be("Chapter 1");
        segments[0].Html.Should().Contain("prose sentence", "mid-prose mentions must not split");
        segments[1].Title.Should().Be("Chapter 2: The Return");
    }

    [Fact]
    public void Splitter_None_ReturnsWholeDocumentAsOneSegment()
    {
        ChapterSplitter.Split("<h2>One</h2><p>a</p>", SplitStrategy.None)
            .Should().HaveCount(1);
    }

    [Fact]
    public void Splitter_MakesNoMoreChapters_ThanOneCommitCreates()
    {
        static string Chapters(int count) => string.Concat(Enumerable.Repeat("<h2>One</h2><p>a</p>", count));

        ChapterSplitter.Split(Chapters(ImportLimits.MaxChaptersPerImport), SplitStrategy.TopHeading)
            .Should().HaveCount(ImportLimits.MaxChaptersPerImport);
        FluentActions.Invoking(() => ChapterSplitter.Split(Chapters(ImportLimits.MaxChaptersPerImport + 1), SplitStrategy.TopHeading))
            .Should().Throw<ImportException>();
    }

    [Fact]
    public void Splitter_Suggest_PrefersTopHeading_ThenFallsBack()
    {
        (SplitStrategy suggested, IReadOnlyList<SplitStrategy> available) =
            ChapterSplitter.Suggest("<h2>A</h2><p>x</p><h2>B</h2><p>y</p>");
        suggested.Should().Be(SplitStrategy.TopHeading);
        available.Should().Contain(SplitStrategy.None);

        (suggested, _) = ChapterSplitter.Suggest("<h3>A</h3><p>x</p><h3>B</h3><p>y</p>");
        suggested.Should().Be(SplitStrategy.SubHeading);

        (suggested, available) = ChapterSplitter.Suggest("<p>Just one chapter of prose.</p>");
        suggested.Should().Be(SplitStrategy.None);
        available.Should().Equal(SplitStrategy.None);
    }

    // ── Normalizer ───────────────────────────────────────────────────────────────

    [Fact]
    public void Normalizer_MapsLegacyAndDeepMarkup_TowardTheAllowlist()
    {
        ImportHtmlNormalizer.Result result = ImportHtmlNormalizer.Normalize(
            "<h1>Top</h1><h4>Deep</h4><p><b>b</b> and <i>i</i> and <span>plain</span></p>" +
            "<div>Loose text</div><div><p>Wrapped</p></div>" +
            "<dl><dt>Rating</dt><dd>General</dd></dl><center>* * *</center>");

        result.Html.Should().Contain("<h2>Top</h2>", "h1 demotes to h2");
        result.Html.Should().Contain("<h3>Deep</h3>", "h4+ demotes to h3");
        result.Html.Should().Contain("<strong>b</strong>").And.Contain("<em>i</em>");
        result.Html.Should().Contain("plain").And.NotContain("<span");
        result.Html.Should().Contain("<p>Loose text</p>", "inline-only containers wrap in p");
        result.Html.Should().Contain("<p>Wrapped</p>").And.NotContain("<div", "containers unwrap");
        result.Html.Should().EndWith("<p>Rating</p><p>General</p><p>* * *</p>", "what stands on a line of its own stays on one");
        result.Warnings.Should().Contain(w => w.Kind == ImportWarningKind.UnsupportedFormatting);
    }

    [Theory]
    [InlineData("<div><font size=\"5\"><center>a</center></font></div>", "<p>a</p>")]
    [InlineData("<div>\n<font><h1>a</h1> <b><center>b</center></b></font></div>", "\n<h2>a</h2> <strong><p>b</p></strong>")]
    [InlineData("<h1><center>a</center></h1>", "<h2>a</h2>")]
    [InlineData("<h4>\n<font><center><b>a</b></center></font>\n</h4>", "<h3>\n<strong>a</strong>\n</h3>")]
    [InlineData("<h1>a<div>b</div></h1>", "<h2>a<p>b</p></h2>")]
    public void Normalizer_AParagraph_HoldsNoOther_AndIsNoWholeHeading(string html, string expected)
    {
        ImportHtmlNormalizer.Normalize(html).Html.Should().Be(expected);
    }

    /// <summary>A block with words beside it inside a font: without the paragraph around them the words of two lines would run together.</summary>
    [Theory]
    [InlineData("<div>a<font><hr></font>b</div>", "<p>a</p>b<p></p>")]
    [InlineData("<div><font>a<center>b</center>c</font></div><div>d</div>", "<p>a</p><p>b</p>c<p></p><p>d</p>")]
    public async Task ParseSingle_WordsBesideABlock_StayOnALineOfTheirOwn(string html, string expected)
    {
        ImportedChapterDraft draft = await Service()
            .ParseSingleAsync(new MemoryStream(Encoding.UTF8.GetBytes(html)), "story.html", ImportFormat.Html);

        draft.Html.Should().Be(expected);
    }

    [Fact]
    public void Normalizer_DropsImagesWithWarning_AndScriptsSilently()
    {
        ImportHtmlNormalizer.Result result = ImportHtmlNormalizer.Normalize(
            "<p>Before</p><img src=\"data:image/png;base64,xx\"><script>alert(1)</script>" +
            "<center><a href=\"https://example.com/\"><img src=\"x\"></a></center><table><caption><img src=\"x\"></caption></table>" +
            "<svg><style>.st0{fill:none}</style><title>Layer 1</title></svg><video>Your browser cannot play this</video><p>After</p>");

        result.Html.Should().Be("<p>Before</p><p>After</p>");
        result.Warnings.Should().ContainSingle(w => w.Kind == ImportWarningKind.ImagesDropped)
            .Which.Message.Should().Contain("3 images");
    }

    [Fact]
    public void Normalizer_KeepsOnlyLinksThatNameTheirSite_AndWarnsOfTheRest()
    {
        const string kept = "<p><a href=\"https://example.com/a\">a</a><a href=\"mailto:b@example.com\">b</a><a href=\"//example.com/c\">c</a></p>";

        ImportHtmlNormalizer.Result result = ImportHtmlNormalizer.Normalize(kept +
            "<p><a id=\"note\">0</a><a href=\"#endnotes1\">1</a><a href=\"chapter2.html\"><b>2</b></a>" +
            "<a href=\"file:///C:/notes.html\">3</a><a href=\"/page\">4</a></p>");

        result.Html.Should().Be(kept + "<p>01<strong>2</strong>34</p>");
        result.Warnings.Should().ContainSingle().Which.Should().Match<ImportWarning>(w =>
            w.Kind == ImportWarningKind.LinksDropped && w.Message.StartsWith("4 links left out"));
    }

    [Fact]
    public void Normalizer_FlattensTables_WithWarning()
    {
        ImportHtmlNormalizer.Result result = ImportHtmlNormalizer.Normalize(
            "<table><caption>The <b>teams</b></caption><tr><td>A</td><td>B</td></tr><tr><td>C</td></tr></table>");

        // WebUtility.HtmlEncode writes the middot as a numeric entity.
        result.Html.Should().Be("<p>The <strong>teams</strong></p><p>A &#183; B</p><p>C</p>");
        result.Warnings.Should().Contain(w => w.Kind == ImportWarningKind.UnsupportedFormatting);
    }

    // ── Guards ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ParseSingleAsync_EpubFormat_IsRejected_UseEpubPath()
    {
        Func<Task> act = () => Service()
            .ParseSingleAsync(new MemoryStream([1, 2, 3]), "book.epub", ImportFormat.Epub);

        await act.Should().ThrowAsync<ImportException>();
    }

    [Fact]
    public async Task ResplitAsync_WithoutAParsedDocument_ThrowsImportException()
    {
        // An ImportException answers 400 with its message; InvalidOperationException would answer 401.
        ImportParseResult epubResult = new(null, SplitStrategy.None, [], [], []);

        Func<Task> act = () => Service().ResplitAsync(epubResult, SplitStrategy.TopHeading);

        await act.Should().ThrowAsync<ImportException>().WithMessage("Re-split requires a parsed document*");
    }

    [Fact]
    public async Task ParseSingleAsync_NonZipBytesAsDocx_ThrowsFriendlyError()
    {
        byte[] notAZip = Encoding.UTF8.GetBytes("This is not a zip file at all.");

        Func<Task> act = () => Service()
            .ParseSingleAsync(new MemoryStream(notAZip), "fake.docx", ImportFormat.Docx);

        (await act.Should().ThrowAsync<ImportException>())
            .Which.Message.Should().Contain("Google Docs", "the message teaches the Google Docs export path");
    }

    [Fact]
    public async Task ParseSingleAsync_OversizedFile_ThrowsFriendlyError()
    {
        using var oversized = new MemoryStream(new byte[ImportLimits.MaxFileBytes + 1]);

        Func<Task> act = () => Service()
            .ParseSingleAsync(oversized, "big.txt", ImportFormat.Txt);

        (await act.Should().ThrowAsync<ImportException>()).Which.Message.Should().Contain("MB");
    }

    [Fact]
    public async Task ImportedHtml_IsSanitized_EvenWhenSourceSmugglesMarkup()
    {
        // A hostile HTML upload: script + event handler + javascript: href.
        byte[] hostile = Encoding.UTF8.GetBytes(
            "<html><body><p onclick=\"steal()\">Text</p><script>steal()</script>" +
            "<p><a href=\"javascript:steal()\">link</a></p></body></html>");

        ImportedChapterDraft draft = await Service()
            .ParseSingleAsync(new MemoryStream(hostile), "evil.html", ImportFormat.Html);

        draft.Html.Should().Contain("Text").And.Contain("link");
        draft.Html.Should().NotContain("steal").And.NotContain("onclick").And.NotContain("javascript:");
    }
}
