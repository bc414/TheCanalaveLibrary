using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Integration tests for <see cref="BadgeEndpoints"/> — the Layer-5 HTTP surface over
/// <see cref="IBadgeReadService"/>/<see cref="IBadgeWriteService"/>, exercised through
/// <c>Factory.CreateClient()</c> so the endpoint's own logic (not just the service) runs for real.
/// Regression coverage: the endpoints used to trust a client-supplied <c>userId</c>
/// query parameter, letting any authenticated caller self-award any badge to someone else, read
/// another user's hidden-badge curation view, or overwrite another user's <c>DisplayOrder</c>.
/// Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class BadgeEndpointsTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private async Task<UserBadge?> LoadUserBadgeAsync(int userId, string badgeKey)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.UserBadges.FirstOrDefaultAsync(ub => ub.UserId == userId && ub.BadgeKey == badgeKey);
    }

    private async Task AwardDirectlyAsync(int userId, string badgeKey)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IBadgeWriteService>().AwardAsync(userId, badgeKey, 1);
    }

    [Fact]
    public async Task AwardRoute_IsNotMapped_NoBadgeCanBeMintedOverHttp()
    {
        int callerId = await SeedUserAsync("caller");
        int targetId = await SeedUserAsync("target");
        SetActiveUser(callerId);

        HttpClient client = Factory.CreateClient();
        // Awards are earned, server-internally — no HTTP route may exist (see
        // BadgeEndpoints class doc). Both the old attacker shape and a self-award must dead-end.
        HttpResponseMessage response = await client.PostAsync(
            $"/api/badges/award?userId={targetId}&badgeKey={SiteBadges.Recommender}", content: null);

        // Unmapped API routes fall through to the Blazor SSR catch-all, so the exact status varies
        // (404, or 400 from its antiforgery check on POSTs) — the invariant is: not a success, and
        // no badge row minted for anyone.
        response.IsSuccessStatusCode.Should().BeFalse("the /award route must not be mapped at all");
        (await LoadUserBadgeAsync(callerId, SiteBadges.Recommender)).Should().BeNull();
        (await LoadUserBadgeAsync(targetId, SiteBadges.Recommender)).Should().BeNull();
    }

    [Fact]
    public async Task GetCuration_ClientSuppliedUserId_ReturnsCallersOwnListNotTargets()
    {
        int callerId = await SeedUserAsync("caller");
        int targetId = await SeedUserAsync("target");
        await AwardDirectlyAsync(targetId, SiteBadges.Recommender);
        SetActiveUser(callerId);

        HttpClient client = Factory.CreateClient();
        // Attacker-controlled query string — pre-fix this read targetId's hidden curation view.
        HttpResponseMessage response = await client.GetAsync($"/api/badges?userId={targetId}");

        response.EnsureSuccessStatusCode();
        List<EarnedBadgeDto>? result = await response.Content.ReadFromJsonAsync<List<EarnedBadgeDto>>();
        result.Should().NotBeNull().And.BeEmpty(
            "the caller has no badges of their own — the target's badge must not leak");
    }

    [Fact]
    public async Task SetDisplayOrder_ClientSuppliedUserId_DoesNotTamperWithTarget()
    {
        int callerId = await SeedUserAsync("caller");
        int targetId = await SeedUserAsync("target");
        await AwardDirectlyAsync(callerId, SiteBadges.Recommender);
        await AwardDirectlyAsync(targetId, SiteBadges.Recommender); // defaults to DisplayOrder = 1
        SetActiveUser(callerId);

        HttpClient client = Factory.CreateClient();
        // Attacker-controlled query string — pre-fix this hid targetId's badge (DisplayOrder = 0).
        HttpResponseMessage response = await client.PutAsJsonAsync(
            $"/api/badges/display-order?userId={targetId}", new BadgeDisplayDto([], [SiteBadges.Recommender]));

        response.EnsureSuccessStatusCode();
        (await LoadUserBadgeAsync(callerId, SiteBadges.Recommender))!.DisplayOrder.Should().Be(0,
            "the write hides the caller's own badge");
        UserBadge? targetBadge = await LoadUserBadgeAsync(targetId, SiteBadges.Recommender);
        targetBadge.Should().NotBeNull();
        targetBadge!.DisplayOrder.Should().Be(1,
            "a client-supplied userId must never let the caller reorder/hide another user's badges");
    }

    [Fact]
    public async Task EveryCatalogueBadgeIcon_IsServed()
    {
        // The catalogue once named icons no file backed; every one answered 404 and
        // data-hide-on-error hid them all, so no badge showed anywhere.
        List<string> iconUrls;
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            iconUrls = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
                .Badges.Select(b => b.IconBaseUrl).ToListAsync();
        }

        iconUrls.Should().NotBeEmpty();
        HttpClient client = Factory.CreateClient();
        foreach (string url in iconUrls)
        {
            HttpResponseMessage response = await client.GetAsync(url);
            response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, url);
            response.Content.Headers.ContentType?.MediaType.Should().StartWith("image/", url);
        }
    }
}
