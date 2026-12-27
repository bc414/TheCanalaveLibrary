using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// The settings that a sign-in carries a copy of, once saved: the mature-content choice, the theme and the moving
/// sprites. The settings page renewed only its own session, and only where its form differed from what the page had
/// loaded, so a choice made elsewhere since stayed in the session when the form put it back in the account, and the theme
/// and the sprites waited for the next sign-in (2026-12-23). Its host takes a request for the session cookie's member, as
/// the site does. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public sealed class SavedClaimsTests(PostgresFixture postgres, SavedClaimsTests.SiteHost host)
    : IntegrationTestBase(postgres), IClassFixture<SavedClaimsTests.SiteHost>
{
    private const string Mature = ActiveUserClaimTypes.ShowMatureContent;

    private static readonly PrivacySettingsDto Privacy = new(
        ProfileVisibility.Public, true, SocialInteractionPermission.Public, SocialInteractionPermission.UsersOnly, true,
        ShowMatureContent: false, false);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASavedMatureContentChoice_IsWhatEverySessionOfTheMemberShows(bool mature)
    {
        int userId = await SeedUserAsync("choosing");
        int storyId = await SeedStoryAsync(await SeedUserAsync("author"), Rating.M);
        using SessionRenewalTests.Browser settings = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        using SessionRenewalTests.Browser other = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        // The settings page is open by now. The choice is made on a story's consent page beside it.
        using HttpResponseMessage consented = await RefusedAccountChangeTests.SubmitAsync(other.Client, "/Account/Manage", null,
            new() { ["enable"] = (!mature).ToString(), ["returnUrl"] = "/" }, sendTo: "/content-gate/mature");
        consented.StatusCode.Should().Be(HttpStatusCode.Redirect);
        (await IsGatedAsync(settings.Client, storyId)).Should().Be(mature, "the consent page's choice is the account's");

        await SavePrivacyAsync(settings.Client, mature);

        (await IsGatedAsync(settings.Client, storyId)).Should().Be(!mature);
        (await IsGatedAsync(other.Client, storyId)).Should().Be(!mature);
        settings.Claim(Mature).Should().Be(mature.ToString());
        other.Claim(Mature).Should().Be(mature.ToString());
    }

    [Fact]
    public async Task ASaveThatAnotherNodeHasTaken_ReplacesTheOneKeptHere()
    {
        int userId = await SeedUserAsync("choosing");
        int storyId = await SeedStoryAsync(await SeedUserAsync("author"), Rating.M);
        using SessionRenewalTests.Browser here = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        await SavePrivacyAsync(here.Client, true);
        using (IServiceScope scope = Factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.Where(u => u.Id == userId)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.ShowMatureContent, false));

        using SessionRenewalTests.Browser since = await SessionRenewalTests.SignInAsync(host.Factory, userId);

        (await IsGatedAsync(since.Client, storyId)).Should().BeTrue();
        (await IsGatedAsync(here.Client, storyId)).Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACircuitThatIsOpen_GoesByTheChoiceSavedSince(bool mature)
    {
        int userId = await SeedUserAsync("choosing", showMature: !mature);
        ServerActiveUserContext asked = CircuitOf(userId, !mature), idle = CircuitOf(userId, !mature), anothers = CircuitOf(userId + 1, !mature);
        asked.ShowMatureContent.Should().Be(!mature);

        SetActiveUser(userId);
        using IServiceScope scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IUserSettingsService>()
            .UpdatePrivacySettingsAsync(Privacy with { ShowMatureContent = mature });

        asked.ShowMatureContent.Should().Be(mature);
        asked.MaxRating.Should().Be(mature ? Rating.M : Rating.T);
        idle.ShowMatureContent.Should().Be(mature, "a tab may ask nothing between its sign-in and the save");
        anothers.ShowMatureContent.Should().Be(!mature);
    }

    [Fact]
    public async Task OfTwoSavesAtOnce_TheOneTheAccountHasIsKept_ThoughTheOtherIsAnsweredLast()
    {
        int userId = await SeedUserAsync("choosing");
        SetActiveUser(userId);
        using IServiceScope scope = Factory.Services.CreateScope(), otherTab = Factory.Services.CreateScope();
        OnceTheAccountIsRead another = new(() => otherTab.ServiceProvider.GetRequiredService<IUserSettingsService>()
            .UpdatePrivacySettingsAsync(Privacy with { ShowMatureContent = false }));
        (ServerUserSettingsService settings, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerUserSettingsService>(scope, ConnectionString, another);
        await using (writeDb)
            await settings.UpdatePrivacySettingsAsync(Privacy with { ShowMatureContent = true });

        another.HasRun.Should().BeTrue();
        Factory.Services.GetRequiredService<SavedClaims>().Find(userId, Mature).Should().Be(bool.FalseString);
    }

    [Fact]
    public async Task ASaveAfterWhichTheAccountCannotBeRead_IsAccepted_AndShownFromTheNextRequestOn()
    {
        int userId = await SeedUserAsync("choosing");
        int storyId = await SeedStoryAsync(await SeedUserAsync("author"), Rating.M);
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        SetActiveUser(userId);
        InterleavingCommandInterceptor fails = new(ConnectionString, "slug", failWith: new InvalidDataException(), interceptReaders: true);
        using IServiceScope site = host.Factory.Services.CreateScope();
        (ServerUserSettingsService settings, ApplicationDbContext writeDb) = InterleavingCommandInterceptor.CreateService<ServerUserSettingsService>(
            site, ConnectionString, fails, Factory.Services.GetRequiredService<FakeActiveUserContext>());

        await using (writeDb)
            await settings.UpdatePrivacySettingsAsync(Privacy with { ShowMatureContent = true });

        fails.Fired.Should().BeTrue();
        (await IsGatedAsync(browser.Client, storyId)).Should().BeFalse();
        browser.Claim(Mature).Should().Be(bool.TrueString);
    }

    /// <summary>The failed read says nothing of the choice an earlier save made, which the circuit's sign-in does not have.</summary>
    [Fact]
    public async Task ASaveAfterWhichTheAccountCannotBeRead_LeavesAnOpenCircuitOnTheChoiceSavedBefore()
    {
        int userId = await SeedUserAsync("choosing", showMature: true);
        ServerActiveUserContext circuit = CircuitOf(userId, mature: true);
        SetActiveUser(userId);
        using IServiceScope scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IUserSettingsService>().UpdatePrivacySettingsAsync(Privacy);
        InterleavingCommandInterceptor fails = new(ConnectionString, "slug", failWith: new InvalidDataException(), interceptReaders: true);
        (ServerUserSettingsService settings, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerUserSettingsService>(scope, ConnectionString, fails);

        await using (writeDb)
            await settings.UpdateAppearanceAsync(1, prefersAnimated: false);

        fails.Fired.Should().BeTrue();
        circuit.ShowMatureContent.Should().BeFalse();
    }

    [Fact]
    public async Task ASavedAppearance_IsWhatTheNextFullPageLoadShows_AndRenewsTheSessionOnce()
    {
        int userId = await SeedUserAsync("dressing");
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Tags.Add(new() { TagName = "Pikachu", TagTypeId = TagTypeEnum.Character, SpriteIdentifier = "25" });
            await db.SaveChangesAsync();
        }
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        (await browser.Client.GetStringAsync("/tags")).Should().Contain("/pokemon/animated/25.webp");

        await SaveStillSpritesAsync(browser.Client);
        using HttpResponseMessage next = await browser.Client.GetAsync("/tags");
        using HttpResponseMessage last = await browser.Client.GetAsync("/tags");

        (await next.Content.ReadAsStringAsync()).Should().Contain("src=\"/sprites/themes/pokemon/static/25.png\"");
        browser.Claim(ActiveUserClaimTypes.PrefersAnimatedSprites).Should().Be("False");
        RenewsTheSession(next).Should().BeTrue();
        RenewsTheSession(last).Should().BeFalse();
    }

    [Fact]
    public async Task ARenewedSession_IsNotLeftInASharedCache_ByAnEndpointWhoseAnswersMayBe()
    {
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, await SeedUserAsync("dressing"));
        await SaveStillSpritesAsync(browser.Client);

        using HttpResponseMessage renewing = await browser.Client.GetAsync(SiteHost.PublicFile);
        using HttpResponseMessage last = await browser.Client.GetAsync(SiteHost.PublicFile);

        RenewsTheSession(renewing).Should().BeTrue();
        renewing.Headers.CacheControl!.ToString().Should().Be("no-store, no-cache");
        RenewsTheSession(last).Should().BeFalse();
        last.Headers.CacheControl!.Public.Should().BeTrue();
    }

    [Theory]
    [InlineData(AccountStatusEnum.Warned, 0, "received a moderator warning")]
    [InlineData(AccountStatusEnum.Suspended, 1, "This account is suspended until")]
    [InlineData(AccountStatusEnum.Suspended, -1, null)]
    [InlineData(AccountStatusEnum.Banned, 0, "permanently banned")]
    public async Task AFullPageLoad_TellsAStandingGivenSinceTheSignIn(AccountStatusEnum status, int daysLeft, string? says)
    {
        int userId = await SeedUserAsync("standing");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        await SetAccountStatusAsync(userId, status, daysLeft == 0 ? null : DateTime.UtcNow.AddDays(daysLeft));

        string page = await browser.Client.GetStringAsync("/");

        if (says is null) page.Should().NotContain("This account is suspended");
        else page.Should().Contain(says);
    }

    private ServerActiveUserContext CircuitOf(int userId, bool mature) => new(
        new HttpContextAccessor(), new Circuit(userId, mature), Factory.Services.GetRequiredService<SavedClaims>(),
        Factory.Services.GetRequiredService<IMemoryCache>());

    private static async Task<bool> IsGatedAsync(HttpClient client, int storyId)
    {
        using HttpResponseMessage page = await client.GetAsync($"/story/{storyId}");
        page.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await page.Content.ReadAsStringAsync()).Contains("/content-gate/reveal");
    }

    private static async Task SavePrivacyAsync(HttpClient client, bool mature)
    {
        using HttpResponseMessage saved = await client.PutAsJsonAsync(
            "/api/user-settings/privacy", Privacy with { ShowMatureContent = mature });
        saved.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private static async Task SaveStillSpritesAsync(HttpClient client)
    {
        using HttpResponseMessage saved = await client.PutAsync("/api/user-settings/appearance?themeId=1&prefersAnimated=false", null);
        saved.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private static bool RenewsTheSession(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies)
        && cookies.Any(c => c.StartsWith($".AspNetCore.{IdentityConstants.ApplicationScheme}=", StringComparison.Ordinal));

    /// <summary>A circuit's sign-in, which says what it said as the circuit opened.</summary>
    private sealed class Circuit(int userId, bool mature) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(
            new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, userId.ToString()), new(Mature, mature.ToString())], "Test"))));
    }

    /// <summary>Has another save made, from start to end, between this context's read of the account and its keeping.</summary>
    private sealed class OnceTheAccountIsRead(Func<Task> save) : DbCommandInterceptor
    {
        public bool HasRun { get; private set; }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (!HasRun && command.CommandText.Contains("slug", StringComparison.Ordinal))
            {
                HasRun = true;
                await save();
            }
            return result;
        }
    }

    public sealed class SiteHost(PostgresFixture postgres) : IDisposable, IStartupFilter
    {
        /// <summary>Answered with a cache header of its own, as a stored image is where they come from a bucket.</summary>
        public const string PublicFile = "/a-public-file";

        public WebApplicationFactory<Program> Factory => _factory ??= postgres.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services
                .AddSingleton<IStartupFilter>(this)
                .AddScoped<IActiveUserContext, ServerActiveUserContext>()
                .PostConfigure<AuthenticationOptions>(options =>
                    options.DefaultScheme = options.DefaultAuthenticateScheme = options.DefaultChallengeScheme
                        = IdentityConstants.ApplicationScheme)));

        private WebApplicationFactory<Program>? _factory;

        // Behind the site's own pipeline, which passes on what no endpoint of its own takes.
        Action<IApplicationBuilder> IStartupFilter.Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.Map(PublicFile, file => file.Run(http =>
            {
                http.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
                return http.Response.WriteAsync("a file");
            }));
        };

        public void Dispose() => _factory?.Dispose();
    }
}
