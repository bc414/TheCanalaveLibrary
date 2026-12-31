using AngleSharp.Dom;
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
/// page answers not found for an unpublished chapter, so a draft's save returns to the story's editor. And a
/// chapter another tab renumbered, published or unpublished, or whose default version it changed: each action stays with
/// the version edited, and leads where that can be opened.
/// And a story rated anew meanwhile: what was refused for it goes through on the next press.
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
    private Exception? _addException;
    private Exception? _defaultException;
    private Exception? _saveException;
    private Exception? _chapterReadFailure;
    private bool _published;
    private readonly List<(int ChapterId, bool Publish)> _publishCalls = [];
    private CreateChapterDto? _addedVersion;
    private UpdateChapterContentDto? _saved;
    private Rating _storyRating = Rating.E;
    private Rating? _rawRating;
    private int _number = 1; // the number the chapter holds; any other is another chapter's
    private long _default = ContentId;
    private Task<IReadOnlyList<ChapterVersionDto>>? _heldVersions;
    private Task? _heldPublish;
    private UpdateChapterContentDto? _savedWhenPutOut; // what was stored when the publish or the new default came

    public ChapterEditorPageErrorTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.Setup<bool>("canalaveDeviceStore.save", _ => true).SetResult(true);
        Services.AddLogging();
        Services.AddSingleton<IStoryReadService>(_reads);

        IChapterWriteService chapters = ScriptedProxy.Create<IChapterWriteService>(out ScriptedProxy script);
        script
            .On(nameof(IChapterWriteService.GetChapterVersionsAsync), args => _heldVersions ?? Task.FromResult<IReadOnlyList<ChapterVersionDto>>(
                (int)args[1]! != _number
                    ? [new ChapterVersionDto(ContentId + 50, VersionOrder: 1, VersionName: "Another chapter's", Rating: null, WordCount: 3, IsPrimary: true)]
                    : Versions()))
            .On(nameof(IChapterWriteService.AddAlternateVersionAsync), args =>
            {
                CreateChapterDto dto = (CreateChapterDto)args[1]!;
                if (_addException is not null) return Task.FromException<long>(_addException);
                if (dto.CanSave(_storyRating) is { Count: > 0 } errors) return Task.FromException<long>(new ChapterValidationException(errors));
                _addedVersion = dto;
                return Task.FromResult(ContentId + 1);
            })
            .On(nameof(IChapterWriteService.GetChapterForEditAsync), _ => _chapterReadFailure is not null
                ? Task.FromException<ChapterReadingDto?>(_chapterReadFailure)
                : Task.FromResult<ChapterReadingDto?>(new ChapterReadingDto(ChapterId, StoryId, _number,
                    _saved is { Title: null } ? $"Chapter {_number}" : "Chapter one", "<p>Text.</p>", null, null,
                    WordCount: 3, _rawRating ?? _storyRating, AuthorId: null, "Author", VersionOrder: 1, VersionName: null, PublishDate: null, _published,
                    PreviousChapterNumber: null, NextChapterNumber: null, StoryRating: _storyRating, RawRating: _rawRating)))
            .On(nameof(IChapterWriteService.GetChapterListAsync), _ => Task.FromResult<IReadOnlyList<ChapterListEntryDto>>(
                [new ChapterListEntryDto(ChapterId, _number, "Chapter one", 3, _published, null, false, 0, []),
                 new ChapterListEntryDto(ChapterId + 1, _number + 1, "Another chapter", 3, _published, null, false, 0, [])]))
            .On(nameof(IChapterWriteService.CreateChapterAsync), _ => Task.FromResult(ChapterId))
            .On(nameof(IChapterWriteService.SetPrimaryVersionAsync), args =>
            {
                _savedWhenPutOut = _saved;
                if (_defaultException is not null) return Task.FromException(_defaultException);
                _default = (long)args[1]!;
                return Task.CompletedTask;
            })
            .On(nameof(IChapterWriteService.UpdateChapterContentAsync), args =>
            {
                if (_saveException is not null) return Task.FromException(_saveException);
                UpdateChapterContentDto dto = (UpdateChapterContentDto)args[0]!;
                dto.ChapterText ??= "<p>Text.</p>"; // no browser holds the editor's here, unless a test types in it
                if (dto.CanSave(_storyRating, _default == ContentId) is { Count: > 0 } errors)
                    return Task.FromException(new ChapterValidationException(errors));
                _saved = dto;
                return Task.CompletedTask;
            })
            .On(nameof(IChapterWriteService.SetPublishedAsync), args =>
            {
                _publishCalls.Add(((int)args[0]!, (bool)args[1]!));
                _savedWhenPutOut = _saved;
                if (_publishException is not null) return Task.FromException(_publishException);
                _published = (bool)args[1]!;
                return _heldPublish ?? Task.CompletedTask;
            });
        Services.AddSingleton(chapters);

        Services.AddScoped<DeviceStore>();
        Services.AddSingleton<IToastService>(new ToastService());
        ComponentFactories.AddStub<ChapterFileImport>(); // the form's file import, with a service of its own
    }

    private ChapterVersionDto[] Versions()
    {
        ChapterVersionDto version(long id, int order) => new(id, order, VersionName: null, Rating: null, WordCount: 3, IsPrimary: id == _default);
        return _addedVersion is null ? [version(ContentId, 1)] : [version(ContentId, 1), version(ContentId + 1, 2)];
    }

    private static Task ImportAFileAsync(IRenderedComponent<ChapterEditorPage> cut) =>
        cut.InvokeAsync(() => cut.FindComponent<Stub<ChapterFileImport>>().Instance.Parameters.Get(i => i.OnImported)
            .InvokeAsync(new ImportedChapterDraft(null, "<p>Imported.</p>", 1, [])));

    [Fact]
    public async Task Publish_AfterAFailedAttempt_ClearsTheEarlierFailure()
    {
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));
        cut.Find("#chapter-title").Change("Typed");

        _publishException = new SessionExpiredException();
        await cut.FindButton("Publish").ClickAsync(new MouseEventArgs());

        cut.Markup.Should().Contain("The chapter was saved, but it was not published.").And.Contain("session has expired");
        cut.SignInLinks().Should().Be(1);

        _publishException = null;
        await cut.FindButton("Publish").ClickAsync(new MouseEventArgs());

        _publishCalls.Should().Equal((ChapterId, true), (ChapterId, true));
        cut.Markup.Should().Contain("Published, as last saved");
        cut.Markup.Should().NotContain("session has expired", "a success clears the earlier failure");
        cut.SignInLinks().Should().Be(0);
    }

    // Each press changed the status or the default alone, so readers got the text that the author had just replaced.
    [Theory]
    [InlineData("Publish", false, false, null)]
    [InlineData("Publish", true, false, "The chapter was not published, because it could not be saved.")]
    [InlineData("Set as default", false, false, null)]
    [InlineData("Set as default", true, false, "The version was not made the default, because it could not be saved.")]
    [InlineData("Set as default", false, true, "The version was saved, but it was not made the default.")]
    public async Task PublishAndSetAsDefault_SaveWhatTheFormHolds_AndPutNothingOutWhereThatIsRefused(
        string action, bool saveRefused, bool thenRefused, string? says)
    {
        _published = action != "Publish";
        _addedVersion = new CreateChapterDto();
        _default = ContentId + 1;
        JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult("<p>Typed.</p>");
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1)
            .Add(c => c.VersionOrder, 1));
        cut.Find("#chapter-title").Change("Typed");
        if (saveRefused) _saveException = new ChapterValidationException(["Refused."]);
        if (thenRefused) _defaultException = new ChapterValidationException(["Refused."]);

        await cut.FindButton(action).ClickAsync(new MouseEventArgs());

        Services.GetRequiredService<BunitNavigationManager>().Uri.Should().Be("http://localhost/");
        cut.Find("#chapter-title").GetAttribute("value").Should().Be("Typed");
        if (saveRefused) _savedWhenPutOut.Should().BeNull("nothing was put out");
        else (_savedWhenPutOut!.ChapterContentId, _savedWhenPutOut.Title, _savedWhenPutOut.ChapterText).Should().Be((ContentId, "Typed", "<p>Typed.</p>"));
        cut.FindAll("[role='alert']").Should().HaveCount(says is null ? 0 : 1);
        if (says is null)
        {
            cut.FindAll("button").Select(b => b.TextContent.Trim()).Should().NotContain(action);
            return;
        }
        cut.Find("[role='alert']").TextContent.Should().Contain(says).And.Contain("Refused.");
        cut.FindButton(action).HasAttribute("disabled").Should().BeFalse();
    }

    // The press saved the whole form, so one in an older tab, where nothing was typed, stored that tab's text over a newer one.
    private IRenderedComponent<ChapterEditorPage> OpenAnAlternate(bool published)
    {
        _published = published;
        _addedVersion = new CreateChapterDto();
        _default = ContentId + 1;
        JSInterop.Setup<string>("canalaveEditor.getLoadedHtml", _ => true).SetResult("<p>Loaded.</p>");
        JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult("<p>Loaded.</p>");
        return Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1)
            .Add(c => c.VersionOrder, 1));
    }

    [Theory]
    [InlineData("Publish", null)]
    [InlineData("Publish", "The chapter was not published.")]
    [InlineData("Set as default", null)]
    [InlineData("Set as default", "The version was not made the default.")]
    public async Task PublishAndSetAsDefault_SaveNothing_WhereNothingWasChanged(string action, string? refused)
    {
        IRenderedComponent<ChapterEditorPage> cut = OpenAnAlternate(published: action != "Publish");
        if (refused is not null) _publishException = _defaultException = new ChapterValidationException(["Refused."]);

        await cut.FindButton(action).ClickAsync(new MouseEventArgs());

        _saved.Should().BeNull();
        if (refused is null) cut.FindAll("button").Select(b => b.TextContent.Trim()).Should().NotContain(action, "it was put out");
        else cut.Find("[role='alert']").TextContent.Should().Contain(refused).And.Contain("Refused.");
    }

    [Theory]
    [InlineData("title")]
    [InlineData("version name")]
    [InlineData("rating")]
    [InlineData("text")]
    [InlineData("a note")]
    public async Task Publish_SavesTheForm_WhereAnyOfItWasChanged_AndNotAgainOnceItIsSaved(string changed)
    {
        IRenderedComponent<ChapterEditorPage> cut = OpenAnAlternate(published: false);
        if (changed == "title") cut.Find("#chapter-title").Change("Typed");
        if (changed == "version name") cut.Find("#chapter-version-name").Change("Typed");
        if (changed == "rating") cut.Find("select[aria-label='Version Rating']").Change("M");
        if (changed is "text" or "a note")
        {
            // The three editors stand in the page in this order, each with its host as its call's first argument.
            object?[] hosts = [.. JSInterop.Invocations["canalaveEditor.start"].Select(i => i.Arguments[0])];
            object? typedIn = hosts[changed == "text" ? 1 : 2];
            JSInterop.Setup<string>("canalaveEditor.getHtml", i => Equals(i.Arguments[0], typedIn)).SetResult("<p>Typed.</p>");
        }

        await cut.FindButton("Publish").ClickAsync(new MouseEventArgs());

        _savedWhenPutOut.Should().NotBeNull();
        (_savedWhenPutOut!.Title == "Typed", _savedWhenPutOut.VersionName == "Typed", _savedWhenPutOut.Rating == Rating.M,
                _savedWhenPutOut.ChapterText == "<p>Typed.</p>", _savedWhenPutOut.BottomAuthorsNote == "<p>Typed.</p>")
            .Should().Be((changed == "title", changed == "version name", changed == "rating", changed == "text", changed == "a note"));

        _saved = null;
        await cut.FindButton("Unpublish").ClickAsync(new MouseEventArgs());
        await cut.FindButton("Publish").ClickAsync(new MouseEventArgs());

        _published.Should().BeTrue();
        _saved.Should().BeNull("nothing was changed since the save, and another tab may have saved since");
    }

    // The page stays after a publish, so it went on showing no title while readers saw one. The box itself stays empty:
    // the author may be typing a new title in it when the chapter is read again, which no event has told the page yet.
    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("\u200B")]
    public async Task Publish_WithTheTitleCleared_ShowsTheDefaultOneThatIsStored_AndPutsNothingInTheBox(string cleared)
    {
        IRenderedComponent<ChapterEditorPage> cut = OpenAnAlternate(published: false);
        cut.Find("#chapter-title").Change(cleared);

        await cut.FindButton("Publish").ClickAsync(new MouseEventArgs());

        _savedWhenPutOut!.Title.Should().BeNull();
        IElement title = cut.Find("#chapter-title");
        (title.GetAttribute("value"), title.GetAttribute("placeholder")).Should().Be(("", "Chapter 1"));
        await cut.BackUpDraftAsync();
        JSInterop.Invocations["canalaveDeviceStore.save"].Should().BeEmpty();

        _saved = null;
        await cut.FindButton("Unpublish").ClickAsync(new MouseEventArgs());
        await cut.FindButton("Publish").ClickAsync(new MouseEventArgs());
        _saved.Should().BeNull();
    }

    // The page takes back a rating that the story no longer allows. That is no change of the author's.
    [Fact]
    public async Task Publish_AfterThePageTookARatingBack_SavesNothing()
    {
        _rawRating = Rating.T;
        IRenderedComponent<ChapterEditorPage> cut = OpenAnAlternate(published: true);
        _storyRating = Rating.M;
        await cut.FindButton("Unpublish").ClickAsync(new MouseEventArgs());
        cut.FindComponent<ChapterPropertiesForm>().Instance.ViewModel.Rating.Should().BeNull();

        await cut.FindButton("Publish").ClickAsync(new MouseEventArgs());

        _published.Should().BeTrue();
        _saved.Should().BeNull();
    }

    // Another tab rated the version above the story, and the refusal asked for the rating this form already showed.
    [Fact]
    public async Task SetAsDefault_RefusedForARatingAnotherTabStored_ShowsIt_SoThatItCanBeChanged()
    {
        IRenderedComponent<ChapterEditorPage> cut = OpenAnAlternate(published: true);
        _rawRating = Rating.M;
        _defaultException = new ChapterValidationException(["Refused."]);
        await cut.FindButton("Set as default").ClickAsync(new MouseEventArgs());
        _saved.Should().BeNull();
        cut.FindComponent<ChapterPropertiesForm>().Instance.ViewModel.Rating.Should().Be(Rating.M);

        _defaultException = null;
        cut.Find("select[aria-label='Version Rating']").Change("");
        await cut.FindButton("Set as default").ClickAsync(new MouseEventArgs());

        _savedWhenPutOut.Should().NotBeNull("the new rating is a change");
        _savedWhenPutOut!.Rating.Should().BeNull();
    }

    // Nothing was stored, so nothing the page shows is out of date, though the session cannot read it again either.
    [Fact]
    public async Task Publish_WithNothingToSaveAndAnExpiredSession_SaysNoMoreThanThat()
    {
        IRenderedComponent<ChapterEditorPage> cut = OpenAnAlternate(published: false);
        _publishException = _chapterReadFailure = new SessionExpiredException();

        await cut.FindButton("Publish").ClickAsync(new MouseEventArgs());

        cut.Find("[role='alert']").TextContent.Should().Contain("The chapter was not published.").And.NotContain("out of date");
    }

    // Both save the form, and a save leaves the page.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASaveAndAPublish_AreNotTakenTogether(bool publishFirst)
    {
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));
        cut.Find("#chapter-title").Change("Typed");
        _heldPublish = new TaskCompletionSource().Task;
        _heldVersions = new TaskCompletionSource<IReadOnlyList<ChapterVersionDto>>().Task;

        if (publishFirst) cut.FindButton("Publish").Click();
        else cut.Find("form").Submit();
        _saved.Should().NotBeNull();
        _saved = null;

        cut.FindButton("Save Changes").HasAttribute("disabled").Should().BeTrue();
        cut.FindButton("Publish").HasAttribute("disabled").Should().BeTrue();
        if (publishFirst) await cut.Find("form").SubmitAsync(); // a press that beat the render
        _saved.Should().BeNull();
        _publishCalls.Should().HaveCount(publishFirst ? 1 : 0);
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
        if (!published) _chapterReadFailure = new SessionExpiredException(); // the story's editor needs nothing of the chapter
        await cut.Find("form").SubmitAsync();

        Services.GetRequiredService<BunitNavigationManager>().Uri.Should().Be(expected);
    }

    // The page read once, as it opened, whether the chapter was published, so a save after another tab had unpublished it
    // ended on Page not found.

    [Theory]
    [InlineData(false, "http://localhost/story/7/edit")]
    [InlineData(true, "http://localhost/story/7/1")]
    public async Task ASave_AfterAnotherTabPublishedOrUnpublishedTheChapter_LandsWhereItCanBeOpened(bool published, string expected)
    {
        _published = !published;
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));
        _published = published;

        await cut.Find("form").SubmitAsync();

        Services.GetRequiredService<BunitNavigationManager>().Uri.Should().Be(expected);
    }

    // The page stays open to its own Unpublish while a save reads the chapter again. One not yet answered sent the author
    // to Page not found.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASave_WithThisPagesUnpublishPressedMeanwhile_LandsWhereItCanBeOpened(bool answered)
    {
        const string expected = "http://localhost/story/7/edit";
        _published = true;
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));
        TaskCompletionSource<IReadOnlyList<ChapterVersionDto>> saves = new();
        _heldVersions = saves.Task;
        cut.Find("form").Submit();
        _heldVersions = null;
        if (!answered) _heldPublish = new TaskCompletionSource().Task;
        cut.FindButton("Unpublish").Click();
        BunitNavigationManager navigation = Services.GetRequiredService<BunitNavigationManager>();
        navigation.Uri.Should().Be("http://localhost/", "the save has yet to read the chapter again");

        await cut.InvokeAsync(() => saves.SetResult(Versions()));

        navigation.Uri.Should().Be(expected);
        cut.Find("a[href^='/story/7/']").GetAttribute("href").Should().Be(new Uri(expected).AbsolutePath, "the back link goes where the save does");
    }

    // The save was stored while the page stayed and said nothing, since another action had read the chapter again before it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASaveOfAPublishedChapter_OvertakenByAnotherAction_LandsOnIt_OrSaysThatItWentThrough(bool laterReadFails)
    {
        _published = true;
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));
        await ImportAFileAsync(cut);
        TaskCompletionSource<IReadOnlyList<ChapterVersionDto>> saves = new();
        _heldVersions = saves.Task;
        cut.Find("form").Submit();
        _saved.Should().NotBeNull();
        _heldVersions = null;
        if (laterReadFails) _chapterReadFailure = new InvalidOperationException("A fault.");
        await cut.FindButton("Add as new version").ClickAsync(new MouseEventArgs());

        await cut.InvokeAsync(() => saves.SetResult(Versions()));

        Services.GetRequiredService<BunitNavigationManager>().Uri.Should().Be(laterReadFails ? "http://localhost/" : "http://localhost/story/7/1");
        cut.FindAll("[role='alert']").Select(a => a.TextContent.Contains("Your action went through")).Should().Equal(laterReadFails ? [true] : []);
    }

    // Leaving would take the refusal away before its author has read it. Only the one of a new version is read again after.
    [Theory]
    [InlineData("Unpublish", false)]
    [InlineData("+ Add alternate version", false)]
    [InlineData("+ Add alternate version", true)]
    public async Task ASave_WithAnotherActionRefusedMeanwhile_StaysWithTheRefusal_AndSaysOnceThatItWentThrough(string refused, bool laterReadFails)
    {
        _published = true;
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));
        TaskCompletionSource<IReadOnlyList<ChapterVersionDto>> saves = new();
        _heldVersions = saves.Task;
        cut.Find("form").Submit();
        _saved.Should().NotBeNull();
        _heldVersions = null;
        _publishException = _addException = new ChapterValidationException(["Refused."]);
        if (laterReadFails) _chapterReadFailure = new InvalidOperationException("A fault.");
        await cut.FindButton(refused).ClickAsync(new MouseEventArgs());

        await cut.InvokeAsync(() => saves.SetResult(Versions()));

        Services.GetRequiredService<BunitNavigationManager>().Uri.Should().Be("http://localhost/");
        string alert = cut.FindAll("[role='alert']").Should().ContainSingle().Which.TextContent;
        alert.Should().Contain("Refused.");
        (alert.Contains("The chapter was saved."), alert.Contains("Your action went through")).Should().Be((!laterReadFails, laterReadFails));
    }

    [Fact]
    public async Task AVersionAdded_WithASaveRefusedMeanwhile_StaysWithTheRefusal_AndSaysThatItWasAdded()
    {
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));
        cut.Find("#chapter-title").Change("Typed");
        TaskCompletionSource<IReadOnlyList<ChapterVersionDto>> versions = new();
        _heldVersions = versions.Task;
        cut.FindButton("+ Add alternate version").Click();
        _heldVersions = null;
        _saveException = new ChapterValidationException(["Refused."]);
        await cut.Find("form").SubmitAsync();

        await cut.InvokeAsync(() => versions.SetResult(Versions()));

        Services.GetRequiredService<BunitNavigationManager>().Uri.Should().Be("http://localhost/");
        cut.Find("[role='alert']").TextContent.Should().Contain("Refused.").And.Contain("The new version was added.");
        cut.Find("#chapter-title").GetAttribute("value").Should().Be("Typed");
        cut.FindAll("a[href='/story/7/chapter/1/2/edit']").Should().ContainSingle();
    }

    [Theory]
    [InlineData(false, "/story/7/edit", "Publish")]
    [InlineData(true, "/story/7/1", "Unpublish")]
    public async Task AnAction_AfterAnotherTabPublishedOrUnpublishedTheChapter_ShowsIt_AndLinksBackToWhereItCanBeOpened(
        bool published, string expected, string offered)
    {
        _published = !published;
        _addedVersion = new CreateChapterDto();
        _default = ContentId + 1;
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1)
            .Add(c => c.VersionOrder, 1));
        _published = published;

        await cut.FindButton("Set as default").ClickAsync(new MouseEventArgs());

        cut.Find("a[href^='/story/7/']").GetAttribute("href").Should().Be(expected);
        cut.FindAll("button").Select(b => b.TextContent.Trim()).Should().Contain(offered);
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

        _addedVersion = null;
        await cut.FindButton("+ Add alternate version").ClickAsync(new MouseEventArgs());
        _addedVersion.Should().BeNull("the page is on its way out, and one press adds one version");
    }

    // The press loaded the new version's editor over what had been typed since the last backup.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddAlternateVersion_KeepsWhatIsTyped_ForTheVersionItWasTypedIn_AndStaysWhereTheDeviceRefusesIt(bool refused)
    {
        IRenderedComponent<ChapterEditorPage> cut = OpenAnAlternate(published: true);
        _addedVersion = null;
        JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult("<p>Typed.</p>");
        JSRuntimeInvocationHandler<bool> device = JSInterop.Setup<bool>("canalaveDeviceStore.save", _ => true).SetResult(!refused);

        await cut.FindButton("+ Add alternate version").ClickAsync(new MouseEventArgs());

        device.Invocations.Should().ContainSingle().Which.Arguments.Should().Match(a =>
            (string)a.First()! == $"draft:chapter:{ContentId}:anon" && ((string)a.Last()!).Contains("Typed."));
        cut.FindAll("[role='alert']").Select(a => a.TextContent.Contains("The new version was not added, because")).Should().Equal(refused ? [true] : []);
        cut.FindComponent<SaveHold>().Instance.IsHeld().Should().Be(!refused);
        if (refused) _addedVersion.Should().BeNull();
        else _addedVersion!.ChapterText.Should().Be("<p>Text.</p>", "it starts from what is saved");
        Services.GetRequiredService<BunitNavigationManager>().Uri.Should().Be(refused ? "http://localhost/" : "http://localhost/story/7/chapter/1/2/edit");
    }

    // Another tab gave the story another rating while this editor was open. The page went on judging by the one it had
    // read, so the same press was refused until a reload.

    private IRenderedComponent<ChapterEditorPage> OpenThenRateTheStory(Rating from, Rating versions, Rating to)
    {
        _storyRating = _reads.EditDto!.Rating = from;
        _rawRating = versions;
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1)
            .Add(c => c.VersionOrder, 1));
        cut.Find("#chapter-title").Change("Typed");
        _storyRating = to;
        return cut;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddAlternateVersion_RefusedForARaisedStory_GoesThroughNext_UnlessTheRereadFails(bool rereadFails)
    {
        _default = ContentId + 1; // the one opened is an alternate, whose rating can be picked
        _addedVersion = new CreateChapterDto();
        IRenderedComponent<ChapterEditorPage> cut = OpenThenRateTheStory(Rating.E, versions: Rating.T, to: Rating.M);
        if (rereadFails) _chapterReadFailure = new SessionExpiredException();

        await cut.FindButton("+ Add alternate version").ClickAsync(new MouseEventArgs());

        cut.Find("[role='alert']").TextContent.Should().Contain("below the story's rating (M)");
        cut.Find("#chapter-title").GetAttribute("value").Should().Be("Typed");
        cut.SignInLinks().Should().Be(rereadFails ? 1 : 0);
        cut.FindAll("select[aria-label='Version Rating'] option").Select(o => o.GetAttribute("value")).Should().Equal(rereadFails ? ["", "E", "T", "M"] : ["", "M"]);
        if (rereadFails) return;

        await cut.FindButton("+ Add alternate version").ClickAsync(new MouseEventArgs());

        _addedVersion.ChapterText.Should().Be("<p>Text.</p>");
        _addedVersion.Rating.Should().BeNull("it inherits the story's");
    }

    [Theory]
    [InlineData(false, Rating.T, Rating.M)]
    [InlineData(true, Rating.T, Rating.M)]
    [InlineData(true, Rating.M, Rating.T)] // the default version takes no other rating than the story's, a higher one neither
    public async Task ASave_RefusedForTheStorysNewRating_GoesThroughNext_WithIt(bool isDefault, Rating versions, Rating story)
    {
        if (!isDefault)
        {
            _default = ContentId + 1;
            _addedVersion = new CreateChapterDto();
        }
        IRenderedComponent<ChapterEditorPage> cut = OpenThenRateTheStory(versions, versions, story);

        await cut.Find("form").SubmitAsync();
        _saved.Should().BeNull();
        await cut.Find("form").SubmitAsync();

        _saved!.Rating.Should().BeNull();
        _saved.Title.Should().Be("Typed");
    }

    // The story can't be rated below such a version until its rating is taken away, which no field of the page offered.
    [Fact]
    public async Task ADefaultVersion_WhoseStoryWasRaisedPastItsRating_TakesTheStorys_InOneSave()
    {
        _storyRating = _reads.EditDto!.Rating = Rating.M;
        _rawRating = Rating.T;
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));

        cut.Find("select[aria-label='Version Rating']").Change("");
        await cut.Find("form").SubmitAsync();

        _saved!.Rating.Should().BeNull();
    }

    [Fact]
    public async Task AddImportAsVersion_ListsTheNewVersion_AndKeepsWhatIsTyped()
    {
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));
        cut.Find("#chapter-title").Change("Typed");
        await ImportAFileAsync(cut);

        await cut.FindButton("Add as new version").ClickAsync(new MouseEventArgs());

        _addedVersion!.ChapterText.Should().Be("<p>Imported.</p>");
        cut.FindAll("a[aria-current='page']").Should().ContainSingle();
        cut.FindAll("a[href^='/story/7/chapter/']").Should().ContainSingle().Which.GetAttribute("href").Should().Be("/story/7/chapter/1/2/edit");
        cut.Find("#chapter-title").GetAttribute("value").Should().Be("Typed");
    }

    // Another tab moved the chapter from 1 to 2 while this editor was open, so 1 is another chapter's number. The
    // page read the versions, landed and built its links by the number in its address: a version just added was not
    // shown, and a save ended on the other chapter.
    // The version edited is no link, so that following it drops nothing typed, and the link to the other names its number
    // though it is the default: without one it opened whichever version another tab had made the default since.

    [Theory]
    [InlineData("Publish", "/story/7/2/2", "Version 2")]
    [InlineData("Set as default", "/story/7/2", "Primary")]
    [InlineData("Add as new version", "/story/7/2/2", "Version 2")]
    public async Task AnActionOnARenumberedChapter_ShowsThatChaptersVersions_AndLinksToIt(string action, string back, string edited)
    {
        _published = action != "Publish";
        _addedVersion = new CreateChapterDto(); // the second version, the one opened
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1)
            .Add(c => c.VersionOrder, 2));
        await ImportAFileAsync(cut);
        _number = 2;

        await cut.FindButton(action).ClickAsync(new MouseEventArgs());

        cut.Find("h1").TextContent.Trim().Should().Be("Edit Chapter 2");
        cut.FindAll("a[href^='/story/7/']").Select(a => a.GetAttribute("href")).Should().Equal(back, "/story/7/chapter/2/1/edit");
        IElement current = cut.FindAll("a[aria-current='page']").Should().ContainSingle().Subject;
        current.HasAttribute("href").Should().BeFalse();
        current.TextContent.Trim().Should().StartWith(edited);
    }

    [Fact]
    public async Task ASaveOfARenumberedChapter_ReturnsToThatChapter()
    {
        _published = true;
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));
        _number = 2;

        await cut.Find("form").SubmitAsync();

        Services.GetRequiredService<BunitNavigationManager>().Uri.Should().Be("http://localhost/story/7/2");
    }

    // The save returned to the address without a version's number, which shows the version now the default.
    [Fact]
    public async Task ASaveOfAVersion_ReturnsToIt_ThoughAnotherTabHasMadeAnotherTheDefault()
    {
        _published = true;
        _addedVersion = new CreateChapterDto();
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));
        _default = ContentId + 1;

        await cut.Find("form").SubmitAsync();

        Services.GetRequiredService<BunitNavigationManager>().Uri.Should().Be("http://localhost/story/7/1/1");
        cut.FindComponent<ChapterPropertiesForm>().Instance.IsPrimary.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEarlierActionsReload_AnsweredAfterALaterOnes_ChangesNothing(bool failed)
    {
        _published = true;
        _addedVersion = new CreateChapterDto();
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1)
            .Add(c => c.VersionOrder, 2));
        ChapterVersionDto[] before = Versions();
        TaskCompletionSource<IReadOnlyList<ChapterVersionDto>> earlier = new();
        _heldVersions = earlier.Task;
        cut.FindButton("Unpublish").Click();
        _heldVersions = null;
        await cut.FindButton("Set as default").ClickAsync(new MouseEventArgs());

        await cut.InvokeAsync(() =>
        {
            if (failed) earlier.SetException(new SessionExpiredException());
            else earlier.SetResult(before);
        });

        cut.Markup.Should().Contain("This is the default version").And.NotContain("out of date");
    }

    // The form of the default version shows no rating to change, so one brought back there could be neither seen nor saved.
    [Theory]
    [InlineData(Rating.E, false, Rating.T)]
    [InlineData(Rating.M, false, null)]
    [InlineData(Rating.E, true, null)]
    public async Task ADraftsVersionRating_ComesBack_WhereTheVersionCanStillHaveIt_AndIsNamedElsewhere(Rating storyRating, bool isDefaultNow, Rating? back)
    {
        (_addedVersion, _default) = (new CreateChapterDto(), ContentId + 1);
        IRenderedComponent<ChapterEditorPage> open() => Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1)
            .Add(c => c.VersionOrder, 1));
        IRenderedComponent<ChapterEditorPage> left = open();
        left.Find("select[aria-label='Version Rating']").Change("T");
        Dictionary<string, string?> draft = await left.DraftAsync();
        _storyRating = storyRating;
        if (isDefaultNow) _default = ContentId;
        IRenderedComponent<ChapterEditorPage> opened = open();

        IReadOnlyList<string> leftOut = await opened.InvokeAsync(() => opened.FindComponent<DraftAutosave>().Instance.OnRestore(draft));

        opened.FindComponent<ChapterPropertiesForm>().Instance.ViewModel.Rating.Should().Be(back);
        leftOut.Where(m => m.Contains("version rating, T,")).Should().HaveCount(back is null ? 1 : 0);
    }

    // Backed up, this tab's text would be offered as an unsaved draft once another tab has stored a newer one.
    [Fact]
    public async Task ARatingReadAgainInAnUntouchedForm_IsNotBackedUp()
    {
        (_addedVersion, _default) = (new CreateChapterDto(), ContentId + 1);
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1)
            .Add(c => c.VersionOrder, 1));
        _rawRating = Rating.T; // another tab's save

        await cut.FindButton("Publish").ClickAsync(new MouseEventArgs());
        cut.FindComponent<ChapterPropertiesForm>().Instance.ViewModel.Rating.Should().Be(Rating.T);
        await cut.BackUpDraftAsync();

        JSInterop.Invocations["canalaveDeviceStore.save"].Should().BeEmpty();
        cut.Find("#chapter-title").Change("Typed");
        await cut.BackUpDraftAsync();
        JSInterop.Invocations["canalaveDeviceStore.save"].Should().ContainSingle();
    }

    [Fact]
    public async Task AVersionAddedToARenumberedChapter_Opens()
    {
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p
            .Add(c => c.StoryId, StoryId)
            .Add(c => c.ChapterNumber, 1));
        _number = 2;

        await cut.FindButton("+ Add alternate version").ClickAsync(new MouseEventArgs());

        Services.GetRequiredService<BunitNavigationManager>().Uri.Should().Be("http://localhost/story/7/chapter/2/2/edit");
    }

    [Fact]
    public async Task ACreatedChapter_Opens_ThoughAnotherTabHasAddedOneAfterIt()
    {
        _number = 3;
        IRenderedComponent<ChapterEditorPage> cut = Render<ChapterEditorPage>(p => p.Add(c => c.StoryId, StoryId));

        await cut.Find("form").SubmitAsync();

        Services.GetRequiredService<BunitNavigationManager>().Uri.Should().Be("http://localhost/story/7/chapter/3/edit");
    }
}
