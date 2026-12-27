using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Integration tests for <see cref="UserProfileEndpoints"/> — the Layer-5 HTTP surface over
/// <see cref="IUserProfileReadService"/>, exercised through <c>Factory.CreateClient()</c> so the
/// endpoint's own logic (not just the service) runs for real. Regression coverage: the
/// endpoint used to trust a client-supplied <c>includePrivate</c> query bool instead of deriving it
/// from <see cref="IActiveUserContext"/>, letting anyone (including anonymous) read another user's
/// private profile data by passing <c>?includePrivate=true</c>. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class UserProfileEndpointsTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private async Task SetActivityStatusAsync(int userId, bool showActivityStatus, DateTime lastActiveUtc)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        User user = await db.Users.SingleAsync(u => u.Id == userId);
        user.PrivacySettings.ShowActivityStatus = showActivityStatus;
        user.LastActiveUtc = lastActiveUtc;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task GetProfile_PrivateProfile_AnonymousWithIncludePrivateTrue_StillReturnsNull()
    {
        int ownerId = await SeedUserAsync();
        await SetProfileVisibilityAsync(ownerId, ProfileVisibility.Private);

        HttpClient client = Factory.CreateClient();
        // Attacker-controlled query string — pre-fix, this bypassed the Private gate entirely.
        HttpResponseMessage response = await client.GetAsync($"/api/user-profiles/{ownerId}?includePrivate=true");

        response.EnsureSuccessStatusCode();
        ProfileHeaderDto? header = await ReadNullableAsync<ProfileHeaderDto>(response);
        header.Should().BeNull("a Private profile must stay hidden from anonymous callers regardless of the query string");
    }

    [Fact]
    public async Task GetProfile_PrivateProfile_OtherUserWithIncludePrivateTrue_StillReturnsNull()
    {
        int ownerId = await SeedUserAsync();
        await SetProfileVisibilityAsync(ownerId, ProfileVisibility.Private);
        int otherId = await SeedUserAsync("other");
        SetActiveUser(otherId);

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync($"/api/user-profiles/{ownerId}?includePrivate=true");

        response.EnsureSuccessStatusCode();
        ProfileHeaderDto? header = await ReadNullableAsync<ProfileHeaderDto>(response);
        header.Should().BeNull("only the profile's own owner may bypass the Private gate, never a client-asserted bool");
    }

    [Fact]
    public async Task GetProfile_PrivateProfile_Owner_ReturnsProfile()
    {
        int ownerId = await SeedUserAsync();
        await SetProfileVisibilityAsync(ownerId, ProfileVisibility.Private);
        SetActiveUser(ownerId);

        HttpClient client = Factory.CreateClient();
        // Client no longer even needs to pass includePrivate — the server derives it.
        HttpResponseMessage response = await client.GetAsync($"/api/user-profiles/{ownerId}");

        response.EnsureSuccessStatusCode();
        ProfileHeaderDto? header = await ReadNullableAsync<ProfileHeaderDto>(response);
        header.Should().NotBeNull("the owner must always be able to view their own private profile");
    }

    /// <summary>Until the next daily recount an account had no row of counters: its profile showed no stats, as if
    /// they were hidden, and what happened on the first day moved none of them.</summary>
    [Fact]
    public async Task GetProfile_ANewAccount_ShowsItsStats_AndCountsItsFirstDay()
    {
        int newMemberId = await SeedUserAsync();
        SetActiveUser(await SeedUserAsync("follower"));
        HttpClient client = Factory.CreateClient();
        async Task<UserStatsDto?> StatsAsync() =>
            (await client.GetFromJsonAsync<ProfileHeaderDto>($"/api/user-profiles/{newMemberId}"))!.Stats;

        (await StatsAsync()).Should().Be(new UserStatsDto(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
        using IServiceScope scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IFollowingWriteService>().FollowAsync(newMemberId);
        (await StatsAsync())!.FollowerCount.Should().Be(1);
    }

    private async Task SeedBioAsync(int userId, string text)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.UserProfiles.Add(new UserProfile { UserId = userId, Text = text });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task GetBio_PrivateProfile_Anonymous_ReturnsNull()
    {
        int ownerId = await SeedUserAsync();
        await SeedBioAsync(ownerId, "<p>secret bio</p>");
        await SetProfileVisibilityAsync(ownerId, ProfileVisibility.Private);

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync($"/api/user-profiles/{ownerId}/bio");

        response.EnsureSuccessStatusCode();
        string? bio = await ReadNullableAsync<string>(response);
        bio.Should().BeNull("a Private profile's bio must not be readable via the raw /bio route");
    }

    [Fact]
    public async Task GetBio_PrivateProfile_Owner_ReturnsBio()
    {
        int ownerId = await SeedUserAsync();
        await SeedBioAsync(ownerId, "<p>my own bio</p>");
        await SetProfileVisibilityAsync(ownerId, ProfileVisibility.Private);
        SetActiveUser(ownerId);

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync($"/api/user-profiles/{ownerId}/bio");

        response.EnsureSuccessStatusCode();
        string? bio = await ReadNullableAsync<string>(response);
        bio.Should().Be("<p>my own bio</p>", "the owner always sees their own bio");
    }

    [Fact]
    public async Task UpdateProfile_WithAnEmptiedBioEditor_ClearsTheBio()
    {
        int ownerId = await SeedUserAsync();
        await SeedBioAsync(ownerId, "<p>old bio</p>");
        SetActiveUser(ownerId);

        using (IServiceScope scope = Factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IUserSettingsService>()
                .UpdateProfileAsync(new UpdateProfileDto(null, "<p><br></p>"));

        HttpResponseMessage response = await Factory.CreateClient().GetAsync($"/api/user-profiles/{ownerId}/bio");
        response.EnsureSuccessStatusCode();
        (await ReadNullableAsync<string>(response)).Should().BeNull("an emptied bio editor stores no bio, so the profile shows no empty bio box");
    }

    [Fact]
    public async Task UpdateReaderSettings_PageSizeOutsideOneToTheCeiling_IsRefusedWith400()
    {
        int userId = await SeedUserAsync();
        SetActiveUser(userId);
        HttpClient client = Factory.CreateClient();
        ReaderSettingsDto Settings(int size) =>
            new("Georgia", 16, 1.5f, 800, false, true, size, DefaultSortOrder.DatePublished);

        foreach (int size in new[] { 0, Paging.MaxSize + 1, 500 })
            (await client.PutAsJsonAsync("/api/user-settings/reader", Settings(size))).StatusCode
                .Should().Be(System.Net.HttpStatusCode.BadRequest, "a page size the server never serves would break the reader's pager");

        (await client.PutAsJsonAsync("/api/user-settings/reader", Settings(Paging.MaxSize))).EnsureSuccessStatusCode();
        using IServiceScope scope = Factory.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking()
                .SingleAsync(u => u.Id == userId))
            .ReaderSettings.DefaultPaginationSize.Should().Be(Paging.MaxSize);
    }

    [Fact]
    public async Task UpdateSettings_AValueOutsideItsDomain_IsRefusedWithA400NamingTheField()
    {
        SetActiveUser(await SeedUserAsync());
        HttpClient client = Factory.CreateClient();

        // One field per route: which fields each refuses is UserSettingsValidationsTests' (Unit).
        await ExpectRefusalAsync("reader",
            new ReaderSettingsDto("Georgia", 5, 1.5f, 800, false, true, 20, DefaultSortOrder.DatePublished), "font size");
        await ExpectRefusalAsync("privacy",
            new PrivacySettingsDto((ProfileVisibility)99, true, SocialInteractionPermission.Public,
                SocialInteractionPermission.UsersOnly, true, false, false), "profile visibility");
        await ExpectRefusalAsync("author", new AuthorSettingsDto((Rating)99), "story rating");
        await ExpectRefusalAsync("profile",
            new UpdateProfileDto(new string('a', UserSettingsValidations.MaxTaglineLength + 1), "<p>bio</p>"), "tagline");

        async Task ExpectRefusalAsync<TDto>(string route, TDto dto, string field)
        {
            HttpResponseMessage response = await client.PutAsJsonAsync($"/api/user-settings/{route}", dto);
            response.StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
            (await response.Content.ReadAsStringAsync()).Should().Contain(field);
        }
    }

    [Fact]
    public async Task GetProfile_HiddenLastSeen_OtherUserWithIncludePrivateTrue_StaysNull()
    {
        int ownerId = await SeedUserAsync();
        await SetActivityStatusAsync(ownerId, showActivityStatus: false, lastActiveUtc: DateTime.UtcNow);
        int otherId = await SeedUserAsync("other");
        SetActiveUser(otherId);

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync($"/api/user-profiles/{ownerId}?includePrivate=true");

        response.EnsureSuccessStatusCode();
        ProfileHeaderDto? header = await ReadNullableAsync<ProfileHeaderDto>(response);
        header.Should().NotBeNull();
        header!.LastSeenUtc.Should().BeNull(
            "a client-asserted includePrivate=true must not unlock another user's hidden last-seen timestamp");
    }

    // ── SearchUsersByNameAsync (WU-StatBadgeProducers — UserPicker) ─────────────────

    [Fact]
    public async Task SearchUsers_SubstringMatch_ReturnsMatchingUser()
    {
        int userId = await SeedUserAsync("FindableAcorn");

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync("/api/user-profiles/search?term=indableAco");

        response.EnsureSuccessStatusCode();
        List<UserCardDto>? results = await response.Content.ReadFromJsonAsync<List<UserCardDto>>();
        results.Should().ContainSingle(u => u.UserId == userId);
    }

    [Fact]
    public async Task SearchUsers_CaseInsensitive_ReturnsMatch()
    {
        int userId = await SeedUserAsync("MixedCaseTarget");

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync("/api/user-profiles/search?term=mixedcase");

        List<UserCardDto>? results = await response.Content.ReadFromJsonAsync<List<UserCardDto>>();
        results.Should().ContainSingle(u => u.UserId == userId);
    }

    [Fact]
    public async Task SearchUsers_NoMatch_ReturnsEmpty()
    {
        await SeedUserAsync();

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync("/api/user-profiles/search?term=zzz-no-such-user-zzz");

        List<UserCardDto>? results = await response.Content.ReadFromJsonAsync<List<UserCardDto>>();
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task SearchUsers_CapsAtTenResults()
    {
        for (int i = 0; i < 12; i++)
            await SeedUserAsync($"CapTestUser{i}");

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync("/api/user-profiles/search?term=CapTestUser");

        List<UserCardDto>? results = await response.Content.ReadFromJsonAsync<List<UserCardDto>>();
        results.Should().HaveCount(10);
    }

    [Fact]
    public async Task SearchUsers_PrivateProfile_IsStillReturned()
    {
        // Settled (WU-StatBadgeProducers): addressing a user is not disclosing their profile — the
        // search deliberately ignores ProfileVisibility, preserving the shipped behavior of
        // FindUserByUsernameAsync (Messaging) and the Spotlight grant flow, both of which already
        // resolve a Private user today.
        int userId = await SeedUserAsync("PrivateButFindable");
        await SetProfileVisibilityAsync(userId, ProfileVisibility.Private);

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync("/api/user-profiles/search?term=PrivateButFindable");

        List<UserCardDto>? results = await response.Content.ReadFromJsonAsync<List<UserCardDto>>();
        results.Should().ContainSingle(u => u.UserId == userId,
            "a Private profile must still be addressable by username search");
    }
}
