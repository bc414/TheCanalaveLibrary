using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Integration tests for <see cref="UserStoryInteractionEndpoints"/> — the Layer-5 HTTP surface
/// over <see cref="IUserStoryInteractionReadService"/>, exercised through
/// <c>Factory.CreateClient()</c>. Regression coverage for the endpoint-authz sweep (2026-07-18):
/// <c>GET /api/user-story-interactions/favorites/{userId}</c> used to bind <c>includePrivate</c>
/// from the query string, letting any caller read another user's hidden favorites by passing
/// <c>?includePrivate=true</c>. The flag is now derived server-side
/// (<c>activeUser.UserId == userId</c>) and the query-string value is ignored — same derivation
/// pattern as the profile fix. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class UserStoryInteractionEndpointsTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _ownerId;
    private int _publicFavoriteStoryId;
    private int _hiddenFavoriteStoryId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _ownerId               = await SeedUserAsync("owner");
        _publicFavoriteStoryId = await SeedStoryAsync(status: StoryStatusEnum.Completed);
        _hiddenFavoriteStoryId = await SeedStoryAsync();

        // FK parents (user + story rows) seeded above; the interaction rows go in directly.
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.UserStoryInteractions.Add(new UserStoryInteraction
        {
            UserId = _ownerId, StoryId = _publicFavoriteStoryId, IsFavorite = true
        });
        db.UserStoryInteractions.Add(new UserStoryInteraction
        {
            UserId = _ownerId, StoryId = _hiddenFavoriteStoryId, IsFavorite = true, IsHiddenFavorite = true
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task GetFavorites_OtherUserWithIncludePrivateTrue_ExcludesHiddenFavorites()
    {
        int otherId = await SeedUserAsync("other");
        SetActiveUser(otherId);

        HttpClient client = Factory.CreateClient();
        // Attacker-controlled query string — pre-fix, this exposed the owner's hidden favorites.
        HttpResponseMessage response =
            await client.GetAsync($"/api/user-story-interactions/favorites/{_ownerId}?includePrivate=true");

        response.EnsureSuccessStatusCode();
        int[]? ids = await response.Content.ReadFromJsonAsync<int[]>();
        ids.Should().NotBeNull();
        ids.Should().Contain(_publicFavoriteStoryId);
        ids.Should().NotContain(_hiddenFavoriteStoryId,
            "includePrivate is derived server-side from viewer == owner — a client-asserted query flag " +
            "must never unlock another user's hidden favorites (endpoint-authz sweep 2026-07-18)");
    }

    [Fact]
    public async Task GetFavorites_Owner_IncludesHiddenFavorites()
    {
        SetActiveUser(_ownerId);

        HttpClient client = Factory.CreateClient();
        // No query flag needed — the server derives includePrivate from the authenticated viewer.
        HttpResponseMessage response =
            await client.GetAsync($"/api/user-story-interactions/favorites/{_ownerId}");

        response.EnsureSuccessStatusCode();
        int[]? ids = await response.Content.ReadFromJsonAsync<int[]>();
        ids.Should().NotBeNull();
        ids.Should().Contain([_publicFavoriteStoryId, _hiddenFavoriteStoryId],
            "the owner always sees their own hidden favorites");
    }

    // ── Recommendation Attribution entry points (owner ruling, WU-InertFeatures) ──

    [Fact]
    public async Task ReadItLaterFromRecommendation_Anonymous_Returns401()
    {
        int recId = await SeedRecommendationAsync(recommenderId: await SeedUserAsync(), storyId: _publicFavoriteStoryId);
        SetActiveUser(FakeActiveUserContext.Anonymous());

        HttpResponseMessage response = await Factory.CreateClient().PostAsync(
            $"/api/user-story-interactions/read-it-later/from-recommendation/{recId}", null);

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ReadItLaterFromRecommendation_Authenticated_Returns204_AndRecordsTheAttribution()
    {
        int recId = await SeedRecommendationAsync(recommenderId: await SeedUserAsync(), storyId: _publicFavoriteStoryId);
        int readerId = await SeedUserAsync("ril-reader");
        SetActiveUser(readerId);

        HttpResponseMessage response = await Factory.CreateClient().PostAsync(
            $"/api/user-story-interactions/read-it-later/from-recommendation/{recId}", null);

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.NoContent);
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.UserStoryRecommendationSources.Should().ContainSingle(s =>
            s.UserId == readerId && s.StoryId == _publicFavoriteStoryId && s.SourceRecommendationId == recId);
    }

    [Fact]
    public async Task Started_WithRecommendationIdQuery_BindsItAsTheDirectLinkAttribution()
    {
        int recId = await SeedRecommendationAsync(recommenderId: await SeedUserAsync(), storyId: _publicFavoriteStoryId);
        int readerId = await SeedUserAsync("direct-reader");
        SetActiveUser(readerId);

        HttpResponseMessage response = await Factory.CreateClient().PostAsync(
            $"/api/user-story-interactions/{_publicFavoriteStoryId}/started?recommendationId={recId}", null);

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.NoContent);
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.UserStoryRecommendationSources.Should().ContainSingle(s =>
            s.UserId == readerId && s.SourceRecommendationId == recId);
    }

    // ── The panel's save, through the WASM client: a mark it does not send stays ──

    [Fact]
    public async Task ASaveOfOneMark_KeepsTheMarksMadeElsewhere_WithTheirDatesAndAttribution()
    {
        int recId = await SeedRecommendationAsync(recommenderId: await SeedUserAsync(), storyId: _publicFavoriteStoryId);
        int readerId = await SeedUserAsync("two-tab-reader");
        await SeedUserStatAsync(readerId);
        SetActiveUser(readerId);
        ClientUserStoryInteractionWriteService client = new(Factory.CreateClient());
        // Made after the saving page read the marks: a recommendation card's Read It Later, and the story finished.
        await client.SetReadItLaterFromRecommendationAsync(recId);
        (await client.MarkCompletedAsync(_publicFavoriteStoryId, await SeedChapterAsync(_publicFavoriteStoryId))).Should().BeTrue();
        UserStoryInteraction before = await LoadAsync();

        await client.SetUserStoryInteractionStateAsync(_publicFavoriteStoryId, new UserStoryInteractionStateUpdate(IsFavorite: true));
        UserStoryInteraction favorited = await LoadAsync();
        favorited.IsFavorite.Should().BeTrue();
        favorited.InteractionDatePartition!.FavoriteDate.Should().NotBeNull();
        ShouldKeepTheOthers(favorited);

        await client.SetUserStoryInteractionStateAsync(_publicFavoriteStoryId, new UserStoryInteractionStateUpdate(IsFavorite: false));
        UserStoryInteraction cleared = await LoadAsync();
        cleared.IsFavorite.Should().BeFalse();
        cleared.InteractionDatePartition!.FavoriteDate.Should().BeNull();
        ShouldKeepTheOthers(cleared);

        using IServiceScope scope = Factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().UserStats.Single(us => us.UserId == readerId)
            .StoriesRead.Should().Be(1, "the finished story still counts");

        async Task<UserStoryInteraction> LoadAsync()
        {
            using IServiceScope load = Factory.Services.CreateScope();
            return await load.ServiceProvider.GetRequiredService<ApplicationDbContext>().UserStoryInteractions
                .Include(i => i.InteractionDatePartition).Include(i => i.RecommendationSource)
                .SingleAsync(i => i.UserId == readerId && i.StoryId == _publicFavoriteStoryId);
        }

        void ShouldKeepTheOthers(UserStoryInteraction row)
        {
            row.IsReadItLater.Should().BeTrue();
            row.IsCompleted.Should().BeTrue();
            row.InteractionDatePartition!.ReadItLaterDate.Should().NotBeNull()
                .And.Be(before.InteractionDatePartition!.ReadItLaterDate);
            row.InteractionDatePartition.CompletedDate.Should().NotBeNull()
                .And.Be(before.InteractionDatePartition.CompletedDate);
            row.RecommendationSource!.SourceRecommendationId.Should().Be(recId);
        }
    }
}
