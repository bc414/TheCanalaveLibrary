using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="ChapterEditorPage"/>'s secondary handlers (import-as-version, publish, set primary, add
/// version) clear the form's server error before they try (the WU-ErrorHandling2 follow-up, built by
/// WU-TrackerFixes 2026-10-13; this test added by its review fixes). Before, they appended without
/// clearing, so an earlier failure stayed on screen after a success. Publish stands for the four: each
/// calls <c>ClearServerErrors()</c> the same way. Also the load: a refused story or chapter edit read
/// renders the forbidden state or the refusal in place of the editor. And where a save lands: the reading
/// page answers not found for an unpublished chapter, so a draft's save returns to the story's editor.
/// Tier: RazorComponents (bUnit).
/// </summary>
public class ChapterEditorPageErrorTests : BunitContext
{
    private const int StoryId = 7;
    private const int ChapterId = 5;
    private const long ContentId = 100;

    private readonly FakeStoryReadService _reads = new()
    {
        EditDto = new StoryEditDTO
        {
            StoryId = StoryId, Title = "A story", Rating = Rating.E, StoryStatusId = StoryStatusEnum.InProgress,
        },
    };

    private Exception? _publishException;
    private Exception? _chapterReadFailure;
    private bool _published;
    private readonly List<(int ChapterId, bool Publish)> _publishCalls = [];
    private CreateChapterDto? _addedVersion;
    private Rating _storyRating = Rating.E;
    private Rating? _rawRating;

    public ChapterEditorPageErrorTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddSingleton<IStoryReadService>(_reads);

        IChapterWriteService chapters = ScriptedProxy.Create<IChapterWriteService>(out ScriptedProxy script);
        script
            .On(nameof(IChapterWriteService.GetChapterVersionsAsync), _ => Task.FromResult<IReadOnlyList<ChapterVersionDto>>(
                _addedVersion is null
                    ? [new ChapterVersionDto(ContentId, VersionOrder: 1, VersionName: null, Rating: null, WordCount: 3, IsPrimary: true)]
                    : [new ChapterVersionDto(ContentId, VersionOrder: 1, VersionName: null, Rating: null, WordCount: 3, IsPrimary: true),
                       new ChapterVersionDto(ContentId + 1, VersionOrder: 2, VersionName: null, Rating: null, WordCount: 3, IsPrimary: false)]))
            .On(nameof(IChapterWriteService.AddAlternateVersionAsync), args =>
            {
                _addedVersion = (CreateChapterDto)args[1]!;
                return Task.FromResult(ContentId + 1);
            })
            .On(nameof(IChapterWriteService.GetChapterForEditAsync), _ => _chapterReadFailure is not null
                ? Task.FromException<ChapterReadingDto?>(_chapterReadFailure)
                : Task.FromResult<ChapterReadingDto?>(new ChapterReadingDto(ChapterId, StoryId, ChapterNumber: 1, "Chapter one", "<p>Text.</p>", null, null,
                    WordCount: 3, _rawRating ?? _storyRating, AuthorId: null, "Author", VersionOrder: 1, VersionName: null, PublishDate: null,
                    PreviousChapterNumber: null, NextChapterNumber: null, StoryRating: _storyRating, RawRating: _rawRating)))
            .On(nameof(IChapterWriteService.GetChapterTocAsync), _ => Task.FromResult<IReadOnlyList<ChapterTocEntryDto>>(
                [new ChapterTocEntryDto(1, "Chapter one", 3, IsPublished: _published, HasAlternateVersions: false)]))
            .On(nameof(IChapterWriteService.UpdateChapterContentAsync), _ => Task.CompletedTask)
            .On(nameof(IChapterWriteService.SetPublishedAsync), args =>
            {
                _publishCalls.Add(((int)args[0]!, (bool)args[1]!));
                return _publishException is null ? Task.CompletedTask : Task.FromException(_publishException);
            });
        Services.AddSingleton(chapters);

        Services.AddScoped<DeviceStore>();
        Services.AddSingleton<IToastService>(new ToastService());
        ComponentFactories.AddStub<ChapterFileImport>(); // the form's file import, with a service of its own
    }

    [Fact]
    public async Task Publish_AfterAFailedAttempt_ClearsTheEarlierFailure()
    {
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));

        _publishException = new SessionExpiredException();
        await cut.FindButton("Publish").ClickAsync(new MouseEventArgs());

        cut.Markup.Should().Contain("session has expired");
        cut.SignInLinks().Should().Be(1);

        _publishException = null;
        await cut.FindButton("Publish").ClickAsync(new MouseEventArgs());

        _publishCalls.Should().Equal((ChapterId, true), (ChapterId, true));
        cut.Markup.Should().Contain("Published");
        cut.Markup.Should().NotContain("session has expired", "a success clears the earlier failure");
        cut.SignInLinks().Should().Be(0);
    }

    // The story's edit read ran outside the load's try, so its refusals reached the page boundary.

    [Fact]
    public void ANonAuthorsStoryRead_RendersTheForbiddenState()
    {
        _reads.EditFailure = new UnauthorizedAccessException("You must be the author of this story.");

        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));

        cut.Markup.Should().Contain("You don't have permission to edit this chapter.");
        cut.FindAll("form").Should().BeEmpty();
    }

    [Fact]
    public void AnExpiredSessionsStoryRead_OffersSignIn_InPlaceOfTheEditor()
    {
        _reads.EditFailure = new SessionExpiredException();

        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));

        cut.Markup.Should().Contain("session has expired");
        cut.SignInLinks().Should().Be(1);
        cut.FindAll("form").Should().BeEmpty();
    }

    [Fact]
    public void AnExpiredSessionsChapterRead_OffersSignIn_InPlaceOfTheEditor()
    {
        _chapterReadFailure = new SessionExpiredException();

        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));

        cut.Markup.Should().Contain("session has expired");
        cut.SignInLinks().Should().Be(1);
        cut.FindAll("form").Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, "http://localhost/story/7/edit")]
    [InlineData(true, "http://localhost/story/7/1")]
    public async Task Save_LandsWhereTheChapterCanBeOpened(bool published, string expected)
    {
        _published = published;
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));

        cut.Find("a[href^='/story/7/']").GetAttribute("href").Should().Be(new Uri(expected).AbsolutePath, "the back link goes where the save does");
        await cut.Find("form").SubmitAsync();

        Services.GetRequiredService<BunitNavigationManager>().Uri.Should().Be(expected);
    }

    // The button posted `<p></p>`, which every chapter save refuses as blank, so it always failed. The copy
    // keeps its source's rating: inheriting put an M version's text under a T story's gate.
    [Theory]
    [InlineData(Rating.E, null, null)]
    [InlineData(Rating.T, Rating.M, Rating.M)]
    [InlineData(Rating.M, Rating.T, null)] // the story was raised since, and the floor refuses T under M
    public async Task AddAlternateVersion_CopiesTheEditedVersion_AndOpensTheNewVersion(Rating storyRating, Rating? rawRating, Rating? expected)
    {
        _storyRating = _reads.EditDto!.Rating = storyRating;
        _rawRating = rawRating;
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));

        await cut.FindButton("+ Add alternate version").ClickAsync(new MouseEventArgs());

        _addedVersion!.ChapterText.Should().Be("<p>Text.</p>");
        _addedVersion.Rating.Should().Be(expected);
        Services.GetRequiredService<BunitNavigationManager>().Uri.Should().Be("http://localhost/story/7/chapter/1/2/edit");
    }

    [Fact]
    public async Task AddImportAsVersion_ListsTheNewVersion_AndKeepsWhatIsTyped()
    {
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));
        cut.Find("#chapter-title").Change("Typed");
        await cut.InvokeAsync(() => cut.FindComponent<Stub<ChapterFileImport>>().Instance.Parameters.Get(i => i.OnImported)
            .InvokeAsync(new ImportedChapterDraft(null, "<p>Imported.</p>", 1, [])));

        await cut.FindButton("Add as new version").ClickAsync(new MouseEventArgs());

        _addedVersion!.ChapterText.Should().Be("<p>Imported.</p>");
        cut.FindAll("a[href^='/story/7/chapter/1/']").Should().HaveCount(2);
        cut.Find("#chapter-title").GetAttribute("value").Should().Be("Typed");
    }
}
