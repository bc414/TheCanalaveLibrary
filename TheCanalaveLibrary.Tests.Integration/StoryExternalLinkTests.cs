using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Integration tests for the "Also posted on" external links (reframe, WU38d):
/// the seeded <c>ExternalPlatform</c> lookup, write-service sync semantics (new links start
/// Unverified; unchanged links keep their status; editing a verified link's URL resets it),
/// URL validation, and the story-page projection. Tier: Integration (real Testcontainers
/// Postgres — seed data + sync SQL must be real).
/// </summary>
[Collection("Postgres")]
public class StoryExternalLinkTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _authorId;
    private int _settingTagId;
    private int _genreTagId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _authorId = await SeedUserAsync();
        SetActiveUser(_authorId);

        // CanSave requires a Setting + Genre tag (FK parents per testing.md).
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..8];
        Tag settingTag = new() { TagName = $"Link Setting {suffix}", TagTypeId = TagTypeEnum.Setting };
        Tag genreTag = new() { TagName = $"Link Genre {suffix}", TagTypeId = TagTypeEnum.Genre };
        db.Tags.AddRange(settingTag, genreTag);
        await db.SaveChangesAsync();
        _settingTagId = settingTag.TagId;
        _genreTagId = genreTag.TagId;
    }

    private CreateStoryDTO NewStoryDto(params StoryExternalLinkEditDto[] links) => new()
    {
        Title = $"Linked Story {Guid.NewGuid():N}",
        ShortDescription = "test",
        LongDescription = "<p>long enough</p>",
        Rating = Rating.E,
        StoryTags =
        [
            new StoryTagDTO { TagId = _settingTagId, TagTypeEnum = TagTypeEnum.Setting, Priority = TagPriority.Primary },
            new StoryTagDTO { TagId = _genreTagId, TagTypeEnum = TagTypeEnum.Genre, Priority = TagPriority.Primary }
        ],
        ExternalLinks = links.ToList()
    };

    private async Task<int> CreateStoryWithLinksAsync(params StoryExternalLinkEditDto[] links)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IStoryWriteService write = scope.ServiceProvider.GetRequiredService<IStoryWriteService>();
        return await write.CreateStoryAsync(NewStoryDto(links));
    }

    private async Task<StoryUpdateDTO> GetForEditAsync(int storyId)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IStoryReadService read = scope.ServiceProvider.GetRequiredService<IStoryReadService>();
        return (await read.GetStoryForEditAsync(storyId))!;
    }

    private async Task UpdateAsync(StoryUpdateDTO dto)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IStoryWriteService write = scope.ServiceProvider.GetRequiredService<IStoryWriteService>();
        await write.UpdateStoryAsync(dto);
    }

    // ── Seeded lookup ────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetExternalPlatformsAsync_ReturnsSeededLookup_WithOtherLast()
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IStoryReadService read = scope.ServiceProvider.GetRequiredService<IStoryReadService>();

        IReadOnlyList<ExternalPlatformDto> platforms = await read.GetExternalPlatformsAsync();

        platforms.Should().HaveCount(7);
        platforms.Select(p => p.Name).Should().Contain(
            ["Archive of Our Own", "FanFiction.Net", "Wattpad", "Other"]);
        platforms.Single(p => p.Name == "Other").DomainPattern.Should().BeNull();
        platforms.Single(p => p.Name == "Archive of Our Own").DomainPattern
            .Should().Be("archiveofourown.org");
        platforms.Where(p => !p.SupportsVerification).Should().ContainSingle().Which.Name.Should().Be("Other");
    }

    // ── Create + projection ──────────────────────────────────────────────────────

    [Fact]
    public async Task CreateStory_WithLinks_RowsStartUnverified_AndProjectIntoStoryDetails()
    {
        int storyId = await CreateStoryWithLinksAsync(
            new StoryExternalLinkEditDto { ExternalPlatformId = 1, Url = "https://archiveofourown.org/works/123" },
            new StoryExternalLinkEditDto { ExternalPlatformId = 2, Url = "https://www.fanfiction.net/s/456" });

        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IStoryReadService read = scope.ServiceProvider.GetRequiredService<IStoryReadService>();
        StoryDetailsDTO? details = await read.GetStoryByIdAsync(storyId);

        details!.ExternalLinks.Should().HaveCount(2);
        details.ExternalLinks.Should().OnlyContain(l => !l.IsReviewed,
            "new links always start Unverified — per-link review is moderator-granted (WU39)");
        details.ExternalLinks.Select(l => l.PlatformName)
            .Should().Contain(["Archive of Our Own", "FanFiction.Net"]);
    }

    // A link whose address was changed is a new row, and one whose review was asked for, written again, stands last in the table.
    [Fact]
    public async Task AStorysLinks_ComeBackInTheOrderTheAuthorPutThem_AfterEachSave()
    {
        List<StoryExternalLinkEditDto> links =
        [
            new() { ExternalPlatformId = 7, Url = "https://b.test/part-1" },
            new() { ExternalPlatformId = 1, Url = "https://archiveofourown.org/works/9" },
            new() { ExternalPlatformId = 7, Url = "https://a.test/part-2" }
        ];
        int storyId = await CreateStoryWithLinksAsync([.. links]);
        await ShouldComeBackAsync();

        links[0].Url = "https://b.test/corrected";
        (links[1], links[2]) = (links[2], links[1]);
        StoryUpdateDTO edit = await GetForEditAsync(storyId);
        edit.ExternalLinks = links;
        await UpdateAsync(edit);
        await ShouldComeBackAsync();

        async Task ShouldComeBackAsync()
        {
            string[] urls = [.. links.Select(l => l.Url)];
            await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().StoryExternalLinks.Where(l => l.Url == urls[0])
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.DateVerificationRequested, DateTime.UtcNow));

            (await GetForEditAsync(storyId)).ExternalLinks.Select(l => l.Url).Should().Equal(urls);
            StoryDetailsDTO? details = await scope.ServiceProvider.GetRequiredService<IStoryReadService>().GetStoryByIdAsync(storyId);
            details!.ExternalLinks.Select(l => l.Url).Should().Equal(urls);
        }
    }

    [Fact]
    public async Task CreateStory_BlankAndDuplicateLinkRows_AreDropped()
    {
        int storyId = await CreateStoryWithLinksAsync(
            new StoryExternalLinkEditDto { ExternalPlatformId = 1, Url = "https://archiveofourown.org/works/123" },
            new StoryExternalLinkEditDto { ExternalPlatformId = 1, Url = "https://archiveofourown.org/works/123" },
            new StoryExternalLinkEditDto { ExternalPlatformId = 7, Url = "   " });

        StoryUpdateDTO edit = await GetForEditAsync(storyId);
        edit.ExternalLinks.Should().HaveCount(1, "duplicates and blank rows never reach the table");
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("\\\\\u200E")] // The framework's own parse throws for this one.
    [InlineData("https://\u200E")] // The framework takes this one, though it names no host.
    public async Task CreateStory_InvalidUrl_ThrowsValidation(string url)
    {
        Func<Task> act = () => CreateStoryWithLinksAsync(
            new StoryExternalLinkEditDto { ExternalPlatformId = 7, Url = url });

        (await act.Should().ThrowAsync<StoryValidationException>())
            .Which.Errors.Should().Equal($"\"{url}\" isn't a valid web address (must start with http:// or https://).");
    }

    [Fact]
    public async Task CreateStory_UnknownPlatform_ThrowsValidationNamingIt_NotAnFkFault()
    {
        Func<Task> act = () => CreateStoryWithLinksAsync(
            new StoryExternalLinkEditDto { ExternalPlatformId = 999, Url = "https://example.com/s" });

        (await act.Should().ThrowAsync<StoryValidationException>())
            .Which.Errors.Should().Contain("Link platform(s) 999 don't exist.");
    }

    [Fact]
    public async Task ALink_OnAnotherSiteThanItsPlatforms_IsRefusedNamingTheSiteExpected_OnCreateAndOnEdit()
    {
        StoryExternalLinkEditDto elsewhere = new() { ExternalPlatformId = 1, Url = "https://example.com/works/123" };
        string[] refusal =
            ["\"https://example.com/works/123\" isn't on archiveofourown.org, Archive of Our Own's site. Correct the address, or choose another platform for it."];

        (await FluentActions.Awaiting(() => CreateStoryWithLinksAsync(elsewhere)).Should().ThrowAsync<StoryValidationException>())
            .Which.Errors.Should().Equal(refusal);

        elsewhere.ExternalPlatformId = 7; // "Other" has no site of its own
        int storyId = await CreateStoryWithLinksAsync(elsewhere);
        StoryUpdateDTO edit = await GetForEditAsync(storyId);
        edit.ExternalLinks.Single().ExternalPlatformId = 1;

        (await FluentActions.Awaiting(() => UpdateAsync(edit)).Should().ThrowAsync<StoryValidationException>())
            .Which.Errors.Should().Equal(refusal);
        (await GetForEditAsync(storyId)).ExternalLinks.Single().ExternalPlatformId.Should().Be(7);
    }

    [Fact]
    public async Task ALinkStoredAsOther_IsNamedOnTheStorysPageByItsAddressesSite()
    {
        int storyId = await CreateStoryWithLinksAsync(
            new StoryExternalLinkEditDto { ExternalPlatformId = 7, Url = "https://example.com/works/123" },
            new StoryExternalLinkEditDto { ExternalPlatformId = 2, Url = "https://www.fanfiction.net/s/456" },
            new StoryExternalLinkEditDto { ExternalPlatformId = 7, Url = "https://stories.example.org/9" });

        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        StoryDetailsDTO? details = await scope.ServiceProvider.GetRequiredService<IStoryReadService>().GetStoryByIdAsync(storyId);

        details!.ExternalLinks.Select(l => l.PlatformName).Should().Equal("example.com", "FanFiction.Net", "stories.example.org");
    }

    [Fact]
    public async Task OneAddress_UnderTwoPlatforms_IsRefusedByName_OnCreateAndOnEdit()
    {
        StoryExternalLinkEditDto link = new() { ExternalPlatformId = 1, Url = "https://archiveofourown.org/works/123" };
        StoryExternalLinkEditDto again = new() { ExternalPlatformId = 7, Url = " https://archiveofourown.org/works/123 " };
        const string refusal = "\"https://archiveofourown.org/works/123\" is listed twice, under different platforms. Keep one of them.";

        (await FluentActions.Awaiting(() => CreateStoryWithLinksAsync(link, again)).Should().ThrowAsync<StoryValidationException>())
            .Which.Errors.Should().Equal(refusal);

        int storyId = await CreateStoryWithLinksAsync(link);
        StoryUpdateDTO edit = await GetForEditAsync(storyId);
        edit.ExternalLinks.Add(again);

        (await FluentActions.Awaiting(() => UpdateAsync(edit)).Should().ThrowAsync<StoryValidationException>())
            .Which.Errors.Should().Equal(refusal);
        (await GetForEditAsync(storyId)).ExternalLinks.Should().ContainSingle();
    }

    // ── Update sync semantics ────────────────────────────────────────────────────

    [Fact]
    public async Task UpdateStory_UnchangedLinkKeepsVerification_ChangedUrlResetsIt()
    {
        int storyId = await CreateStoryWithLinksAsync(
            new StoryExternalLinkEditDto { ExternalPlatformId = 1, Url = "https://archiveofourown.org/works/123" },
            new StoryExternalLinkEditDto { ExternalPlatformId = 2, Url = "https://www.fanfiction.net/s/456" });

        // Moderator verifies both (direct DB — the WU39 workflow isn't built yet).
        using (IServiceScope dbScope = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = dbScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            foreach (StoryExternalLink link in db.StoryExternalLinks.Where(l => l.StoryId == storyId))
            {
                link.VerificationStatus = VerificationStatusEnum.Verified;
            }
            await db.SaveChangesAsync();
        }

        // Author edits: AO3 link unchanged, FFN link's URL changed.
        StoryUpdateDTO edit = await GetForEditAsync(storyId);
        edit.ExternalLinks.Single(l => l.ExternalPlatformId == 2).Url = "https://www.fanfiction.net/s/789";
        await UpdateAsync(edit);

        using IServiceScope verifyScope = Factory.Services.CreateScope();
        ApplicationDbContext verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        List<StoryExternalLink> rows = verifyDb.StoryExternalLinks.Where(l => l.StoryId == storyId).ToList();

        rows.Should().HaveCount(2);
        rows.Single(l => l.ExternalPlatformId == 1).VerificationStatus
            .Should().Be(VerificationStatusEnum.Verified, "an untouched link keeps its checkmark");
        rows.Single(l => l.ExternalPlatformId == 2).VerificationStatus
            .Should().Be(VerificationStatusEnum.Unverified,
                "changing a verified link's URL resets verification — it's a different claim");
        rows.Single(l => l.ExternalPlatformId == 2).Url.Should().Be("https://www.fanfiction.net/s/789");
    }

    [Fact]
    public async Task UpdateStory_ChangedUrl_AlsoClearsDateVerificationRequested()
    {
        // WU39: editing a verified link's URL resets VerificationStatus (asserted above) via the
        // existing delete+add resync — this asserts the resync also clears the per-link
        // verification-REQUESTED marker, not just the status, since the re-added row is a fresh
        // entity with no DateVerificationRequested set.
        int storyId = await CreateStoryWithLinksAsync(
            new StoryExternalLinkEditDto { ExternalPlatformId = 1, Url = "https://archiveofourown.org/works/123" });

        using (IServiceScope dbScope = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = dbScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            StoryExternalLink link = db.StoryExternalLinks.Single(l => l.StoryId == storyId);
            link.VerificationStatus = VerificationStatusEnum.Verified;
            link.DateVerificationRequested = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        StoryUpdateDTO edit = await GetForEditAsync(storyId);
        edit.ExternalLinks.Single().Url = "https://archiveofourown.org/works/999";
        await UpdateAsync(edit);

        using IServiceScope verifyScope = Factory.Services.CreateScope();
        ApplicationDbContext verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        StoryExternalLink after = verifyDb.StoryExternalLinks.Single(l => l.StoryId == storyId);

        after.VerificationStatus.Should().Be(VerificationStatusEnum.Unverified);
        after.DateVerificationRequested.Should().BeNull("the re-added row is a fresh entity — the old request is gone with the old URL claim");
    }

    [Fact]
    public async Task UpdateStory_RemovedLinkRow_IsDeleted()
    {
        int storyId = await CreateStoryWithLinksAsync(
            new StoryExternalLinkEditDto { ExternalPlatformId = 1, Url = "https://archiveofourown.org/works/123" },
            new StoryExternalLinkEditDto { ExternalPlatformId = 2, Url = "https://www.fanfiction.net/s/456" });

        StoryUpdateDTO edit = await GetForEditAsync(storyId);
        edit.ExternalLinks.RemoveAll(l => l.ExternalPlatformId == 2);
        await UpdateAsync(edit);

        StoryUpdateDTO after = await GetForEditAsync(storyId);
        after.ExternalLinks.Should().ContainSingle()
            .Which.ExternalPlatformId.Should().Be((short)1);
    }

    // ── Original dates round-trip ────────────────────────────────────────────────

    [Fact]
    public async Task OriginalDates_RoundTripThroughEditAndDisplay()
    {
        int storyId = await CreateStoryWithLinksAsync();

        StoryUpdateDTO edit = await GetForEditAsync(storyId);
        edit.OriginalPublishedDate = new DateOnly(2009, 5, 17);
        edit.OriginalLastUpdatedDate = new DateOnly(2014, 11, 2);
        await UpdateAsync(edit);

        StoryUpdateDTO after = await GetForEditAsync(storyId);
        after.OriginalPublishedDate.Should().Be(new DateOnly(2009, 5, 17));
        after.OriginalLastUpdatedDate.Should().Be(new DateOnly(2014, 11, 2));

        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IStoryReadService read = scope.ServiceProvider.GetRequiredService<IStoryReadService>();
        StoryDetailsDTO? details = await read.GetStoryByIdAsync(storyId);
        details!.OriginalPublishDate.Should().Be(new DateOnly(2009, 5, 17));
        details.OriginalLastUpdatedDate.Should().Be(new DateOnly(2014, 11, 2));
    }

    [Fact]
    public async Task AnOriginalLastUpdate_BeforeTheOriginalPublication_IsRefused_OnCreateAndOnEdit()
    {
        const string refusal = "The original last update can't be before the story was originally published.";
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IStoryWriteService write = scope.ServiceProvider.GetRequiredService<IStoryWriteService>();
        CreateStoryDTO created = NewStoryDto();
        (created.OriginalPublishedDate, created.OriginalLastUpdatedDate) = (new DateOnly(2014, 11, 2), new DateOnly(2009, 5, 17));

        (await FluentActions.Awaiting(() => write.CreateStoryAsync(created)).Should().ThrowAsync<StoryValidationException>())
            .Which.Errors.Should().Equal(refusal);

        StoryUpdateDTO edit = await GetForEditAsync(await CreateStoryWithLinksAsync());
        (edit.OriginalPublishedDate, edit.OriginalLastUpdatedDate) = (new DateOnly(2014, 11, 2), new DateOnly(2009, 5, 17));

        (await FluentActions.Awaiting(() => UpdateAsync(edit)).Should().ThrowAsync<StoryValidationException>())
            .Which.Errors.Should().Equal(refusal);
        (await GetForEditAsync(edit.StoryId)).OriginalPublishedDate.Should().BeNull("a refused save stores nothing");
    }
}
