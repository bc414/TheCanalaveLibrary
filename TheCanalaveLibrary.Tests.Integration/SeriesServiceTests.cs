using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Integration tests for <see cref="ISeriesWriteService"/> / <see cref="ISeriesReadService"/>
/// (WU41). Covers: series CRUD + owner-gating, duplicate-name rejection (per-author,
/// not global), membership add/remove/reorder (own-stories-only rule), cascade delete, and the
/// viewer-visible-counting rule for <see cref="StorySeriesMembershipDto"/> (Position/Count/Prev/Next
/// must reflect only members surviving the viewer's ContentRating filter — the owner's settled
/// decision).
///
/// <b>Per-test seeding:</b> every test seeds users and stories via <c>SeedUserAsync</c> /
/// <c>SeedStoryAsync</c>; Respawn resets the DB between every test — see testing.md.
///
/// Tier: Integration (real Testcontainers Postgres via <see cref="PostgresFixture"/>).
/// </summary>
[Collection("Postgres")]
public class SeriesServiceTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _authorId;
    private int _otherUserId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _authorId    = await SeedUserAsync("author");
        _otherUserId = await SeedUserAsync("other");
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Series CRUD
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CreateSeries_Owner_InsertsSeriesRow()
    {
        SetActiveUser(_authorId);

        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "The Kanto Chronicles" });

        SeriesDetailDto? detail = await GetSeriesAsync(seriesId);
        detail.Should().NotBeNull();
        detail!.Name.Should().Be("The Kanto Chronicles");
        detail.AuthorId.Should().Be(_authorId);
        detail.OrderedStoryIds.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateSeries_Anonymous_ThrowsInvalidOperation()
    {
        SetActiveUser(FakeActiveUserContext.Anonymous());
        Func<Task> act = () => CreateSeriesAsync(new CreateSeriesDto { Name = "Anon Series" });
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task CreateSeries_EmptyName_ThrowsSeriesValidationException()
    {
        SetActiveUser(_authorId);
        Func<Task> act = () => CreateSeriesAsync(new CreateSeriesDto { Name = "" });
        await act.Should().ThrowAsync<SeriesValidationException>();
    }

    [Fact]
    public async Task CreateSeries_DuplicateNameForSameAuthor_ThrowsSeriesValidationException()
    {
        SetActiveUser(_authorId);
        await CreateSeriesAsync(new CreateSeriesDto { Name = "Kanto Chronicles" });

        Func<Task> act = () => CreateSeriesAsync(new CreateSeriesDto { Name = "kanto chronicles" }); // case-insensitive
        await act.Should().ThrowAsync<SeriesValidationException>();
    }

    [Fact]
    public async Task CreateSeries_SameNameDifferentAuthor_Succeeds()
    {
        SetActiveUser(_authorId);
        await CreateSeriesAsync(new CreateSeriesDto { Name = "Shared Name" });

        SetActiveUser(_otherUserId);
        // Uniqueness is per-author, not global.
        Func<Task> act = () => CreateSeriesAsync(new CreateSeriesDto { Name = "Shared Name" });
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task UpdateSeries_Owner_ChangesNameAndDescription()
    {
        SetActiveUser(_authorId);
        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "Original Name" });

        await UpdateSeriesAsync(new UpdateSeriesDto
        {
            SeriesId    = seriesId,
            Name        = "Updated Name",
            Description = "New description."
        });

        SeriesDetailDto? detail = await GetSeriesAsync(seriesId);
        detail!.Name.Should().Be("Updated Name");
        detail.Description.Should().Be("New description.");
    }

    [Fact]
    public async Task Description_IsStoredAsTyped_AndMeasuredAsTyped()
    {
        SetActiveUser(_authorId);
        string typed = "Fire & Ice <3\n<b>bold</b> &amp; ".PadRight(SeriesConstants.MaxDescriptionLength, '&');

        int created = await CreateSeriesAsync(new CreateSeriesDto { Name = "Created", Description = typed });
        int updated = await CreateSeriesAsync(new CreateSeriesDto { Name = "Updated" });
        await UpdateSeriesAsync(new UpdateSeriesDto { SeriesId = updated, Name = "Updated", Description = typed });

        (await GetSeriesAsync(created))!.Description.Should().Be(typed);
        (await GetSeriesAsync(updated))!.Description.Should().Be(typed);
    }

    [Fact]
    public async Task UpdateSeries_NonOwner_ThrowsUnauthorizedAccess()
    {
        SetActiveUser(_authorId);
        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "Locked Series" });

        SetActiveUser(_otherUserId);
        Func<Task> act = () => UpdateSeriesAsync(new UpdateSeriesDto { SeriesId = seriesId, Name = "Hacked Name" });
        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task DeleteSeries_Owner_RemovesSeriesAndCascadesEntries()
    {
        SetActiveUser(_authorId);
        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "Temp Series" });
        int storyId = await SeedStoryAsync(authorId: _authorId);
        await AddStoryAsync(seriesId, storyId);

        await DeleteSeriesAsync(seriesId);

        (await GetSeriesAsync(seriesId)).Should().BeNull();

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.SeriesEntries.AnyAsync(se => se.SeriesId == seriesId)).Should().BeFalse(
            "SeriesEntry rows must cascade when the Series is deleted");
        (await db.Stories.AnyAsync(s => s.StoryId == storyId)).Should().BeTrue(
            "deleting a series must not delete its member stories");
    }

    [Fact]
    public async Task DeleteSeries_NonOwner_ThrowsUnauthorizedAccess()
    {
        SetActiveUser(_authorId);
        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "Series" });

        SetActiveUser(_otherUserId);
        Func<Task> act = () => DeleteSeriesAsync(seriesId);
        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Membership — add / remove / reorder
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AddStory_OwnStory_AppendsAtNextOrderIndex()
    {
        SetActiveUser(_authorId);
        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "Series" });
        int story1 = await SeedStoryAsync(authorId: _authorId);
        int story2 = await SeedStoryAsync(authorId: _authorId);

        await AddStoryAsync(seriesId, story1);
        await AddStoryAsync(seriesId, story2);

        SeriesDetailDto? detail = await GetSeriesAsync(seriesId);
        detail!.OrderedStoryIds.Should().Equal(story1, story2);
    }

    [Fact]
    public async Task AddStory_NonOwnerOfSeries_ThrowsUnauthorizedAccess()
    {
        SetActiveUser(_authorId);
        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "Series" });
        int storyId = await SeedStoryAsync(authorId: _otherUserId);

        SetActiveUser(_otherUserId);
        Func<Task> act = () => AddStoryAsync(seriesId, storyId);
        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task AddStory_StoryOwnedByDifferentAuthor_ThrowsUnauthorizedAccess()
    {
        // A series holds only the owner's own stories (WU41 settled decision) — even the series
        // owner cannot add someone else's story.
        SetActiveUser(_authorId);
        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "Series" });
        int otherStoryId = await SeedStoryAsync(authorId: _otherUserId);

        Func<Task> act = () => AddStoryAsync(seriesId, otherStoryId);
        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task AddStory_Idempotent_DoesNotDuplicate()
    {
        SetActiveUser(_authorId);
        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "Series" });
        int storyId = await SeedStoryAsync(authorId: _authorId);

        await AddStoryAsync(seriesId, storyId);
        await AddStoryAsync(seriesId, storyId); // second call — idempotent

        SeriesDetailDto? detail = await GetSeriesAsync(seriesId);
        detail!.OrderedStoryIds.Should().ContainSingle();
    }

    [Fact]
    public async Task RemoveStory_Owner_RemovesEntry()
    {
        SetActiveUser(_authorId);
        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "Series" });
        int storyId = await SeedStoryAsync(authorId: _authorId);
        await AddStoryAsync(seriesId, storyId);

        await RemoveStoryAsync(seriesId, storyId);

        SeriesDetailDto? detail = await GetSeriesAsync(seriesId);
        detail!.OrderedStoryIds.Should().BeEmpty();
    }

    [Fact]
    public async Task RemoveStory_Idempotent_NonMember_NoThrow()
    {
        SetActiveUser(_authorId);
        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "Series" });
        int storyId = await SeedStoryAsync(authorId: _authorId);

        // storyId was never added — Remove should be a no-op.
        Func<Task> act = () => RemoveStoryAsync(seriesId, storyId);
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Swap_ThroughTheWasmClient_KeepsAMoveAnotherTabMade()
    {
        // A move used to send its page's whole order, so one made from a page loaded before another tab's
        // move put the old order back.
        (int seriesId, int[] s) = await SeedSeriesOfAsync(4);
        ClientSeriesWriteService client = new(Factory.CreateClient());

        await client.SwapStoriesAsync(seriesId, s[0], s[1]);
        await client.SwapStoriesAsync(seriesId, s[2], s[3]);

        (await GetSeriesAsync(seriesId))!.OrderedStoryIds.Should().Equal(s[1], s[0], s[3], s[2]);
    }

    [Fact]
    public async Task Swap_APairThatNoLongerStandsSo_IsRefused_AndMovesNothing()
    {
        (int seriesId, int[] s) = await SeedSeriesOfAsync(3);
        await SwapAsync(seriesId, s[0], s[1]);
        int neverAMember = await SeedStoryAsync(authorId: _authorId);

        foreach ((int upper, int lower) in new[] { (s[0], s[1]), (s[1], s[2]), (s[2], neverAMember), (s[0], s[0]) })
            await FluentActions.Awaiting(() => SwapAsync(seriesId, upper, lower))
                .Should().ThrowAsync<SeriesValidationException>("{0} above {1} is not the stored order", upper, lower);
        SetActiveUser(_otherUserId);
        await FluentActions.Awaiting(() => SwapAsync(seriesId, s[1], s[0]))
            .Should().ThrowAsync<UnauthorizedAccessException>("the series is another user's");

        (await GetSeriesAsync(seriesId))!.OrderedStoryIds.Should().Equal(s[1], s[0], s[2]);
    }

    [Fact]
    public async Task Swap_WithATakenDownStoryBetweenThePair_KeepsItsPlace()
    {
        // The owner's list does not show the hidden story, so to the owner the pair stands together.
        (int seriesId, int[] s) = await SeedSeriesOfAsync(3);
        using (IServiceScope scope = Factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Stories
                .Where(x => x.StoryId == s[1]).ExecuteUpdateAsync(u => u.SetProperty(x => x.IsTakenDown, true));

        await SwapAsync(seriesId, s[0], s[2]);

        (await GetSeriesAsync(seriesId))!.OrderedStoryIds.Should().Equal(s[2], s[1], s[0]);
    }

    [Fact]
    public async Task Swap_TwoEntriesThatHoldOneOrderValue_ChangePlaces()
    {
        (int seriesId, int[] s) = await SeedSeriesOfAsync(3);
        using (IServiceScope scope = Factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().SeriesEntries
                .ExecuteUpdateAsync(u => u.SetProperty(se => se.OrderIndex, 1));

        await SwapAsync(seriesId, s[1], s[2]);

        (await GetSeriesAsync(seriesId))!.OrderedStoryIds.Should().Equal(s[0], s[2], s[1]);
    }

    /// <summary>A move from another tab is still being stored when this one comes. Without the lock a mix of both orders
    /// was stored, and both were answered as done.</summary>
    [Fact]
    public async Task Swap_WhileAnotherMoveIsStored_GoesByTheOrderThatLeft()
    {
        (int seriesId, int[] s) = await SeedSeriesOfAsync(3);

        await WhileUncommittedAsync($"""
            SELECT 1 FROM series WHERE series_id = {seriesId} FOR NO KEY UPDATE;
            UPDATE series_entries SET order_index = 1 - order_index WHERE story_id IN ({s[0]}, {s[1]});
            """, () => FluentActions.Awaiting(() => SwapAsync(seriesId, s[1], s[2]))
                .Should().ThrowAsync<SeriesValidationException>("the second story no longer stands above the third"));

        (await GetSeriesAsync(seriesId))!.OrderedStoryIds.Should().Equal(s[1], s[0], s[2]);
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Reads — GetSeriesByAuthorAsync
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetSeriesByAuthor_ReturnsOnlyThatAuthorsSeries()
    {
        SetActiveUser(_authorId);
        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "Mine" });

        SetActiveUser(_otherUserId);
        await CreateSeriesAsync(new CreateSeriesDto { Name = "Theirs" });

        IReadOnlyList<SeriesListingDto> mine = await GetSeriesByAuthorAsync(_authorId);
        mine.Should().ContainSingle(s => s.SeriesId == seriesId && s.Name == "Mine");
    }

    [Fact]
    public async Task GetSeriesByAuthor_StoryCount_ReflectsMemberCount()
    {
        SetActiveUser(_authorId);
        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "Series" });
        int storyId = await SeedStoryAsync(authorId: _authorId);
        await AddStoryAsync(seriesId, storyId);

        IReadOnlyList<SeriesListingDto> mine = await GetSeriesByAuthorAsync(_authorId);
        mine.Should().ContainSingle(s => s.SeriesId == seriesId).Which.StoryCount.Should().Be(1);
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Reads — GetMembershipsForStoryAsync (viewer-visible Position/Count/Prev/Next)
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetMemberships_StoryNotInAnySeries_ReturnsEmpty()
    {
        int storyId = await SeedStoryAsync(authorId: _authorId);

        IReadOnlyList<StorySeriesMembershipDto> memberships = await GetMembershipsAsync(storyId);
        memberships.Should().BeEmpty();
    }

    [Fact]
    public async Task GetMemberships_SingleSeries_ReturnsPositionCountPrevNext()
    {
        SetActiveUser(_authorId);
        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "Trilogy" });
        int story1 = await SeedStoryAsync(authorId: _authorId);
        int story2 = await SeedStoryAsync(authorId: _authorId);
        int story3 = await SeedStoryAsync(authorId: _authorId);
        await AddStoryAsync(seriesId, story1);
        await AddStoryAsync(seriesId, story2);
        await AddStoryAsync(seriesId, story3);

        IReadOnlyList<StorySeriesMembershipDto> memberships = await GetMembershipsAsync(story2);

        memberships.Should().ContainSingle();
        StorySeriesMembershipDto m = memberships[0];
        m.SeriesId.Should().Be(seriesId);
        m.SeriesName.Should().Be("Trilogy");
        m.Position.Should().Be(2);
        m.Count.Should().Be(3);
        m.PrevStoryId.Should().Be(story1);
        m.NextStoryId.Should().Be(story3);
    }

    [Fact]
    public async Task GetMemberships_FirstStory_HasNoPrev()
    {
        SetActiveUser(_authorId);
        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "Series" });
        int story1 = await SeedStoryAsync(authorId: _authorId);
        int story2 = await SeedStoryAsync(authorId: _authorId);
        await AddStoryAsync(seriesId, story1);
        await AddStoryAsync(seriesId, story2);

        StorySeriesMembershipDto m = (await GetMembershipsAsync(story1)).Single();
        m.Position.Should().Be(1);
        m.PrevStoryId.Should().BeNull();
        m.NextStoryId.Should().Be(story2);
    }

    [Fact]
    public async Task GetMemberships_LastStory_HasNoNext()
    {
        SetActiveUser(_authorId);
        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "Series" });
        int story1 = await SeedStoryAsync(authorId: _authorId);
        int story2 = await SeedStoryAsync(authorId: _authorId);
        await AddStoryAsync(seriesId, story1);
        await AddStoryAsync(seriesId, story2);

        StorySeriesMembershipDto m = (await GetMembershipsAsync(story2)).Single();
        m.Position.Should().Be(2);
        m.NextStoryId.Should().BeNull();
        m.PrevStoryId.Should().Be(story1);
    }

    [Fact]
    public async Task GetMemberships_StoryInMultipleSeries_ReturnsOneEntryPerSeries()
    {
        // WU41 settled decision: a story may belong to more than one series.
        SetActiveUser(_authorId);
        int storyId = await SeedStoryAsync(authorId: _authorId);

        int seriesA = await CreateSeriesAsync(new CreateSeriesDto { Name = "Series A" });
        int seriesB = await CreateSeriesAsync(new CreateSeriesDto { Name = "Series B" });
        await AddStoryAsync(seriesA, storyId);
        await AddStoryAsync(seriesB, storyId);

        IReadOnlyList<StorySeriesMembershipDto> memberships = await GetMembershipsAsync(storyId);

        memberships.Should().HaveCount(2);
        memberships.Select(m => m.SeriesId).Should().BeEquivalentTo([seriesA, seriesB]);
    }

    [Fact]
    public async Task GetMemberships_MatureMemberHiddenFromMatureDisabledViewer_ExcludedFromPositionCountAndNext()
    {
        // The settled counting rule (owner ruling): Position/Count/Prev/Next reflect
        // only members the *viewer* can see, not the raw SeriesEntry set. Series order: E, M, T.
        SetActiveUser(_authorId);
        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "Mixed Rating Series" });
        int eStory = await SeedStoryAsync(authorId: _authorId, rating: Rating.E);
        int mStory = await SeedStoryAsync(authorId: _authorId, rating: Rating.M);
        int tStory = await SeedStoryAsync(authorId: _authorId, rating: Rating.T);
        await AddStoryAsync(seriesId, eStory);
        await AddStoryAsync(seriesId, mStory);
        await AddStoryAsync(seriesId, tStory);

        // A different, mature-disabled viewer looks at the E story.
        SetActiveUser(FakeActiveUserContext.AuthenticatedUser(_otherUserId, showMatureContent: false));
        StorySeriesMembershipDto m = (await GetMembershipsAsync(eStory)).Single();

        m.Position.Should().Be(1, "the M-rated middle entry is invisible to this viewer");
        m.Count.Should().Be(2, "only E and T are visible — M is filtered out");
        m.PrevStoryId.Should().BeNull();
        m.NextStoryId.Should().Be(tStory, "Next must skip the hidden M-rated entry, never link to it");
    }

    [Fact]
    public async Task GetMemberships_MatureMemberVisible_WhenViewerShowsMatureContent()
    {
        SetActiveUser(_authorId);
        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "Mixed Rating Series" });
        int eStory = await SeedStoryAsync(authorId: _authorId, rating: Rating.E);
        int mStory = await SeedStoryAsync(authorId: _authorId, rating: Rating.M);
        await AddStoryAsync(seriesId, eStory);
        await AddStoryAsync(seriesId, mStory);

        SetActiveUser(FakeActiveUserContext.AuthenticatedUser(_otherUserId, showMatureContent: true));
        StorySeriesMembershipDto m = (await GetMembershipsAsync(eStory)).Single();

        m.Count.Should().Be(2);
        m.NextStoryId.Should().Be(mStory);
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Private helpers — service calls
    // ─────────────────────────────────────────────────────────────────────────────

    private async Task<int> CreateSeriesAsync(CreateSeriesDto dto)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ISeriesWriteService svc = scope.ServiceProvider.GetRequiredService<ISeriesWriteService>();
        return await svc.CreateSeriesAsync(dto);
    }

    private async Task UpdateSeriesAsync(UpdateSeriesDto dto)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ISeriesWriteService svc = scope.ServiceProvider.GetRequiredService<ISeriesWriteService>();
        await svc.UpdateSeriesAsync(dto);
    }

    private async Task DeleteSeriesAsync(int seriesId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ISeriesWriteService svc = scope.ServiceProvider.GetRequiredService<ISeriesWriteService>();
        await svc.DeleteSeriesAsync(seriesId);
    }

    private async Task AddStoryAsync(int seriesId, int storyId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ISeriesWriteService svc = scope.ServiceProvider.GetRequiredService<ISeriesWriteService>();
        await svc.AddStoryAsync(seriesId, storyId);
    }

    private async Task RemoveStoryAsync(int seriesId, int storyId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ISeriesWriteService svc = scope.ServiceProvider.GetRequiredService<ISeriesWriteService>();
        await svc.RemoveStoryAsync(seriesId, storyId);
    }

    private async Task SwapAsync(int seriesId, int upperStoryId, int lowerStoryId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ISeriesWriteService svc = scope.ServiceProvider.GetRequiredService<ISeriesWriteService>();
        await svc.SwapStoriesAsync(seriesId, upperStoryId, lowerStoryId);
    }

    /// <summary>A series of the author's, who becomes the active user, with its stories in the order they are listed.</summary>
    private async Task<(int SeriesId, int[] StoryIds)> SeedSeriesOfAsync(int storyCount)
    {
        SetActiveUser(_authorId);
        int seriesId = await CreateSeriesAsync(new CreateSeriesDto { Name = "Series" });
        int[] storyIds = new int[storyCount];
        for (int i = 0; i < storyCount; i++)
        {
            storyIds[i] = await SeedStoryAsync(authorId: _authorId);
            await AddStoryAsync(seriesId, storyIds[i]);
        }
        return (seriesId, storyIds);
    }

    private async Task<SeriesDetailDto?> GetSeriesAsync(int seriesId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ISeriesReadService svc = scope.ServiceProvider.GetRequiredService<ISeriesReadService>();
        return await svc.GetSeriesByIdAsync(seriesId);
    }

    private async Task<IReadOnlyList<SeriesListingDto>> GetSeriesByAuthorAsync(int authorId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ISeriesReadService svc = scope.ServiceProvider.GetRequiredService<ISeriesReadService>();
        return await svc.GetSeriesByAuthorAsync(authorId);
    }

    private async Task<IReadOnlyList<StorySeriesMembershipDto>> GetMembershipsAsync(int storyId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ISeriesReadService svc = scope.ServiceProvider.GetRequiredService<ISeriesReadService>();
        return await svc.GetMembershipsForStoryAsync(storyId);
    }
}
