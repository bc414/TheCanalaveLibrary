using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Integration tests for <see cref="IChapterWriteService"/> (WU17). Covers: connected-graph insert
/// (Chapter + ChapterContent in one SaveChanges + PrimaryContentId fixup), sanitization (script
/// stripping on save), word-count computation on stripped text, versioning (alternate versions,
/// SortOrder uniqueness, VersionCount), primary-version promotion, and Story.WordCount roll-up.
/// Tier: Integration (real Testcontainers Postgres via <see cref="PostgresFixture"/>).
/// </summary>
[Collection("Postgres")]
public class ChapterWriteServiceTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _authorId;
    private int _storyId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();

        // Story must be owned by the active user — every write method gates on story authorship.
        _authorId = await SeedUserAsync();
        _storyId  = await SeedStoryAsync(_authorId);
        SetActiveUser(FakeActiveUserContext.AuthenticatedUser(_authorId, showMatureContent: true));
    }

    // --- CreateChapterAsync ---

    [Fact]
    public async Task CreateChapterAsync_InsertsBothChapterAndChapterContentRows()
    {
        int chapterId = await CallCreateAsync(new CreateChapterDto
        {
            StoryId      = _storyId,
            Title        = "Test Chapter",
            ChapterText  = "<p>Hello world</p>",
            Rating       = Rating.E
        });

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        Chapter? chapter = await db.Chapters.FirstOrDefaultAsync(c => c.ChapterId == chapterId);
        chapter.Should().NotBeNull();
        chapter!.StoryId.Should().Be(_storyId);
        chapter.ChapterNumber.Should().BeGreaterThan(0);
        chapter.VersionCount.Should().Be(1);

        ChapterContent? content = await db.ChapterContents
            .FirstOrDefaultAsync(cc => cc.ChapterContentId == chapter.PrimaryContentId);
        content.Should().NotBeNull("PrimaryContentId must point at an existing ChapterContent row");
        content!.ChapterId.Should().Be(chapterId);
        content.SortOrder.Should().Be(0);
    }

    [Fact]
    public async Task CreateChapterAsync_WhenTitleBlank_DefaultsToChapterN()
    {
        // First chapter so we know the chapter number will be 1 in a fresh story.
        int freshStoryId = await SeedStoryAsync(_authorId);

        int chapterId = await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = freshStoryId,
            Title       = "  ",    // blank → should default to "Chapter 1"
            ChapterText = "<p>Content.</p>",
            Rating      = Rating.E
        });

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Chapter? chapter = await db.Chapters.FirstOrDefaultAsync(c => c.ChapterId == chapterId);
        chapter.Should().NotBeNull();
        chapter!.Title.Should().Be($"Chapter {chapter.ChapterNumber}");
    }

    [Fact]
    public async Task CreateChapterAsync_SanitizesScriptTag_BeforePersisting()
    {
        // Mutation-sanity target: if the sanitizer allow-list is changed to permit "script", this
        // test will fail because the stored text will contain "<script>" rather than stripping it.
        int chapterId = await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = _storyId,
            Title       = "Sanitize Test",
            ChapterText = "<p>Safe text</p><script>alert('xss')</script>",
            Rating      = Rating.E
        });

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Chapter? chapter = await db.Chapters.FirstOrDefaultAsync(c => c.ChapterId == chapterId);
        ChapterContent? content = await db.ChapterContents
            .FirstOrDefaultAsync(cc => cc.ChapterContentId == chapter!.PrimaryContentId);

        content!.ChapterText.Should().NotContain("<script>");
        content.ChapterText.Should().Contain("Safe text");
    }

    [Fact]
    public async Task CreateChapterAsync_ComputesWordCountFromSanitizedText()
    {
        // Raw HTML: the <script> tag must be stripped before counting; "hello world" = 2 words.
        int chapterId = await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = _storyId,
            Title       = "Word Count Test",
            ChapterText = "<p>hello world</p><script>ignored markup tokens here</script>",
            Rating      = Rating.E
        });

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Chapter? chapter = await db.Chapters.FirstOrDefaultAsync(c => c.ChapterId == chapterId);
        ChapterContent? content = await db.ChapterContents
            .FirstOrDefaultAsync(cc => cc.ChapterContentId == chapter!.PrimaryContentId);

        content!.WordCount.Should().Be(2);  // only "hello" + "world" survive sanitization
    }

    // --- AddAlternateVersionAsync ---

    [Fact]
    public async Task AddAlternateVersionAsync_IncrementsSortOrderAndVersionCount()
    {
        int chapterId = await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = _storyId,
            Title       = "Versioning Test",
            ChapterText = "<p>Primary.</p>",
            Rating      = Rating.E
        });

        long altId = await CallAddAlternateAsync(chapterId, new CreateChapterDto
        {
            StoryId     = _storyId,
            ChapterText = "<p>Alternate version.</p>",
            Rating      = Rating.T
        });

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        Chapter? chapter = await db.Chapters.FirstOrDefaultAsync(c => c.ChapterId == chapterId);
        chapter!.VersionCount.Should().Be(2);

        // The alternate version must have SortOrder > 0 (the first one made is 0), satisfying the unique index.
        ChapterContent? alt = await db.ChapterContents.FirstOrDefaultAsync(cc => cc.ChapterContentId == altId);
        alt!.SortOrder.Should().Be(1);

        // PrimaryContentId must NOT have changed — alternate add does not promote.
        chapter.PrimaryContentId.Should().NotBe(altId);
    }

    [Fact]
    public async Task AddAlternateVersionAsync_ACommitWhoseAcknowledgementIsLost_AddsOneVersion()
    {
        // A replay would add the version again under the next sort order.
        int chapterId = await CallCreateAsync(NewChapter("Primary"));
        StoryDeletionTests.LostCommitAcknowledgement lostAck = new();

        long altId;
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            (ServerChapterWriteService svc, ApplicationDbContext writeDb) =
                InterleavingCommandInterceptor.CreateService<ServerChapterWriteService>(scope, ConnectionString, lostAck);
            await using (writeDb)
                altId = await svc.AddAlternateVersionAsync(chapterId, NewChapter("Alternate"));
        }

        lostAck.Fired.Should().BeTrue("the first commit's acknowledgement must have been lost");
        (Chapter chapter, List<ChapterContent> versions) = await LoadChapterAsync(chapterId);
        versions.Select(v => v.ChapterContentId).Should().Equal([chapter.PrimaryContentId!.Value, altId]);
        chapter.VersionCount.Should().Be(2);
    }

    // --- SetPrimaryVersionAsync ---

    [Fact]
    public async Task SetPrimaryVersionAsync_RepointersPrimaryContentId()
    {
        int chapterId = await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = _storyId,
            Title       = "Promote Test",
            ChapterText = "<p>Original.</p>",
            Rating      = Rating.E
        });

        long altId = await CallAddAlternateAsync(chapterId, new CreateChapterDto
        {
            StoryId     = _storyId,
            ChapterText = "<p>Now primary.</p>",
            Rating      = Rating.E
        });

        using IServiceScope scope1 = Factory.Services.CreateScope();
        IChapterWriteService writeService = scope1.ServiceProvider.GetRequiredService<IChapterWriteService>();
        await writeService.SetPrimaryVersionAsync(chapterId, altId);

        using IServiceScope scope2 = Factory.Services.CreateScope();
        ApplicationDbContext db = scope2.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Chapter? chapter = await db.Chapters.FirstOrDefaultAsync(c => c.ChapterId == chapterId);
        chapter!.PrimaryContentId.Should().Be(altId);
    }

    // --- UpdateChapterContentAsync ---

    [Fact]
    public async Task UpdateChapterContentAsync_UpdatesChapterTextAndRecomputesWordCount()
    {
        int chapterId = await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = _storyId,
            Title       = "Update Test",
            ChapterText = "<p>original</p>",
            Rating      = Rating.E
        });

        using IServiceScope scopeRead = Factory.Services.CreateScope();
        ApplicationDbContext dbRead = scopeRead.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Chapter? chapter = await dbRead.Chapters.FirstOrDefaultAsync(c => c.ChapterId == chapterId);
        long contentId = chapter!.PrimaryContentId!.Value;

        using IServiceScope scopeWrite = Factory.Services.CreateScope();
        IChapterWriteService writeService = scopeWrite.ServiceProvider.GetRequiredService<IChapterWriteService>();
        await writeService.UpdateChapterContentAsync(new UpdateChapterContentDto
        {
            ChapterContentId  = contentId,
            ChapterText       = "<p>one two three four five</p>",
            Rating            = Rating.E
        });

        using IServiceScope scopeVerify = Factory.Services.CreateScope();
        ApplicationDbContext dbVerify = scopeVerify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        ChapterContent? updated = await dbVerify.ChapterContents.FirstOrDefaultAsync(cc => cc.ChapterContentId == contentId);
        updated!.WordCount.Should().Be(5);
        updated.ChapterText.Should().Contain("one two three four five");
    }

    // The edit took a blank title for "keep the old one", so readers saw it while its author saw none.
    [Theory]
    [InlineData(null, false)]
    [InlineData("  ", true)]
    public async Task UpdateChapterContentAsync_WithItsTitleCleared_GivesTheChapterItsDefaultOne(string? cleared, bool ofAnAlternate)
    {
        await CallCreateAsync(NewChapter("The first"));
        int chapterId = await CallCreateAsync(NewChapter("The second"));
        long contentId = ofAnAlternate
            ? await CallAddAlternateAsync(chapterId, NewChapter("Alternate"))
            : await PrimaryContentIdAsync(chapterId);

        await CallUpdateAsync(new UpdateChapterContentDto { ChapterContentId = contentId, Title = cleared, ChapterText = "<p>text</p>" });

        (await LoadChapterAsync(chapterId)).Chapter.Title.Should().Be("Chapter 2");
    }

    // A cleared name was stored as an empty one, so the lists showed the version by no name instead of by its number.
    [Fact]
    public async Task ABlankVersionName_IsStoredAsNone_OnCreateAlternateAndEdit()
    {
        CreateChapterDto named(string name)
        {
            CreateChapterDto dto = NewChapter("Named");
            dto.VersionName = name;
            return dto;
        }
        int chapterId = await CallCreateAsync(named(""));
        await CallAddAlternateAsync(chapterId, named("  "));
        long cleared = await CallAddAlternateAsync(chapterId, named("Director's cut"));
        (await LoadChapterAsync(chapterId)).Versions.Select(v => v.VersionName).Should().Equal(null, null, "Director's cut");

        await CallUpdateAsync(new UpdateChapterContentDto { ChapterContentId = cleared, VersionName = "", ChapterText = "<p>text</p>" });

        (await LoadChapterAsync(chapterId)).Versions.Select(v => v.VersionName).Should().Equal(null, null, null);
    }

    // An untouched note editor hands back <p><br></p>; stored, it drew an empty note box on the
    // reading page. Every save path stores a note with no visible text as no note.
    [Fact]
    public async Task BlankAuthorsNotes_AreStoredAsNoNote_OnCreateAlternateAndEdit()
    {
        const string emptyEditor = "<p><br></p>";
        int chapterId = await CallCreateAsync(new CreateChapterDto
        {
            StoryId = _storyId, ChapterText = "<p>body</p>", Rating = Rating.E,
            TopAuthorsNote = emptyEditor, BottomAuthorsNote = "<p>&nbsp;</p><p><br></p>"
        });
        await CallAddAlternateAsync(chapterId, new CreateChapterDto
        {
            StoryId = _storyId, ChapterText = "<p>alt</p>", Rating = Rating.E,
            TopAuthorsNote = emptyEditor, BottomAuthorsNote = emptyEditor
        });
        (await LoadChapterAsync(chapterId)).Versions.Select(v => (v.TopAuthorsNote, v.BottomAuthorsNote))
            .Should().Equal(((string?)null, (string?)null), ((string?)null, (string?)null));

        long primaryId = await PrimaryContentIdAsync(chapterId);
        await CallUpdateAsync(new UpdateChapterContentDto
        {
            ChapterContentId = primaryId, ChapterText = "<p>body</p>", Rating = Rating.E,
            TopAuthorsNote = "<p>Thanks for reading</p>", BottomAuthorsNote = "<p>See you</p>"
        });
        ChapterContent primary = (await LoadChapterAsync(chapterId)).Versions[0];
        (primary.TopAuthorsNote, primary.BottomAuthorsNote).Should().Be(("<p>Thanks for reading</p>", "<p>See you</p>"));

        await CallUpdateAsync(new UpdateChapterContentDto
        {
            ChapterContentId = primaryId, ChapterText = "<p>body</p>", Rating = Rating.E,
            TopAuthorsNote = emptyEditor, BottomAuthorsNote = emptyEditor
        });

        primary = (await LoadChapterAsync(chapterId)).Versions[0];
        (primary.TopAuthorsNote, primary.BottomAuthorsNote).Should().Be(((string?)null, (string?)null), "an emptied note editor clears the note");
    }

    // --- Author gate (regression — these five methods + GetChapterForEditAsync
    // previously performed no ownership check at all) ---

    [Fact]
    public async Task CreateChapterAsync_NonAuthor_ThrowsUnauthorized()
    {
        int otherUserId = await SeedUserAsync("other");
        SetActiveUser(otherUserId);

        Func<Task> act = () => CallCreateAsync(new CreateChapterDto
        {
            StoryId     = _storyId,
            ChapterText = "<p>Should not be allowed.</p>",
            Rating      = Rating.E
        });

        await act.Should().ThrowAsync<UnauthorizedAccessException>(
            "only the story's author may add a chapter to it");
    }

    [Fact]
    public async Task AddAlternateVersionAsync_NonAuthor_ThrowsUnauthorized()
    {
        int chapterId = await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = _storyId,
            ChapterText = "<p>Primary.</p>",
            Rating      = Rating.E
        });

        int otherUserId = await SeedUserAsync("other");
        SetActiveUser(otherUserId);

        Func<Task> act = () => CallAddAlternateAsync(chapterId, new CreateChapterDto
        {
            StoryId     = _storyId,
            ChapterText = "<p>Should not be allowed.</p>",
            Rating      = Rating.E
        });

        await act.Should().ThrowAsync<UnauthorizedAccessException>(
            "only the story's author may add an alternate version");
    }

    [Fact]
    public async Task UpdateChapterContentAsync_NonAuthor_ThrowsUnauthorized()
    {
        int chapterId = await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = _storyId,
            ChapterText = "<p>original</p>",
            Rating      = Rating.E
        });

        using IServiceScope scopeRead = Factory.Services.CreateScope();
        ApplicationDbContext dbRead = scopeRead.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Chapter? chapter = await dbRead.Chapters.FirstOrDefaultAsync(c => c.ChapterId == chapterId);
        long contentId = chapter!.PrimaryContentId!.Value;

        int otherUserId = await SeedUserAsync("other");
        SetActiveUser(otherUserId);

        using IServiceScope scopeWrite = Factory.Services.CreateScope();
        IChapterWriteService writeService = scopeWrite.ServiceProvider.GetRequiredService<IChapterWriteService>();
        Func<Task> act = () => writeService.UpdateChapterContentAsync(new UpdateChapterContentDto
        {
            ChapterContentId = contentId,
            ChapterText      = "<p>tampered</p>",
            Rating           = Rating.E
        });

        await act.Should().ThrowAsync<UnauthorizedAccessException>(
            "only the story's author may edit chapter content");
    }

    [Fact]
    public async Task SetPrimaryVersionAsync_NonAuthor_ThrowsUnauthorized()
    {
        int chapterId = await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = _storyId,
            ChapterText = "<p>Original.</p>",
            Rating      = Rating.E
        });
        long altId = await CallAddAlternateAsync(chapterId, new CreateChapterDto
        {
            StoryId     = _storyId,
            ChapterText = "<p>Alternate.</p>",
            Rating      = Rating.E
        });

        int otherUserId = await SeedUserAsync("other");
        SetActiveUser(otherUserId);

        using IServiceScope scope = Factory.Services.CreateScope();
        IChapterWriteService svc = scope.ServiceProvider.GetRequiredService<IChapterWriteService>();
        Func<Task> act = () => svc.SetPrimaryVersionAsync(chapterId, altId);

        await act.Should().ThrowAsync<UnauthorizedAccessException>(
            "only the story's author may promote a version to primary");
    }

    [Fact]
    public async Task SetPublishedAsync_NonAuthor_ThrowsUnauthorized()
    {
        int chapterId = await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = _storyId,
            ChapterText = "<p>Content.</p>",
            Rating      = Rating.E
        });

        int otherUserId = await SeedUserAsync("other");
        SetActiveUser(otherUserId);

        using IServiceScope scope = Factory.Services.CreateScope();
        IChapterWriteService svc = scope.ServiceProvider.GetRequiredService<IChapterWriteService>();
        Func<Task> act = () => svc.SetPublishedAsync(chapterId, true);

        await act.Should().ThrowAsync<UnauthorizedAccessException>(
            "only the story's author may publish/unpublish a chapter");
    }

    [Fact]
    public async Task GetChapterForEditAsync_NonAuthor_ThrowsUnauthorized()
    {
        int chapterId = await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = _storyId,
            ChapterText = "<p>Draft content only the author should see.</p>",
            Rating      = Rating.E
        });

        using IServiceScope scopeRead = Factory.Services.CreateScope();
        ApplicationDbContext dbRead = scopeRead.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Chapter? chapter = await dbRead.Chapters.FirstOrDefaultAsync(c => c.ChapterId == chapterId);
        long contentId = chapter!.PrimaryContentId!.Value;

        int otherUserId = await SeedUserAsync("other");
        SetActiveUser(otherUserId);

        using IServiceScope scope = Factory.Services.CreateScope();
        IChapterReadService readSvc = scope.ServiceProvider.GetRequiredService<IChapterReadService>();
        Func<Task> act = () => readSvc.GetChapterForEditAsync(contentId);

        await act.Should().ThrowAsync<UnauthorizedAccessException>(
            "the author-only editor read must not leak another author's chapter content");
    }

    [Fact]
    public async Task GetChapterForEditAsync_Author_ReturnsContent()
    {
        int chapterId = await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = _storyId,
            ChapterText = "<p>Author's own content.</p>",
            Rating      = Rating.E
        });

        using IServiceScope scopeRead = Factory.Services.CreateScope();
        ApplicationDbContext dbRead = scopeRead.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Chapter? chapter = await dbRead.Chapters.FirstOrDefaultAsync(c => c.ChapterId == chapterId);
        long contentId = chapter!.PrimaryContentId!.Value;

        using IServiceScope scope = Factory.Services.CreateScope();
        IChapterReadService readSvc = scope.ServiceProvider.GetRequiredService<IChapterReadService>();
        ChapterReadingDto? result = await readSvc.GetChapterForEditAsync(contentId);

        result.Should().NotBeNull("the author may always load their own chapter for editing");
        result!.IsPublished.Should().BeFalse("a new chapter is a draft");
        await CallSetPublishedAsync(chapterId, true);
        (await readSvc.GetChapterForEditAsync(contentId))!.IsPublished.Should().BeTrue();
    }

    // --- Story.WordCount roll-up ---

    [Fact]
    public async Task PublishedChapters_UpdateStoryWordCount()
    {
        int freshStoryId = await SeedStoryAsync(_authorId);

        // Two chapters — word counts are additive via the primary-version sum over PUBLISHED chapters
        // (WU-CounterSymmetry), so both are published before the assertion.
        int first = await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = freshStoryId,
            ChapterText = "<p>alpha beta gamma</p>",  // 3 words
            Rating      = Rating.E
        });
        int second = await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = freshStoryId,
            ChapterText = "<p>delta epsilon</p>",     // 2 words
            Rating      = Rating.E
        });
        await CallSetPublishedAsync(first, true);
        await CallSetPublishedAsync(second, true);

        (await LoadStoryWordCountAsync(freshStoryId)).Should().Be(5);
    }

    // --- Published-only word counts (WU-CounterSymmetry) ---

    [Fact]
    public async Task DraftChapter_ContributesNothing_ToStoryWordCountOrWordsWritten()
    {
        await SeedUserStatAtGroundTruthAsync(_authorId);

        await CallCreateAsync(new CreateChapterDto
        {
            StoryId = _storyId, ChapterText = "<p>one two three four</p>", Rating = Rating.E
        });

        (await LoadStoryWordCountAsync(_storyId)).Should().Be(0, "a draft chapter is not published words");
        (await LoadWordsWrittenAsync()).Should().Be(0);

        await AssertCountersConvergeAsync();
    }

    [Fact]
    public async Task Publish_AddsTheWords_Unpublish_RemovesThem_AndARepeatPublishCountsOnce()
    {
        await SeedUserStatAtGroundTruthAsync(_authorId);
        int chapterId = await CallCreateAsync(new CreateChapterDto
        {
            StoryId = _storyId, ChapterText = "<p>one two three four</p>", Rating = Rating.E
        });

        await CallSetPublishedAsync(chapterId, true);
        (await LoadStoryWordCountAsync(_storyId)).Should().Be(4);
        (await LoadWordsWrittenAsync()).Should().Be(4);

        await CallSetPublishedAsync(chapterId, true); // already published — refreshes to delta 0
        (await LoadStoryWordCountAsync(_storyId)).Should().Be(4, "publishing twice must not double-count");
        (await LoadWordsWrittenAsync()).Should().Be(4);

        await CallSetPublishedAsync(chapterId, false);
        (await LoadStoryWordCountAsync(_storyId)).Should().Be(0, "unpublishing takes the words back out");
        (await LoadWordsWrittenAsync()).Should().Be(0);

        await AssertCountersConvergeAsync();
    }

    [Fact]
    public async Task EditingAPublishedPrimary_AppliesTheDelta_EditingADraft_AppliesNone()
    {
        await SeedUserStatAtGroundTruthAsync(_authorId);
        int published = await CallCreateAsync(new CreateChapterDto
        {
            StoryId = _storyId, ChapterText = "<p>one two three</p>", Rating = Rating.E
        });
        int draft = await CallCreateAsync(new CreateChapterDto
        {
            StoryId = _storyId, ChapterText = "<p>draft words here</p>", Rating = Rating.E
        });
        await CallSetPublishedAsync(published, true);

        await CallUpdateAsync(new UpdateChapterContentDto
        {
            ChapterContentId = await PrimaryContentIdAsync(published),
            ChapterText = "<p>one two three four five</p>", Rating = Rating.E
        });
        (await LoadStoryWordCountAsync(_storyId)).Should().Be(5);
        (await LoadWordsWrittenAsync()).Should().Be(5);

        await CallUpdateAsync(new UpdateChapterContentDto
        {
            ChapterContentId = await PrimaryContentIdAsync(draft),
            ChapterText = "<p>a much longer draft body with many more words in it</p>", Rating = Rating.E
        });
        (await LoadStoryWordCountAsync(_storyId)).Should().Be(5, "a draft edit moves no published total");
        (await LoadWordsWrittenAsync()).Should().Be(5);

        await AssertCountersConvergeAsync();
    }

    [Fact]
    public async Task AddTwoAlternates_LandsVersionCount3_AndTheReconcilerAgrees()
    {
        int chapterId = await CallCreateAsync(NewChapter("Converge"));
        await CallAddAlternateAsync(chapterId, NewChapter("Converge alt"));
        await CallAddAlternateAsync(chapterId, NewChapter("Converge alt two"));

        (await LoadChapterAsync(chapterId)).Chapter.VersionCount.Should().Be(3,
            "each alternate is one atomic post-commit +1 (owner ruling)");

        using IServiceScope scope = Factory.Services.CreateScope();
        ContentCounterRecalcResult pass = await scope.ServiceProvider
            .GetRequiredService<ContentCounterRecalculator>().RecalculateAllAsync();
        pass.CountersCorrected.Should().Be(0, "the wired VersionCount equals COUNT(chapter_contents)");
    }

    /// <summary>The convergence assertion (testing.md §"Counter convergence"): after the wired ops,
    /// both reconcilers correct nothing.</summary>
    private async Task AssertCountersConvergeAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ContentCounterRecalcResult content = await scope.ServiceProvider
            .GetRequiredService<ContentCounterRecalculator>().RecalculateAllAsync();
        content.CountersCorrected.Should().Be(0, "the wired Story.WordCount must equal the recompute");
        UserStatRecalcResult stats = await scope.ServiceProvider
            .GetRequiredService<UserStatRecalculator>().RecalculateAllAsync();
        stats.RowsInserted.Should().Be(0, "every user in this test has a seeded UserStat row");
        stats.CountersCorrected.Should().Be(0, "the wired WordsWritten must equal the recompute");
    }

    /// <summary>Seeds the author's UserStat row with the ground truth already present: the story
    /// SeedStoryAsync inserted (bypassing CreateStoryAsync's +1) is one StoriesWritten, so the
    /// convergence assertion compares only what the test's own wired ops moved.</summary>
    private async Task SeedUserStatAtGroundTruthAsync(int userId)
    {
        int storiesWritten;
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            storiesWritten = await db.Stories.CountAsync(s => s.AuthorId == userId);
        }
        await SeedUserStatAsync(userId, s => s.StoriesWritten = storiesWritten);
    }

    private async Task<int> LoadStoryWordCountAsync(int storyId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Stories.Where(s => s.StoryId == storyId).Select(s => s.WordCount).SingleAsync();
    }

    private async Task<long> LoadWordsWrittenAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.UserStats.Where(us => us.UserId == _authorId).Select(us => (long)us.WordsWritten).SingleAsync();
    }

    private async Task<long> PrimaryContentIdAsync(int chapterId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Chapters.Where(c => c.ChapterId == chapterId).Select(c => c.PrimaryContentId!.Value).SingleAsync();
    }

    private async Task CallUpdateAsync(UpdateChapterContentDto dto)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IChapterWriteService svc = scope.ServiceProvider.GetRequiredService<IChapterWriteService>();
        await svc.UpdateChapterContentAsync(dto);
    }

    // --- Validation ---

    [Fact]
    public async Task CreateChapterAsync_ThrowsChapterValidationException_WhenContentEmpty()
    {
        Func<Task> act = async () => await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = _storyId,
            ChapterText = "   ",   // whitespace-only
            Rating      = Rating.E
        });

        await act.Should().ThrowAsync<ChapterValidationException>();
    }

    // --- Rating invariants (WU26) ---

    [Fact]
    public async Task CreateChapterAsync_NullRating_IsAllowedAsPrimary()
    {
        // null = inherit story rating; primary invariant passes (effective = story rating).
        int chapterId = await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = _storyId,  // E-rated story
            ChapterText = "<p>Content with inherited rating.</p>",
            Rating      = null       // inherit
        });

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Chapter? chapter = await db.Chapters.FirstOrDefaultAsync(c => c.ChapterId == chapterId);
        ChapterContent? content = await db.ChapterContents
            .FirstOrDefaultAsync(cc => cc.ChapterContentId == chapter!.PrimaryContentId);

        content!.Rating.Should().BeNull("null rating is stored as-is (inherit from story)");
    }

    [Fact]
    public async Task CreateChapterAsync_ExplicitRatingBelowStoryRating_ThrowsFloorViolation()
    {
        // Story is E-rated; floor check: E >= E ✓. But we need a T/M-rated story to test the floor.
        int tRatedStoryId = await SeedStoryAsync(_authorId, rating: Rating.T);

        Func<Task> act = async () => await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = tRatedStoryId,
            ChapterText = "<p>Content.</p>",
            Rating      = Rating.E  // E < T → floor violation
        });

        await act.Should().ThrowAsync<ChapterValidationException>("E-rated version in T-rated story violates floor");
    }

    [Fact]
    public async Task CreateChapterAsync_ExplicitRatingAboveStoryRating_ThrowsPrimaryViolation()
    {
        // First version is always primary. M in T story: floor passes (M >= T), but primary invariant fails (M != T).
        int tRatedStoryId = await SeedStoryAsync(_authorId, rating: Rating.T);

        Func<Task> act = async () => await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = tRatedStoryId,
            ChapterText = "<p>Content.</p>",
            Rating      = Rating.M  // M > T → primary invariant violation
        });

        await act.Should().ThrowAsync<ChapterValidationException>("M-rated first version in T story violates primary invariant");
    }

    [Fact]
    public async Task SetPrimaryVersionAsync_ExplicitRatingAboveStoryRating_ThrowsPrimaryViolation()
    {
        // Promote an M-rated alternate in a T-rated story → primary invariant rejects it.
        int tRatedStoryId = await SeedStoryAsync(_authorId, rating: Rating.T);
        int chapterId = await CallCreateAsync(new CreateChapterDto
        {
            StoryId     = tRatedStoryId,
            ChapterText = "<p>Primary (null/inherit = T).</p>",
            Rating      = null  // inherit = T = story rating ✓
        });

        long altId = await CallAddAlternateAsync(chapterId, new CreateChapterDto
        {
            StoryId     = tRatedStoryId,
            ChapterText = "<p>M alternate.</p>",
            Rating      = Rating.M  // M > T — valid as alternate (floor passes), but cannot be primary
        });

        using IServiceScope scope = Factory.Services.CreateScope();
        IChapterWriteService svc = scope.ServiceProvider.GetRequiredService<IChapterWriteService>();
        Func<Task> act = async () => await svc.SetPrimaryVersionAsync(chapterId, altId);

        await act.Should().ThrowAsync<ChapterValidationException>("M-rated version cannot be made primary in a T story");
    }

    // Refused, it asked for a rating that the editor already showed, on every press where nothing else was changed.
    [Fact]
    public async Task SetPrimaryVersionAsync_RatedBelowAStoryRaisedSince_InheritsTheStorysRating()
    {
        int chapterId = await CallCreateAsync(NewChapter("Raised"));
        long altId = await CallAddAlternateAsync(chapterId, NewChapter("Raised alt", Rating.T));

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Stories.Where(s => s.StoryId == _storyId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Rating, Rating.M));
        await scope.ServiceProvider.GetRequiredService<IChapterWriteService>().SetPrimaryVersionAsync(chapterId, altId);

        (await PrimaryContentIdAsync(chapterId)).Should().Be(altId);
        (await LoadChapterAsync(chapterId)).Versions.Single(v => v.ChapterContentId == altId).Rating.Should().BeNull();
    }

    // A save changes the version and then the chapter, a first publish the chapter and then its versions: without one lock
    // that both take first they would deadlock.
    [Fact]
    public async Task SetPublishedAsync_BesideASaveOfItsVersion_WaitsBeforeItTakesTheChapter()
    {
        int chapterId = await CallCreateAsync(NewChapter("Saved"));

        await WhileUncommittedAsync("SELECT 1 FROM stories FOR NO KEY UPDATE", () => CallSetPublishedAsync(chapterId, true),
            then: "SELECT 1 FROM chapters FOR NO KEY UPDATE NOWAIT");

        (await LoadChapterAsync(chapterId)).Chapter.IsPublished.Should().BeTrue();
    }

    // --- Publish anchors (owner ruling, WU-StoryLifecycle) ---

    [Fact]
    public async Task CreateChapterAsync_LeavesBothPublishDatesNull()
    {
        int chapterId = await CallCreateAsync(NewChapter("Draft chapter"));

        (Chapter chapter, List<ChapterContent> versions) = await LoadChapterAsync(chapterId);
        chapter.IsPublished.Should().BeFalse();
        chapter.FirstPublishedDate.Should().BeNull("a chapter that has never been published has no anchor");
        versions.Should().ContainSingle().Which.PublishDate.Should().BeNull(
            "the version isn't publicly readable until its chapter is published");
    }

    [Fact]
    public async Task SetPublishedAsync_FirstPublishStampsBoth_UnpublishAndRepublishKeepThem()
    {
        int chapterId = await CallCreateAsync(NewChapter("Anchor"));
        long altId = await CallAddAlternateAsync(chapterId, NewChapter("Alt before publish"));

        await CallSetPublishedAsync(chapterId, true);
        (Chapter first, List<ChapterContent> firstVersions) = await LoadChapterAsync(chapterId);
        first.FirstPublishedDate.Should().NotBeNull();
        firstVersions.Should().OnlyContain(v => v.PublishDate == first.FirstPublishedDate,
            "every version still unstamped became readable at the chapter's first publish");
        firstVersions.Select(v => v.ChapterContentId).Should().Contain(altId);

        await CallSetPublishedAsync(chapterId, false);
        await CallSetPublishedAsync(chapterId, true);
        (Chapter again, List<ChapterContent> againVersions) = await LoadChapterAsync(chapterId);
        again.FirstPublishedDate.Should().Be(first.FirstPublishedDate, "the anchor is never moved");
        againVersions.Select(v => v.PublishDate).Should().Equal(firstVersions.Select(v => v.PublishDate));
    }

    [Fact]
    public async Task SetPublishedAsync_FirstPublishMovesTheStorysUpdatedDate_UnpublishAndRepublishLeaveIt()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        IQueryable<Story> story = db.Stories.Where(s => s.StoryId == _storyId);
        DateTime old = new(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        Task AgeAsync() => story.ExecuteUpdateAsync(u => u.SetProperty(s => s.LastUpdatedDate, old));
        Task<DateTime> UpdatedAsync() => story.Select(s => s.LastUpdatedDate).SingleAsync();
        await AgeAsync();

        int chapterId = await CallCreateAsync(NewChapter("New"));
        (await UpdatedAsync()).Should().Be(old, "readers do not see a draft chapter");

        await CallSetPublishedAsync(chapterId, true);
        (await UpdatedAsync()).Should().Be((await LoadChapterAsync(chapterId)).Chapter.FirstPublishedDate!.Value);

        await AgeAsync();
        await CallSetPublishedAsync(chapterId, false);
        await CallSetPublishedAsync(chapterId, true);
        (await UpdatedAsync()).Should().Be(old, "republication is not a publication event");
    }

    [Fact]
    public async Task AddAlternateVersionAsync_StampedOnAPublishedChapter_NullOnAnUnpublishedOne()
    {
        int published = await CallCreateAsync(NewChapter("Published"));
        await CallSetPublishedAsync(published, true);
        int unpublished = await CallCreateAsync(NewChapter("Unpublished"));

        long altOnPublished = await CallAddAlternateAsync(published, NewChapter("Alt A"));
        long altOnUnpublished = await CallAddAlternateAsync(unpublished, NewChapter("Alt B"));

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.ChapterContents.SingleAsync(cc => cc.ChapterContentId == altOnPublished))
            .PublishDate.Should().NotBeNull("an alternate of a published chapter is publicly readable at once");
        (await db.ChapterContents.SingleAsync(cc => cc.ChapterContentId == altOnUnpublished))
            .PublishDate.Should().BeNull();
    }

    [Fact]
    public async Task SetPrimaryVersionAsync_PromotingANewerVersion_NeverMovesTheChapterDate()
    {
        // The live bump vector the owner ruling closed: the chapter list used to read the PRIMARY version's date,
        // so promoting a later alternate made an old chapter look newly published ("New" badge,
        // and the future new-chapter fan-out anchor).
        int chapterId = await CallCreateAsync(NewChapter("Old chapter"));
        await CallSetPublishedAsync(chapterId, true);
        DateTime anchor = new(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Chapters.Where(c => c.ChapterId == chapterId)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.FirstPublishedDate, anchor));
            await db.ChapterContents.Where(cc => cc.ChapterId == chapterId)
                .ExecuteUpdateAsync(u => u.SetProperty(cc => cc.PublishDate, anchor));
        }

        long newer = await CallAddAlternateAsync(chapterId, NewChapter("Rewrite")); // stamped now
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            IChapterWriteService svc = scope.ServiceProvider.GetRequiredService<IChapterWriteService>();
            await svc.SetPrimaryVersionAsync(chapterId, newer);
        }

        (Chapter chapter, _) = await LoadChapterAsync(chapterId);
        chapter.FirstPublishedDate.Should().Be(anchor);

        using IServiceScope readScope = Factory.Services.CreateScope();
        IChapterReadService reads = readScope.ServiceProvider.GetRequiredService<IChapterReadService>();
        ChapterListEntryDto entry = (await reads.GetChapterListAsync(_storyId)).Single(c => c.ChapterId == chapterId);
        entry.PublishDate.Should().Be(anchor, "the chapter list's date is the chapter anchor, not the primary version's");
    }

    private CreateChapterDto NewChapter(string title, Rating? rating = null) => new()
    {
        StoryId = _storyId, // AddAlternateVersionAsync ignores it (the chapter id decides)
        Title = title,
        ChapterText = $"<p>{title} text.</p>",
        Rating = rating,
    };

    private async Task CallSetPublishedAsync(int chapterId, bool isPublished)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IChapterWriteService svc = scope.ServiceProvider.GetRequiredService<IChapterWriteService>();
        await svc.SetPublishedAsync(chapterId, isPublished);
    }

    private async Task<(Chapter Chapter, List<ChapterContent> Versions)> LoadChapterAsync(int chapterId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Chapter chapter = await db.Chapters.SingleAsync(c => c.ChapterId == chapterId);
        List<ChapterContent> versions = await db.ChapterContents
            .Where(cc => cc.ChapterId == chapterId).OrderBy(cc => cc.SortOrder).ToListAsync();
        return (chapter, versions);
    }

    // --- Helpers ---

    private async Task<int> CallCreateAsync(CreateChapterDto dto)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IChapterWriteService svc = scope.ServiceProvider.GetRequiredService<IChapterWriteService>();
        return await svc.CreateChapterAsync(dto);
    }

    private async Task<long> CallAddAlternateAsync(int chapterId, CreateChapterDto dto)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IChapterWriteService svc = scope.ServiceProvider.GetRequiredService<IChapterWriteService>();
        return await svc.AddAlternateVersionAsync(chapterId, dto);
    }

}
