using System.Reflection;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="StoryChapterImport"/>'s delimiter picker (mode 4, the re-split). Found by the
/// WU-ParityAndRemaining browser pass (2026-10-13): the re-split was a synchronous service call, which
/// on WASM blocked on an HTTP request and crashed the story editor ("Cannot wait on monitors on this
/// runtime"), and nothing caught a refused re-split on either phase. The handler now awaits
/// <see cref="IContentImportService.ResplitAsync"/>, disables the picker until the answer lands, and
/// shows a refusal while keeping the drafts on screen. Also when it asks before another pick takes the place of its review.
/// <para>The WASM runtime's refusal itself is invisible to every tier (they run on the multi-threaded
/// runtime, where a blocking wait succeeds); the async interface is the guard, and these tests pin the
/// component's side of it. Tier: RazorComponents (bUnit).</para>
/// </summary>
public class StoryChapterImportTests : BunitContext
{
    private readonly FakeImportService _import = new();

    public StoryChapterImportTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddSingleton<IContentImportService>(_import);
        Services.AddSingleton(DispatchProxy.Create<IChapterWriteService, ChapterEditorPageTakedownTests.UnexpectedCall>());
    }

    [Fact]
    public void ChangingTheDelimiter_AwaitsTheResplit_AndShowsItsDrafts()
    {
        TaskCompletionSource<IReadOnlyList<ImportedChapterDraft>> pending = new();
        _import.Resplit = (_, _) => pending.Task;
        IRenderedComponent<StoryChapterImport> cut = RenderWithParsedDocument();

        cut.Find("#chapter-import-split-strategy").Change(nameof(SplitStrategy.ChapterTextPattern));

        // In flight: the picker is disabled and the suggested split is still on screen.
        cut.Find("#chapter-import-split-strategy").HasAttribute("disabled").Should().BeTrue();
        _import.LastStrategy.Should().Be(SplitStrategy.ChapterTextPattern);
        TitlesOnScreen(cut).Should().Equal("Part One", "Part Two");

        pending.SetResult([Draft("Chapter 1"), Draft("Chapter 2"), Draft("Chapter 3")]);

        cut.WaitForAssertion(() =>
            TitlesOnScreen(cut).Should().Equal("Chapter 1", "Chapter 2", "Chapter 3"));
        cut.Find("#chapter-import-split-strategy").HasAttribute("disabled").Should().BeFalse();
    }

    [Fact]
    public void ARefusedResplit_ShowsItsMessage_AndKeepsTheDraftsOnScreen()
    {
        _import.Resplit = (_, _) => throw new ImportException("That split would make more than 500 chapters.");
        IRenderedComponent<StoryChapterImport> cut = RenderWithParsedDocument();

        cut.Find("#chapter-import-split-strategy").Change(nameof(SplitStrategy.ChapterTextPattern));

        cut.Find("[role=alert]").TextContent.Should().Contain("That split would make more than 500 chapters.");
        TitlesOnScreen(cut).Should().Equal("Part One", "Part Two");
        cut.Find("#chapter-import-split-strategy").HasAttribute("disabled").Should().BeFalse();
    }

    // Another split, another kind or another file put a new review, or none, in the place of the one whose titles were typed.
    public static TheoryData<string> Picks => new("split", "kind", "file");

    [Theory]
    [MemberData(nameof(Picks))]
    public void AnotherPick_AsksBeforeItTakesThePlaceOfAReviewThatHoldsAChange(string pick)
    {
        Action<IRenderedComponent<StoryChapterImport>>[] changes =
        [
            cut => TypeTitle(cut, "Typed"),
            cut => cut.FindButton("Merge into previous").Click(),
            cut => cut.Find("button[aria-label='Move down']").Click(),
            cut => cut.FindButton("Remove").Click(),
        ];
        foreach (Action<IRenderedComponent<StoryChapterImport>> change in changes)
        {
            IRenderedComponent<StoryChapterImport> cut = RenderWithParsedDocument();
            change(cut);
            string?[] titles = [.. TitlesOnScreen(cut)];

            Pick(cut, pick);
            cut.Find("[role=dialog] p").TextContent.Should().Be("Your changes to the chapters of this import, their titles included, will be lost.");
            cut.FindButton("Keep editing").Click();
            cut.FindAll("[role=dialog]").Should().BeEmpty();
            TitlesOnScreen(cut).Should().Equal(titles);
            ShowsWhatTheReviewWasMadeWith(cut);

            Pick(cut, pick);
            cut.FindButton("Discard").Click();
            cut.FindAll("[role=dialog]").Should().BeEmpty();
            TitlesOnScreen(cut).Should().Equal(pick switch { "split" => ["Whole"], "kind" => [], _ => ["Part One", "Part Two"] });
        }
    }

    [Theory]
    [MemberData(nameof(Picks))]
    public void AReviewWithNothingToLose_MakesWayAtOnce(string pick)
    {
        Action<IRenderedComponent<StoryChapterImport>>[] untouched =
        [
            _ => { },
            cut => { TypeTitle(cut, "Typed"); TypeTitle(cut, "Part One"); },
            cut => { cut.FindButton("Remove").Click(); cut.FindButton("Remove").Click(); },
        ];
        foreach (Action<IRenderedComponent<StoryChapterImport>> leave in untouched)
        {
            IRenderedComponent<StoryChapterImport> cut = RenderWithParsedDocument();
            leave(cut);

            Pick(cut, pick);

            cut.FindAll("[role=dialog]").Should().BeEmpty();
            TitlesOnScreen(cut).Should().Equal(pick switch { "split" => ["Whole"], "kind" => [], _ => ["Part One", "Part Two"] });
        }
    }

    // On a circuit a second pick can come before the browser shows the question about the first.
    [Fact]
    public void KeepingTheReview_PutsEveryPickBack()
    {
        IRenderedComponent<StoryChapterImport> cut = RenderWithParsedDocument();
        TypeTitle(cut, "Typed");
        Pick(cut, "split");
        Pick(cut, "kind");
        cut.FindAll("input[name=import-mode]")[0].Change(true);

        cut.FindButton("Keep editing").Click();

        TitlesOnScreen(cut).Should().Equal("Typed", "Part Two");
        ShowsWhatTheReviewWasMadeWith(cut);
    }

    [Fact]
    public void AReviewGivenUpForAnotherSplit_TakesNoTyping_AndIsBackWhereThatIsRefused()
    {
        TaskCompletionSource<IReadOnlyList<ImportedChapterDraft>> pending = new();
        _import.Resplit = (_, _) => pending.Task;
        IRenderedComponent<StoryChapterImport> cut = RenderWithParsedDocument();
        TypeTitle(cut, "Typed");
        Pick(cut, "split");
        cut.FindButton("Discard").Click();
        cut.Find("input[aria-label='Chapter title']").Closest("[inert]").Should().NotBeNull("what is typed now would go with the answer");
        cut.FindComponent<ImportReviewPanel>().FindAll("button").Last().HasAttribute("disabled").Should().BeTrue();

        pending.SetException(new ImportException("That split would make more than 500 chapters."));

        cut.WaitForAssertion(() => cut.Find("input[aria-label='Chapter title']").Closest("[inert]").Should().BeNull());
        TitlesOnScreen(cut).Should().Equal("Typed", "Part Two");
        ShowsWhatTheReviewWasMadeWith(cut);
    }

    [Fact]
    public void AnotherKindPickedWhileTheTextIsSplitAnew_IsNotAskedAboutAgain()
    {
        _import.Resplit = (_, _) => new TaskCompletionSource<IReadOnlyList<ImportedChapterDraft>>().Task;
        IRenderedComponent<StoryChapterImport> cut = RenderWithParsedDocument();
        TypeTitle(cut, "Typed");
        Pick(cut, "split");
        cut.FindButton("Discard").Click();

        Pick(cut, "kind");

        cut.FindAll("[role=dialog]").Should().BeEmpty();
        TitlesOnScreen(cut).Should().BeEmpty();
    }

    [Fact]
    public void AReviewClosedAndOpenedAgain_HoldsWhatWasTyped()
    {
        IRenderedComponent<StoryChapterImport> cut = RenderWithParsedDocument();
        TypeTitle(cut, "Typed");

        cut.Find("section > button").Click();
        cut.Find("section > div").HasAttribute("hidden").Should().BeTrue();
        cut.Find("section > button").Click();

        cut.Find("section > div").HasAttribute("hidden").Should().BeFalse();
        TitlesOnScreen(cut).Should().Equal("Typed", "Part Two");
    }

    // Its Import was pressed before the browser showed the question.
    [Fact]
    public void AReviewBeingImported_IsNotAskedAboutAnyMore()
    {
        Services.AddSingleton(ScriptedProxy.Create<IChapterWriteService>(out ScriptedProxy script));
        script.On(nameof(IChapterWriteService.CreateImportedChaptersAsync), _ => Task.FromException<int>(new SessionExpiredException()));
        IRenderedComponent<StoryChapterImport> cut = RenderWithParsedDocument();
        TypeTitle(cut, "Typed");
        Pick(cut, "kind");

        cut.FindComponent<ImportReviewPanel>().FindAll("button").Last().Click();

        cut.FindAll("[role=dialog]").Should().BeEmpty();
        TitlesOnScreen(cut).Should().Equal("Typed", "Part Two");
        ShowsWhatTheReviewWasMadeWith(cut);
    }

    [Fact]
    public void APickMadeWhileTheReviewIsImported_IsAskedAboutUntilItsChaptersAreCreated()
    {
        TaskCompletionSource<int> answer = new();
        Services.AddSingleton(ScriptedProxy.Create<IChapterWriteService>(out ScriptedProxy script));
        script.On(nameof(IChapterWriteService.CreateImportedChaptersAsync), _ => answer.Task);
        IRenderedComponent<StoryChapterImport> cut = RenderWithParsedDocument();
        TypeTitle(cut, "Typed");
        cut.FindComponent<ImportReviewPanel>().FindAll("button").Last().Click();

        Pick(cut, "kind");
        cut.FindAll("[role=dialog]").Should().ContainSingle("a refusal would leave the titles nowhere");
        answer.SetResult(2);

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("2 chapters created"));
        cut.FindAll("[role=dialog]").Should().BeEmpty();
    }

    private static void Pick(IRenderedComponent<StoryChapterImport> cut, string pick)
    {
        switch (pick)
        {
            case "split":
                cut.Find("#chapter-import-split-strategy").Change(nameof(SplitStrategy.None));
                break;
            case "kind":
                cut.FindAll("input[name=import-mode]")[2].Change(true);
                break;
            default:
                cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("# Part One\n", "another.md"));
                break;
        }
    }

    private static void TypeTitle(IRenderedComponent<StoryChapterImport> cut, string title) =>
        cut.Find("input[aria-label='Chapter title']").Change(title);

    private static void ShowsWhatTheReviewWasMadeWith(IRenderedComponent<StoryChapterImport> cut)
    {
        cut.Find("#chapter-import-split-strategy").GetAttribute("value").Should().Be(nameof(SplitStrategy.TopHeading));
        cut.FindAll("input[name=import-mode]").Select(i => i.HasAttribute("checked")).Should().Equal(false, true, false);
    }

    [Fact]
    public void AParseTheLimiterRefuses_EndsReading_AndShowsAMessage()
    {
        // On WASM the ImportParse limiter's plain-text 429 is an HttpRequestException, which used to
        // escape the handler and leave the panel on "Reading…".
        _import.ParseFailure = new HttpRequestException("429", null, System.Net.HttpStatusCode.TooManyRequests);
        IRenderedComponent<StoryChapterImport> cut = Render<StoryChapterImport>(p => p.Add(c => c.StoryId, 13));
        cut.FindAll("button").First(b => b.TextContent.Contains("Import chapters")).Click();

        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("# Part One\n", "story.md"));

        cut.WaitForAssertion(() =>
            cut.Find("[role=alert]").TextContent.Should().Contain(ExceptionPresenter.GenericMessage));
        cut.Markup.Should().NotContain("Reading…");
    }

    [Fact]
    public void ACommit_TellsThePageBeforeItIsSent_AndOnceItIsStored()
    {
        List<string> calls = [];
        Services.AddSingleton(ScriptedProxy.Create<IChapterWriteService>(out ScriptedProxy script));
        script.On(nameof(IChapterWriteService.CreateImportedChaptersAsync), args =>
        {
            calls.Add($"create {SentTitles(args)}");
            return Task.FromResult(2);
        });
        IRenderedComponent<StoryChapterImport> cut = RenderWithParsedDocument(p => p
            .Add(c => c.OnChaptersImporting, () => calls.Add("importing"))
            .Add(c => c.OnChaptersImported, count => calls.Add($"imported {count}")));

        cut.FindComponent<ImportReviewPanel>().FindAll("button").Last().Click();

        calls.Should().Equal("importing", "create Part One, Part Two", "imported 2");
    }

    [Fact]
    public void ARefusedCommit_KeepsEveryChapterOnOffer_AndTheNextPressSendsThemAllAgain()
    {
        List<string> sent = [];
        Services.AddSingleton(ScriptedProxy.Create<IChapterWriteService>(out ScriptedProxy script));
        script.On(nameof(IChapterWriteService.CreateImportedChaptersAsync), args =>
        {
            sent.Add(SentTitles(args));
            return sent.Count == 1
                ? Task.FromException<int>(new WriteRateLimitExceededException(WriteActionKind.ContentCreate, TimeSpan.FromSeconds(42)))
                : Task.FromResult(2);
        });
        IRenderedComponent<StoryChapterImport> cut = RenderWithParsedDocument();

        cut.FindComponent<ImportReviewPanel>().FindAll("button").Last().Click();
        cut.Find("[role=alert]").TextContent.Should().Contain("42 seconds");
        TitlesOnScreen(cut).Should().Equal("Part One", "Part Two");
        cut.FindComponent<ImportReviewPanel>().FindAll("button").Last().Click();

        sent.Should().Equal("Part One, Part Two", "Part One, Part Two");
        cut.FindAll("[role=alert]").Should().BeEmpty();
        cut.Markup.Should().Contain("2 chapters created");
    }

    [Fact]
    public async Task ACommitPressedAgain_IsSentOnce_WhetherItIsOnItsWayOrDone()
    {
        TaskCompletionSource<int> answer = new();
        int sent = 0;
        Services.AddSingleton(ScriptedProxy.Create<IChapterWriteService>(out ScriptedProxy script));
        script.On(nameof(IChapterWriteService.CreateImportedChaptersAsync), _ => ++sent == 1 ? answer.Task : Task.FromResult(2));
        IRenderedComponent<StoryChapterImport> cut = RenderWithParsedDocument();
        EventCallback<IReadOnlyList<ImportedChapterDraft>> commit = cut.FindComponent<ImportReviewPanel>().Instance.OnCommit;
        Task press() => cut.InvokeAsync(() => commit.InvokeAsync([Draft("Part One"), Draft("Part Two")]));

        Task pressed = press();
        await press();
        await cut.InvokeAsync(() => answer.SetResult(2));
        await pressed;
        await press();

        sent.Should().Be(1);
        cut.Markup.Should().Contain("2 chapters created");
    }

    private IRenderedComponent<StoryChapterImport> RenderWithParsedDocument(
        Action<ComponentParameterCollectionBuilder<StoryChapterImport>>? parameters = null)
    {
        IRenderedComponent<StoryChapterImport> cut = Render<StoryChapterImport>(p =>
        {
            p.Add(c => c.StoryId, 13);
            parameters?.Invoke(p);
        });
        cut.FindAll("button").First(b => b.TextContent.Contains("Import chapters")).Click();
        cut.FindComponent<InputFile>().UploadFiles(
            InputFileContent.CreateFromText("# Part One\n\nChapter 1\n\nText.\n", "story.md"));
        cut.WaitForAssertion(() => TitlesOnScreen(cut).Should().Equal("Part One", "Part Two"));
        return cut;
    }

    private static IEnumerable<string?> TitlesOnScreen(IRenderedComponent<StoryChapterImport> cut) =>
        cut.FindAll("input[aria-label='Chapter title']").Select(i => i.GetAttribute("value"));

    private static string SentTitles(object?[] args) =>
        string.Join(", ", args.OfType<ImportChaptersDto>().Single().Drafts.Select(d => d.Title));

    private static ImportedChapterDraft Draft(string title) => new(title, "<p>Text.</p>", 1, []);

    private sealed class FakeImportService : IContentImportService
    {
        public Func<ImportParseResult, SplitStrategy, Task<IReadOnlyList<ImportedChapterDraft>>> Resplit { get; set; }
            = (_, _) => Task.FromResult<IReadOnlyList<ImportedChapterDraft>>([Draft("Whole")]);

        public SplitStrategy? LastStrategy { get; private set; }

        /// <summary>Thrown by every parse, if set.</summary>
        public Exception? ParseFailure { get; set; }

        public Task<ImportParseResult> ParseDocumentAsync(Stream file, string fileName, ImportFormat format) =>
            ParseFailure is not null ? Task.FromException<ImportParseResult>(ParseFailure) : Task.FromResult(new ImportParseResult(
                NormalizedHtml: "<h2>Part One</h2><p>Chapter 1</p><p>Text.</p>",
                SuggestedStrategy: SplitStrategy.TopHeading,
                AvailableStrategies: [SplitStrategy.None, SplitStrategy.TopHeading, SplitStrategy.ChapterTextPattern],
                Drafts: [Draft("Part One"), Draft("Part Two")],
                Warnings: []));

        public Task<IReadOnlyList<ImportedChapterDraft>> ResplitAsync(ImportParseResult parsed, SplitStrategy strategy)
        {
            LastStrategy = strategy;
            return Resplit(parsed, strategy);
        }

        public Task<ImportedChapterDraft> ParseSingleAsync(Stream file, string fileName, ImportFormat format) =>
            throw new NotSupportedException();

        public Task<ImportParseResult> ParseEpubAsync(Stream file) => throw new NotSupportedException();
    }
}
