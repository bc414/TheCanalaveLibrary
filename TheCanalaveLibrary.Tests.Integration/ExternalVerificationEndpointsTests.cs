using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// HTTP-surface tests for the mod-only edge gates on <see cref="ExternalVerificationEndpoints"/>
/// (WU39) — mirrors <c>ModerationEndpointsTests</c>: moderator routes carry the named
/// <c>AuthorizationPolicies.RequireModerator</c> policy, so an authenticated non-mod caller is
/// rejected 403 at the edge, and an anonymous caller is rejected 401, before the service (and its
/// own <c>RequireModerator()</c> defense-in-depth gate) ever runs. The gate tests seed no rows — the
/// edge rejection must fire without touching the database; the reject tests drive the real WASM client
/// to pin the reason's JSON-body binding. Service-level gate behavior is covered by
/// <see cref="ExternalVerificationTests"/>. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class ExternalVerificationEndpointsTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Fact]
    public async Task GetPendingAccounts_AuthenticatedNonModerator_Returns403()
    {
        int userId = await SeedUserAsync("non-mod");
        SetActiveUser(userId); // authenticated, IsModerator = false

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync("/api/external-verification/pending-accounts");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden,
            "the RequireModerator policy blocks non-mods at the edge");
    }

    [Fact]
    public async Task GetPendingAccounts_Anonymous_Returns401()
    {
        // Base InitializeAsync leaves the active user anonymous.
        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync("/api/external-verification/pending-accounts");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ApproveAccount_AuthenticatedNonModerator_Returns403()
    {
        int userId = await SeedUserAsync("non-mod");
        SetActiveUser(userId);

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsync("/api/external-verification/accounts/1/approve", null);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ApproveLink_AuthenticatedNonModerator_Returns403()
    {
        int userId = await SeedUserAsync("non-mod");
        SetActiveUser(userId);

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsync("/api/external-verification/links/1/approve", null);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ── A moderator's reason binds from the JSON body: the real client over HTTP ──

    private const string Reason = "Quoting the profile: \"not me & never was\", see #3?";

    [Fact]
    public async Task RejectAccount_BindsTheReasonFromTheBody()
    {
        int authorId = await SeedUserAsync("author");
        int modId = await SeedUserAsync("mod");
        SetActiveUser(authorId);
        using (IServiceScope scope = Factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>()
                .SubmitAccountForVerificationAsync(new AddExternalAccountRequest(1, "https://example-platform-1.test/users/x", "x"));
        int identityId;
        using (IServiceScope scope = Factory.Services.CreateScope())
            identityId = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().UserExternalIdentities
                .Where(i => i.UserId == authorId).Select(i => i.UserExternalIdentityId).SingleAsync();
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        await new ClientExternalVerificationWriteService(Factory.CreateClient()).RejectAccountVerificationAsync(identityId, Reason);

        using IServiceScope verify = Factory.Services.CreateScope();
        (await verify.ServiceProvider.GetRequiredService<ApplicationDbContext>().UserExternalIdentities
                .Where(i => i.UserExternalIdentityId == identityId).Select(i => i.RejectionReason).SingleAsync())
            .Should().Be(Reason);
    }

    [Fact]
    public async Task RejectLink_BindsTheReasonFromTheBody()
    {
        int storyId = await SeedStoryAsync(await SeedUserAsync("author"));
        int modId = await SeedUserAsync("mod");
        StoryExternalLink link = new()
        {
            StoryId = storyId, ExternalPlatformId = 1, Url = "https://archiveofourown.org/works/999",
            VerificationStatus = VerificationStatusEnum.Unverified, DateVerificationRequested = DateTime.UtcNow,
        };
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.StoryExternalLinks.Add(link);
            await db.SaveChangesAsync();
        }
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        await new ClientExternalVerificationWriteService(Factory.CreateClient())
            .RejectLinkVerificationAsync(link.StoryExternalLinkId, Reason);

        using IServiceScope verify = Factory.Services.CreateScope();
        (await verify.ServiceProvider.GetRequiredService<ApplicationDbContext>().StoryExternalLinks
                .Where(l => l.StoryExternalLinkId == link.StoryExternalLinkId).Select(l => l.RejectionReason).SingleAsync())
            .Should().Be(Reason);
    }

    [Fact]
    public async Task GetMyAccounts_Anonymous_Returns401()
    {
        // Author-only reads carry the plain RequireAuthorization() floor.
        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync("/api/external-verification/my-accounts");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
