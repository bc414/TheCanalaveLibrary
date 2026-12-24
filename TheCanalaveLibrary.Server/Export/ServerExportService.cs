using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Story export (WU38c). Composes the existing read services — so the content-rating
/// master filter is the only permission gate ("export = what you can read",
/// layer2-services.md §"Export &amp; Import") — normalizes to <see cref="StoryExportModel"/>, and
/// dispatches to the per-format writer. Writers are pure static functions over the model; adding a
/// format = one <see cref="ExportFormat"/> value + one writer + one arm here.
/// </summary>
public class ServerExportService(
    IStoryReadService storyReadService,
    IChapterReadService chapterReadService,
    IPublicUrlProvider publicUrls) : IExportService
{
    public async Task<StoryExportResult?> ExportStoryAsync(int storyId, ExportFormat format)
    {
        StoryDetailsDTO? story = await storyReadService.GetStoryByIdAsync(storyId);
        if (story is null)
        {
            return null; // not found, or filtered out by the viewer's content-rating ceiling
        }

        StoryExportModel model =
            ToModel(story, storyId, await chapterReadService.GetChaptersForExportAsync(storyId));
        return WriteAs(model, format, SlugFor(model));
    }

    public async Task<StoryExportResult?> ExportChapterAsync(
        int storyId, int chapterNumber, ExportFormat format)
    {
        StoryDetailsDTO? story = await storyReadService.GetStoryByIdAsync(storyId);
        if (story is null)
        {
            return null; // not found, or filtered out by the viewer's content-rating ceiling
        }

        // Reuses the story export query (published + ceiling-filtered), narrowed to one chapter —
        // an unpublished/nonexistent/over-ceiling chapter is simply absent here → 404.
        IReadOnlyList<ChapterExportDto> chapters =
            await chapterReadService.GetChaptersForExportAsync(storyId);
        ChapterExportDto? chapter = chapters.FirstOrDefault(c => c.ChapterNumber == chapterNumber);
        if (chapter is null)
        {
            return null;
        }

        StoryExportModel model = ToModel(story, storyId, [chapter]);
        return WriteAs(model, format, $"{SlugFor(model)}-ch{chapterNumber}");
    }

    private StoryExportModel ToModel(
        StoryDetailsDTO story, int storyId, IReadOnlyList<ChapterExportDto> chapters)
    {
        string siteUrl = publicUrls.AbsolutePageUrl("");
        return new StoryExportModel(
            storyId,
            story.StoryTitle ?? "Untitled",
            story.AuthorName ?? "Unknown",
            story.Rating,
            ExportDom.WithSiteLinks(story.LongDescription, siteUrl),
            story.PublishDate,
            story.LastUpdatedDate,
            [.. chapters.Select(chapter => chapter with
            {
                HtmlContent = ExportDom.WithSiteLinks(chapter.HtmlContent, siteUrl),
                TopAuthorsNote = ExportDom.WithSiteLinks(chapter.TopAuthorsNote, siteUrl),
                BottomAuthorsNote = ExportDom.WithSiteLinks(chapter.BottomAuthorsNote, siteUrl)
            })]);
    }

    private static string SlugFor(StoryExportModel model)
    {
        string slug = StorySlug.Slugify(model.Title);
        return slug.Length == 0 ? $"story-{model.StoryId}" : slug;
    }

    // One dispatch for both granularities — the writers are pure functions over the model, so a
    // single-chapter model exports through the identical code path (WU45).
    private static StoryExportResult WriteAs(StoryExportModel model, ExportFormat format, string slug)
    {
        return format switch
        {
            ExportFormat.Epub => new StoryExportResult(
                EpubWriter.Write(model), "application/epub+zip", slug + ".epub"),
            ExportFormat.Pdf => new StoryExportResult(
                PdfWriter.Write(model), "application/pdf", slug + ".pdf"),
            ExportFormat.Html => new StoryExportResult(
                HtmlWriter.Write(model), "text/html", slug + ".html"),
            ExportFormat.Txt => new StoryExportResult(
                TxtWriter.Write(model), "text/plain", slug + ".txt"),
            ExportFormat.Markdown => new StoryExportResult(
                MarkdownWriter.Write(model), "text/markdown", slug + ".md"),
            ExportFormat.Docx => new StoryExportResult(
                DocxWriter.Write(model),
                "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                slug + ".docx"),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown export format.")
        };
    }
}
