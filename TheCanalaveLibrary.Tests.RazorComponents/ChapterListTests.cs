using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using FluentAssertions;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="ChapterList"/> (WU25; rebuilt WU45 — stateful segmented list).
/// Covers:
/// <list type="bullet">
///   <item>Single-version chapter renders one main row with the correct primary URL; no sub-rows.</item>
///   <item>Multi-version chapter renders indented sub-rows labeled "Title — VersionName" with
///   correct version URLs.</item>
///   <item>Alternate with no VersionName falls back to "Version {VersionOrder}".</item>
///   <item>ShowDrafts=false hides unpublished chapters; ShowDrafts=true reveals them with a
///   "Draft" marker.</item>
///   <item>Empty chapter list shows the "No chapters yet." message.</item>
/// </list>
///
/// <b>Not tested here:</b> visual/Tailwind layout (human sign-off for Stage 6).
/// Tier: RazorComponents (bUnit, no host or DB).
/// </summary>
public class ChapterListTests : BunitContext
{
    private const int StoryId = 42;
    private readonly FakeChapterReadMarkWriteService _fakeReadMarks = new();

    public ChapterListTests()
    {
        // WU45: ChapterList is now a coordination composite injecting the manual read-mark
        // write service (UserStoryInteractionPanel precedent).
        Services.AddSingleton<IChapterReadMarkWriteService>(_fakeReadMarks);
    }

    // ── Factory helpers ──────────────────────────────────────────────────────────

    private static ChapterListEntryDto MakeChapter(
        int chapterNumber = 1,
        string title = "Chapter Title",
        int wordCount = 1_500,
        bool isPublished = true,
        IReadOnlyList<ChapterVersionDto>? alternates = null,
        int? chapterId = null,
        DateTime? publishDate = null,
        bool isRead = false,
        float readProgress = 0f) =>
        new(chapterId ?? 100 + chapterNumber, chapterNumber, title, wordCount, isPublished,
            publishDate, isRead, readProgress, alternates ?? []);

    private static ChapterVersionDto MakeAlt(
        long contentId = 10,
        int versionOrder = 1,
        string? versionName = "Alt Version",
        int wordCount = 800) =>
        new(contentId, versionOrder, versionName, Rating.E, wordCount, IsPrimary: false);

    // ── Single-version chapter ────────────────────────────────────────────────────

    [Fact]
    public void ChapterList_SingleVersion_RendersOneRowWithPrimaryUrl()
    {
        IReadOnlyList<ChapterListEntryDto> chapters = [MakeChapter(chapterNumber: 1, title: "Prologue")];

        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, chapters)
            .Add(c => c.StoryId, StoryId));

        // Primary row link must target the chapter's clean URL (no version segment).
        cut.Find($"a[href='/story/{StoryId}/1']").TextContent.Should().Contain("Prologue",
            "the primary chapter row must link to /story/{StoryId}/{ChapterNumber} and show the title");
    }

    [Fact]
    public void ChapterList_SingleVersion_NoSubRowsRendered()
    {
        IReadOnlyList<ChapterListEntryDto> chapters = [MakeChapter(chapterNumber: 1)];

        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, chapters)
            .Add(c => c.StoryId, StoryId));

        // No alternate-version sub-row hrefs (which include a third path segment).
        cut.FindAll($"a[href^='/story/{StoryId}/1/']").Should().BeEmpty(
            "a single-version chapter has no alternate sub-rows — no /story/{StoryId}/1/* links");
    }

    // ── Multi-version chapter — sub-row content ───────────────────────────────────

    [Fact]
    public void ChapterList_WithAlternate_RendersSubRowWithVersionNameLabel()
    {
        ChapterVersionDto alt = MakeAlt(contentId: 11, versionOrder: 1, versionName: "T-Rated Cut");
        IReadOnlyList<ChapterListEntryDto> chapters =
        [
            MakeChapter(chapterNumber: 2, title: "Rising Action", alternates: [alt])
        ];

        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, chapters)
            .Add(c => c.StoryId, StoryId));

        // Sub-row link text must be "Title — VersionName" (em dash separator in the Razor markup).
        IElement subRow = cut.Find($"a[href='/story/{StoryId}/2/1']");
        subRow.TextContent.Should().Contain("Rising Action",
            "sub-row label includes the chapter title");
        subRow.TextContent.Should().Contain("T-Rated Cut",
            "sub-row label includes the version name");
    }

    [Fact]
    public void ChapterList_WithAlternate_SubRowLinksToVersionUrl()
    {
        ChapterVersionDto alt = MakeAlt(contentId: 20, versionOrder: 2, versionName: "Extended");
        IReadOnlyList<ChapterListEntryDto> chapters =
        [
            MakeChapter(chapterNumber: 3, title: "Climax", alternates: [alt])
        ];

        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, chapters)
            .Add(c => c.StoryId, StoryId));

        // Sub-row href must include the VersionOrder as the third path segment.
        cut.Find($"a[href='/story/{StoryId}/3/2']").Should().NotBeNull(
            "alternate version (VersionOrder=2) must link to /story/{StoryId}/3/2");
    }

    [Fact]
    public void ChapterList_WithMultipleAlternates_EachAlternateGetsItsOwnSubRow()
    {
        IReadOnlyList<ChapterVersionDto> alts =
        [
            MakeAlt(contentId: 30, versionOrder: 1, versionName: "Alt A"),
            MakeAlt(contentId: 31, versionOrder: 2, versionName: "Alt B"),
        ];
        IReadOnlyList<ChapterListEntryDto> chapters =
        [
            MakeChapter(chapterNumber: 1, title: "Chapter One", alternates: alts)
        ];

        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, chapters)
            .Add(c => c.StoryId, StoryId));

        cut.Find($"a[href='/story/{StoryId}/1/1']").TextContent.Should().Contain("Alt A");
        cut.Find($"a[href='/story/{StoryId}/1/2']").TextContent.Should().Contain("Alt B");
    }

    // ── Alt with no VersionName — fallback label ─────────────────────────────────

    [Fact]
    public void ChapterList_AlternateWithNullVersionName_FallsBackToVersionN()
    {
        ChapterVersionDto unnamedAlt = new(ChapterContentId: 99, VersionOrder: 3, VersionName: null,
            Rating: Rating.E, WordCount: 500, IsPrimary: false);
        IReadOnlyList<ChapterListEntryDto> chapters =
        [
            MakeChapter(chapterNumber: 1, title: "Intro", alternates: [unnamedAlt])
        ];

        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, chapters)
            .Add(c => c.StoryId, StoryId));

        IElement subRow = cut.Find($"a[href='/story/{StoryId}/1/3']");
        subRow.TextContent.Should().Contain("Version 3",
            "unnamed alternate must fall back to 'Version {VersionOrder}'");
    }

    // ── ShowDrafts filtering ──────────────────────────────────────────────────────

    [Fact]
    public void ChapterList_ShowDraftsFalse_HidesUnpublishedChapter()
    {
        IReadOnlyList<ChapterListEntryDto> chapters =
        [
            MakeChapter(chapterNumber: 1, title: "Published", isPublished: true),
            MakeChapter(chapterNumber: 2, title: "Secret Draft", isPublished: false),
        ];

        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, chapters)
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ShowDrafts, false));

        cut.Markup.Should().Contain("Published",
            "published chapter must appear when ShowDrafts=false");
        cut.Markup.Should().NotContain("Secret Draft",
            "unpublished chapter must be hidden when ShowDrafts=false");
    }

    [Fact]
    public void ChapterList_ShowDraftsTrue_ShowsUnpublishedChapterWithDraftMarker()
    {
        IReadOnlyList<ChapterListEntryDto> chapters =
        [
            MakeChapter(chapterNumber: 1, title: "Draft Chapter", isPublished: false),
        ];

        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, chapters)
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ShowDrafts, true));

        cut.Markup.Should().Contain("Draft Chapter",
            "author-visible unpublished chapter must appear when ShowDrafts=true");
        cut.Markup.Should().Contain("Draft",
            "unpublished chapter must carry a 'Draft' marker when ShowDrafts=true");
    }

    [Fact]
    public void ChapterList_DraftRows_OpenTheEditorNotTheReadingPage()
    {
        // A draft has no reading page (Not Found), so its row and its alternates open the editor.
        IReadOnlyList<ChapterListEntryDto> chapters =
        [
            MakeChapter(chapterNumber: 1, title: "Live Chapter", isPublished: true),
            MakeChapter(chapterNumber: 2, title: "Draft Chapter", isPublished: false,
                alternates: [MakeAlt(versionOrder: 2)]),
        ];

        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, chapters)
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ShowDrafts, true));

        cut.Find($"a[href='/story/{StoryId}/1']").TextContent.Should().Contain("Live Chapter");
        cut.Find($"a[href='/story/{StoryId}/chapter/2/edit']").TextContent.Should().Contain("Draft Chapter");
        cut.FindAll($"a[href='/story/{StoryId}/chapter/2/2/edit']").Should().ContainSingle();
        cut.FindAll($"a[href^='/story/{StoryId}/2']").Should().BeEmpty(
            "no draft row may link to the reading URL, which answers Not Found for a draft");
    }

    [Fact]
    public void ChapterList_ShowDraftsTrue_PublishedChapterHasNoDraftMarker()
    {
        // A published chapter must NOT carry the Draft marker even when ShowDrafts=true.
        IReadOnlyList<ChapterListEntryDto> chapters =
        [
            MakeChapter(chapterNumber: 1, title: "Live Chapter", isPublished: true),
        ];

        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, chapters)
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ShowDrafts, true));

        // The markup will not contain a "Draft" label for this chapter.
        // We assert indirectly: the primary row is visible, but no "Draft" chip appears
        // beside the chapter number row for a published chapter.
        // bUnit renders all markup, so we check for the Draft text via structure —
        // the Draft span only appears inside the primary row when IsPublished=false.
        IElement primaryRow = cut.Find($"a[href='/story/{StoryId}/1']");
        primaryRow.QuerySelectorAll("span").Should()
            .NotContain(s => s.TextContent.Trim() == "Draft",
                "a published chapter's row must not carry a Draft marker even when ShowDrafts=true");
    }

    // ── Empty list ────────────────────────────────────────────────────────────────

    [Fact]
    public void ChapterList_EmptyList_ShowsNoChaptersMessage_AndNoChapterLinks()
    {
        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, [])
            .Add(c => c.StoryId, StoryId));

        cut.Markup.Should().Contain("No chapters yet",
            "an empty chapter list must show the 'No chapters yet.' message");
        cut.FindAll($"a[href^='/story/{StoryId}/']").Should().BeEmpty(
            "no chapter links must appear for an empty chapter list");
    }

    // ── Word-count display in rows ────────────────────────────────────────────────

    [Theory]
    [InlineData(500, "500 words")]
    [InlineData(2_000, "2K words")]
    [InlineData(1_500_000, "1.5M words")]
    public void ChapterList_WordCountDisplay_FormatsCorrectly(int wordCount, string expected)
    {
        IReadOnlyList<ChapterListEntryDto> chapters =
        [
            MakeChapter(chapterNumber: 1, wordCount: wordCount)
        ];

        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, chapters)
            .Add(c => c.StoryId, StoryId));

        cut.Markup.Should().Contain(expected,
            $"word count {wordCount} should display as '{expected}'");
    }

    // ── Mutation-sanity note ──────────────────────────────────────────────────────
    // If the ShowDrafts=false filter were removed (all chapters rendered unconditionally),
    //   ChapterList_ShowDraftsFalse_HidesUnpublishedChapter fails on the NotContain assertion.
    // If AltVersionLabel returned versionName only (removing the "Version N" fallback),
    //   ChapterList_AlternateWithNullVersionName_FallsBackToVersionN would fail.
    // If AlternateVersions links used /story/{StoryId}/{ChapterNumber} instead of appending
    //   /{VersionOrder}, all sub-row href assertions would fail.
    // (Verified manually by temporarily mutating the source; all three cause failures as described.)

    // ── WU45 — segmented stateful list (collapse, arcs, marks, New badge, fill bar) ──

    private static readonly DateTime Watermark = new(2026, 07, 01, 0, 0, 0, DateTimeKind.Utc);

    private static List<ChapterListEntryDto> ManyChapters(int count, int readThrough = 0) =>
        [.. Enumerable.Range(1, count).Select(n => MakeChapter(
            chapterNumber: n, title: $"Chapter {n}", isRead: n <= readThrough,
            readProgress: n <= readThrough ? 1f : 0f))];

    [Fact]
    public void Wu45_LongUnreadList_CollapsesMiddleBehindExpander()
    {
        // 12 chapters, default options (CollapseMinimum 10, Head 3, Tail 3) → 1..3 + 10..12
        // visible, 4..9 behind one "6 chapters hidden" expander.
        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, ManyChapters(12))
            .Add(c => c.StoryId, StoryId));

        cut.FindAll($"a[href='/story/{StoryId}/1']").Should().NotBeEmpty();
        cut.FindAll($"a[href='/story/{StoryId}/5']").Should().BeEmpty("chapter 5 is collapsed");
        cut.Find("button").TextContent.Should().Contain("6 chapters hidden");
    }

    [Fact]
    public void Wu45_Expander_Click_RevealsHiddenRows()
    {
        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, ManyChapters(12))
            .Add(c => c.StoryId, StoryId));

        IElement expander = cut.FindAll("button")
            .First(b => b.TextContent.Contains("hidden"));
        expander.Click();

        cut.FindAll($"a[href='/story/{StoryId}/5']").Should().NotBeEmpty(
            "revealing the run renders its hidden rows in place");
    }

    [Fact]
    public async Task ChaptersBroughtOut_StayOut_WhenAMarkMovesWhereTheirRunBegins()
    {
        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, ManyChapters(12))
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.CanMarkRead, true));
        int[] listed() => [.. Enumerable.Range(1, 12).Where(n => cut.FindAll($"a[href='/story/{StoryId}/{n}']").Count > 0)];
        async Task markAsync(int row) => await cut.FindAll("[aria-label='Mark read or unread']")[row].ClickAsync(new());
        await cut.FindAll("button").First(b => b.TextContent.Contains("6 chapters hidden")).ClickAsync(new());
        listed().Should().Equal(Enumerable.Range(1, 12));

        await markAsync(0);
        listed().Should().Equal(Enumerable.Range(2, 11), "only the chapter marked, which nobody brought out, folds away");
        await markAsync(4); // chapter 6, brought out
        listed().Should().Equal(Enumerable.Range(2, 11));
        await markAsync(4);
        listed().Should().Equal(Enumerable.Range(2, 11));
    }

    [Fact]
    public async Task AChapterMarkedRead_RightAfterAnOpenedReadRun_StaysOutWithIt()
    {
        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, ManyChapters(12, readThrough: 5))
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.CanMarkRead, true));
        await cut.FindAll("button").First(b => b.TextContent.Contains("5 read chapters hidden")).ClickAsync(new());

        await cut.FindAll("[aria-label='Mark read or unread']")[5].ClickAsync(new()); // chapter 6

        cut.FindAll("[aria-label='Mark read or unread']").Should().HaveCount(12, "nothing folds: 6 is out with 1 to 5");
    }

    [Fact]
    public void Wu45_ReadRun_ExpanderSaysReadChapters()
    {
        // 12 chapters, 1..8 read → the read run collapses with the "read chapters" label.
        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, ManyChapters(12, readThrough: 8))
            .Add(c => c.StoryId, StoryId));

        cut.FindAll("button").Should().Contain(b => b.TextContent.Contains("read chapters hidden"));
    }

    [Fact]
    public void Wu45_ProgressFillBar_RendersWidthFromReadProgress()
    {
        IReadOnlyList<ChapterListEntryDto> chapters =
            [MakeChapter(chapterNumber: 1, readProgress: 0.5f)];

        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, chapters)
            .Add(c => c.StoryId, StoryId));

        cut.Markup.Should().Contain("width:50%", "ReadProgress renders as the row's fill wash");
    }

    [Fact]
    public void Wu45_CanMarkReadFalse_NoToggleButtons()
    {
        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, (IReadOnlyList<ChapterListEntryDto>)[MakeChapter()])
            .Add(c => c.StoryId, StoryId));

        cut.FindAll("button[title='Mark read / unread']").Should().BeEmpty(
            "anonymous viewers get no manual-mark affordance");
    }

    [Fact]
    public void Wu45_ToggleRead_CallsDurableService_AndFlipsState()
    {
        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, (IReadOnlyList<ChapterListEntryDto>)[MakeChapter(chapterId: 555)])
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.CanMarkRead, true));

        cut.Find("button[title='Mark read / unread']").Click();

        _fakeReadMarks.SetChapterReadCalls.Should().ContainSingle()
            .Which.Should().Be((555, true));
        cut.Find("button[title='Mark read / unread']").GetAttribute("aria-pressed")
            .Should().Be("true", "the local overlay re-renders the row as read after the write");
    }

    [Fact]
    public void Wu45_MarkAll_NamesThePublishedChaptersTheListHolds()
    {
        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, [MakeChapter(1), MakeChapter(2), MakeChapter(3, isPublished: false)])
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.CanMarkRead, true));

        cut.FindAll("button").First(b => b.TextContent.Contains("Mark all read")).Click();
        cut.FindButton("Mark read").Click();

        _fakeReadMarks.SetAllCalls.Should().ContainSingle().Which.Should().BeEquivalentTo((StoryId, new[] { 101, 102 }, true));
    }

    [Theory]
    [InlineData("read", true)]
    [InlineData("unread", false)]
    public async Task MarkAll_AsksFirst_AndSetsTheMarks_OnlyOnceAgreedTo(string mark, bool isRead)
    {
        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, [MakeChapter(1, isRead: true), MakeChapter(2, readProgress: 0.4f)])
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.CanMarkRead, true));
        IEnumerable<bool> marks() => cut.FindAll("[aria-label='Mark read or unread']").Select(b => b.GetAttribute("aria-pressed") == "true");

        await cut.FindButton($"Mark all {mark}").ClickAsync(new());
        cut.Find("[role=dialog] p").TextContent.Should().Contain($"will be marked {mark},").And.Contain("how far you have read");
        await cut.FindButton("Cancel").ClickAsync(new());
        cut.FindAll("[role=dialog]").Should().BeEmpty();
        _fakeReadMarks.SetAllCalls.Should().BeEmpty();
        marks().Should().Equal(true, false);

        await cut.FindButton($"Mark all {mark}").ClickAsync(new());
        await cut.FindButton($"Mark {mark}").ClickAsync(new());
        cut.FindAll("[role=dialog]").Should().BeEmpty();
        _fakeReadMarks.SetAllCalls.Should().ContainSingle().Which.Should().BeEquivalentTo((StoryId, new[] { 101, 102 }, isRead));
        marks().Should().Equal(isRead, isRead);
    }

    [Fact]
    public void Wu45_ArcHeader_Renders_AndTogglesItsRows()
    {
        IReadOnlyList<StoryArcDto> arcs = [new(7, "Book 1", 1, 3)];
        IReadOnlyList<ChapterListEntryDto> chapters =
            [MakeChapter(1, "One"), MakeChapter(2, "Two"), MakeChapter(3, "Three")];

        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, chapters)
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.Arcs, arcs));

        IElement header = cut.FindAll("button").First(b => b.TextContent.Contains("Arc 1 — Book 1"));
        header.TextContent.Should().Contain("0/3 read");
        cut.FindAll($"a[href='/story/{StoryId}/2']").Should().NotBeEmpty(
            "the frontier arc starts expanded");

        header.Click();
        cut.FindAll($"a[href='/story/{StoryId}/2']").Should().BeEmpty(
            "collapsing the arc hides its rows (sticky header stays)");
    }

    [Fact]
    public void Wu45_NonFrontierArc_StartsCollapsed_HeaderSticky()
    {
        // Arc 1 fully read (frontier in arc 2) → arc 1 collapsed by default, header still shown.
        IReadOnlyList<StoryArcDto> arcs = [new(1, "Book 1", 1, 2), new(2, "Book 2", 3, 4)];
        IReadOnlyList<ChapterListEntryDto> chapters =
            [MakeChapter(1, isRead: true), MakeChapter(2, isRead: true),
             MakeChapter(3), MakeChapter(4)];

        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, chapters)
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.Arcs, arcs));

        cut.FindAll("button").Should().Contain(b => b.TextContent.Contains("Arc 1 — Book 1"),
            "arc headers are sticky even when every chapter in the arc is read");
        cut.FindAll($"a[href='/story/{StoryId}/1']").Should().BeEmpty("read arc starts collapsed");
        cut.FindAll($"a[href='/story/{StoryId}/3']").Should().NotBeEmpty("frontier arc expanded");
    }

    [Fact]
    public void Wu45_NewBadge_OnFreshChapterAtFrontier()
    {
        IReadOnlyList<ChapterListEntryDto> chapters =
            [MakeChapter(1, isRead: true, publishDate: Watermark.AddDays(-5)),
             MakeChapter(2, publishDate: Watermark.AddDays(1))];

        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, chapters)
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ViewerWatermarkUtc, (DateTime?)Watermark));

        cut.Markup.Should().Contain(">New<", "post-watermark chapter with a read chain badges New");
    }

    [Fact]
    public async Task AMarkOnAChapterSinceGone_WhoseReloadFails_KeepsBothMessages()
    {
        _fakeReadMarks.ChapterRefusal = new KeyNotFoundException();
        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, [MakeChapter(chapterNumber: 1)])
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.CanMarkRead, true)
            .Add(c => c.OnStale, () => throw new SessionExpiredException()));

        await cut.Find("[aria-label='Mark read or unread']").ClickAsync(new());

        cut.Find("[role=alert]").TextContent.Should()
            .Contain(ExceptionPresenter.NotFoundMessage).And.Contain(new SessionExpiredException().Message);
        cut.SignInLinks().Should().Be(1);
    }

    [Theory]
    [InlineData("Mark all read")]
    [InlineData("")] // the row's own button
    public async Task AMarkAsRead_WhoseHostCannotReadTheStateAgain_IsStillShownAsSaved(string button)
    {
        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, [MakeChapter()])
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.CanMarkRead, true)
            .Add(c => c.OnMarkedRead, () => throw new TimeoutException()));

        await cut.FindButton(button).ClickAsync(new());
        if (button != "") await cut.FindButton("Mark read").ClickAsync(new());

        cut.Find("[role=alert]").TextContent.Should()
            .Contain("The mark was saved, but the story's buttons on this page are out of date. Something went wrong on our end. Reload");
        cut.Find("[aria-label='Mark read or unread']").GetAttribute("aria-pressed").Should().Be("true");
        cut.FindAll("button:disabled").Should().BeEmpty();
    }

    [Fact]
    public async Task OnlyAnAcceptedMarkAsRead_IsRaised()
    {
        int raised = 0;
        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, [MakeChapter(isRead: true)])
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.CanMarkRead, true)
            .Add(c => c.OnMarkedRead, () => raised++));

        await cut.Find("[aria-label='Mark read or unread']").ClickAsync(new());
        await cut.FindButton("Mark all unread").ClickAsync(new());
        await cut.FindButton("Mark unread").ClickAsync(new());
        _fakeReadMarks.ChapterRefusal = new SessionExpiredException();
        await cut.Find("[aria-label='Mark read or unread']").ClickAsync(new());

        raised.Should().Be(0);
    }

    [Fact]
    public void Wu45_DownloadMenu_LinksToChapterExportEndpoint_PublishedOnly()
    {
        IReadOnlyList<ChapterListEntryDto> chapters =
            [MakeChapter(chapterNumber: 1), MakeChapter(chapterNumber: 2, isPublished: false)];

        IRenderedComponent<ChapterList> cut = Render<ChapterList>(p => p
            .Add(c => c.Chapters, chapters)
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ShowDrafts, true));

        cut.FindAll($"a[href='/api/stories/{StoryId}/chapters/1/export/epub']").Should().NotBeEmpty();
        cut.FindAll($"a[href^='/api/stories/{StoryId}/chapters/2/export/']").Should().BeEmpty(
            "drafts have no download menu");
    }
}
