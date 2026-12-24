using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Integration tests for the bulk-import commit path (WU38d): parsed drafts →
/// <c>CreateImportedChaptersAsync</c> (what <c>StoryChapterImport</c> calls on commit) → unpublished
/// chapters with server-assigned numbers and real word counts, all of them or none. Uses a real EPUB generated
/// by the WU38c writer — the whole export→import→commit chain against a real Postgres. The commit goes through
/// the WASM client, so its request and its refusals cross the wire. The one throttle charge is
/// <c>WriteThrottleTests</c>'. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class ImportCommitTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _storyId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        int authorId = await SeedUserAsync();
        SetActiveUser(authorId);
        _storyId = await SeedStoryAsync(authorId);
    }

    [Fact]
    public async Task EpubDrafts_CommitAsUnpublishedChapters_InOrder_WithWordCounts()
    {
        // A real EPUB from the WU38c writer (round-trip fixture strategy — no binary test assets).
        byte[] epub = EpubWriter.Write(new StoryExportModel(
            StoryId: 1, Title: "Migrating Story", AuthorName: "Someone", Rating: Rating.E,
            LongDescriptionHtml: null,
            PublishDate: DateTime.UtcNow, LastUpdatedDate: DateTime.UtcNow,
            Chapters:
            [
                new ChapterExportDto(1, "First Steps", "<p>Opening chapter with <strong>bold</strong> words.</p>", null, null),
                new ChapterExportDto(2, "The Journey", "<p>Second chapter of the migration.</p>", null, null)
            ]));

        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IContentImportService import = scope.ServiceProvider.GetRequiredService<IContentImportService>();
        ImportParseResult parsed = await import.ParseEpubAsync(new MemoryStream(epub));

        // The author drops the title page in review and commits the two real chapters.
        int created = await CommitAsync([.. parsed.Drafts.Where(d => d.Title?.StartsWith("Chapter") == true)]);

        created.Should().Be(2);
        IReadOnlyList<ChapterListEntryDto> chapters = await ChaptersAsync();
        chapters.Select(c => c.Title).Should().Equal("Chapter 1: First Steps", "Chapter 2: The Journey");
        chapters.Should().OnlyContain(c => !c.IsPublished,
            "imported chapters are drafts — publish → approval flow is untouched");
        chapters.Should().OnlyContain(c => c.WordCount > 0,
            "word counts are computed server-side from the sanitized import HTML");
    }

    [Fact]
    public async Task ALongImport_IsStoredWhole_AfterTheChaptersAlreadyThere()
    {
        await CommitAsync([Draft("Already here")]);

        int created = await CommitAsync([Draft("One"), Draft("Two"), Draft(null), Draft("Empty", ""), Draft("Five"), Draft("Six"), Draft("Seven"), Draft("Eight")]);

        created.Should().Be(7, "a draft with no words is left out");
        (await ChaptersAsync()).Select(c => (c.ChapterNumber, c.Title)).Should().Equal(
            (1, "Already here"), (2, "One"), (3, "Two"), (4, "Chapter 4"), (5, "Five"), (6, "Six"), (7, "Seven"), (8, "Eight"));
    }

    [Fact]
    public async Task ADraftThatCannotBeSaved_StoresNone_AndIsNamedByItsPlace_SoTheCorrectedImportStoresEachOnce()
    {
        ImportedChapterDraft[] drafts = [Draft("One"), Draft("Empty", ""), Draft(new string('x', 256)), Draft("Four")];

        (await FluentActions.Awaiting(() => CommitAsync(drafts)).Should().ThrowAsync<ChapterValidationException>())
            .Which.Errors.Should().ContainSingle().Which.Should().StartWith("Number 3 on the list:");
        (await ChaptersAsync()).Should().BeEmpty();

        drafts[2] = Draft("Three");
        await CommitAsync(drafts);
        (await ChaptersAsync()).Select(c => c.Title).Should().Equal("One", "Three", "Four");
    }

    [Fact]
    public async Task AnImportPastTheCap_OrIntoAnothersStory_StoresNothing()
    {
        await FluentActions.Awaiting(() => CommitAsync([.. Enumerable.Repeat(Draft(null), ImportLimits.MaxChaptersPerImport + 1)]))
            .Should().ThrowAsync<ChapterValidationException>();

        SetActiveUser(await SeedUserAsync("other"));
        await FluentActions.Awaiting(() => CommitAsync([Draft("Not mine")])).Should().ThrowAsync<UnauthorizedAccessException>();

        (await ChaptersAsync()).Should().BeEmpty();
    }

    private static ImportedChapterDraft Draft(string? title, string html = "<p>Some words.</p>") =>
        new(title, html, ChapterText.CountWords(html), []);

    private Task<int> CommitAsync(IReadOnlyList<ImportedChapterDraft> drafts) =>
        new ClientChapterWriteService(Factory.CreateClient()).CreateImportedChaptersAsync(new ImportChaptersDto(_storyId, drafts));

    private async Task<IReadOnlyList<ChapterListEntryDto>> ChaptersAsync()
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IChapterReadService>().GetChapterListAsync(_storyId);
    }
}
