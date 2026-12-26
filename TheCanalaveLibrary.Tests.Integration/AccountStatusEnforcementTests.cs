using System.Net;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Integration tests for WU38a's account-status login enforcement (folded in from the
/// previously-deferred follow-up after WU39 — see
/// <c>canalave-conventions/security.md</c> "Account-Status Enforcement").
///
/// <para><b>What's tested:</b>
/// <list type="bullet">
///   <item><see cref="CanalaveSignInManager.CanSignInAsync"/> blocks Banned and
///   currently-Suspended users, allows Active/Warned/expired-Suspended.</item>
///   <item>Resolving <c>SignInManager&lt;User&gt;</c> from the real DI container yields the
///   override (proves the <c>.AddSignInManager&lt;CanalaveSignInManager&gt;()</c> registration
///   actually wins over <c>AddApiEndpoints</c>'s default), and
///   <c>CheckPasswordSignInAsync</c> — the same path <c>Login.razor</c> calls — surfaces
///   <see cref="SignInResult.NotAllowed"/> for a Banned user without ever touching HttpContext
///   (this test calls <c>CheckPasswordSignInAsync</c>, not <c>PasswordSignInAsync</c>, precisely
///   because the latter's cookie-write step requires a live HttpContext that a plain DI scope
///   doesn't have — <c>PreSignInCheck</c>, where <c>CanSignInAsync</c> lives, is HttpContext-free).</item>
///   <item><see cref="ServerModerationWriteService.ApplyAccountActionAsync"/> bumps the security
///   stamp on Suspend/Ban (ends any already-open session at the next 30-minute stamp check)
///   but leaves it untouched on Warn.</item>
///   <item><see cref="CanalaveSignInManager"/> renews a Warned member's real session cookie and never a
///   Suspended or Banned one's, and <c>SignInAsync</c>, which asks nothing itself, makes a Banned one none.</item>
///   <item><see cref="ApplicationUserClaimsPrincipalFactory"/> bakes
///   <see cref="ActiveUserClaimTypes.AccountStatus"/> into the generated claims principal.</item>
/// </list>
/// </para>
///
/// <b>What stays manual</b> (per testing.md "What stays manual"): the cookie's expiry and the timing of
/// the two 30-minute stamp checks, the cookie's and the circuit's — this suite proves the stamp changes,
/// not the wall-clock revalidation.
///
/// Tier: <b>Integration</b> (real Testcontainers Postgres via <see cref="PostgresFixture"/>).
/// </summary>
[Collection("Postgres")]
public class AccountStatusEnforcementTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    // ── CanSignInAsync — direct ───────────────────────────────────────────────────

    [Fact]
    public async Task CanSignInAsync_ActiveUser_ReturnsTrue()
    {
        int userId = await SeedUserAsync();
        bool result = await CanSignInAsync(userId);
        result.Should().BeTrue();
    }

    [Fact]
    public async Task CanSignInAsync_WarnedUser_ReturnsTrue()
    {
        int userId = await SeedUserAsync();
        await SetAccountStatusAsync(userId, AccountStatusEnum.Warned);

        bool result = await CanSignInAsync(userId);
        result.Should().BeTrue("a warning must not block sign-in — only a banner surfaces");
    }

    [Fact]
    public async Task CanSignInAsync_BannedUser_ReturnsFalse()
    {
        int userId = await SeedUserAsync();
        await SetAccountStatusAsync(userId, AccountStatusEnum.Banned);

        bool result = await CanSignInAsync(userId);
        result.Should().BeFalse();
    }

    [Fact]
    public async Task CanSignInAsync_SuspendedUntilFuture_ReturnsFalse()
    {
        int userId = await SeedUserAsync();
        await SetAccountStatusAsync(userId, AccountStatusEnum.Suspended, DateTime.UtcNow.AddDays(7));

        bool result = await CanSignInAsync(userId);
        result.Should().BeFalse();
    }

    [Fact]
    public async Task CanSignInAsync_SuspendedUntilPast_ReturnsTrue()
    {
        int userId = await SeedUserAsync();
        await SetAccountStatusAsync(userId, AccountStatusEnum.Suspended, DateTime.UtcNow.AddDays(-1));

        bool result = await CanSignInAsync(userId);
        result.Should().BeTrue("an expired suspension must no longer block sign-in");
    }

    // ── Wiring — SignInManager<User> resolves to the override, via the real Login.razor path ──

    [Fact]
    public async Task ResolvedSignInManager_IsCanalaveSignInManager()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        SignInManager<User> signInManager = scope.ServiceProvider.GetRequiredService<SignInManager<User>>();

        signInManager.Should().BeOfType<CanalaveSignInManager>(
            "AddSignInManager<CanalaveSignInManager>() must be the last SignInManager<User> " +
            "registration so every sign-in path is covered");
    }

    [Fact]
    public async Task CheckPasswordSignInAsync_BannedUser_ReturnsNotAllowed()
    {
        int userId = await SeedUserAsync();
        await SetAccountStatusAsync(userId, AccountStatusEnum.Banned);

        using IServiceScope scope = Factory.Services.CreateScope();
        UserManager<User> userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        SignInManager<User> signInManager = scope.ServiceProvider.GetRequiredService<SignInManager<User>>();
        User user = (await userManager.FindByIdAsync(userId.ToString()))!;

        SignInResult result = await signInManager.CheckPasswordSignInAsync(user, "Password123!", lockoutOnFailure: false);

        result.Should().Be(SignInResult.NotAllowed);
    }

    [Fact]
    public async Task CheckPasswordSignInAsync_ActiveUser_Succeeds()
    {
        int userId = await SeedUserAsync();

        using IServiceScope scope = Factory.Services.CreateScope();
        UserManager<User> userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        SignInManager<User> signInManager = scope.ServiceProvider.GetRequiredService<SignInManager<User>>();
        User user = (await userManager.FindByIdAsync(userId.ToString()))!;

        SignInResult result = await signInManager.CheckPasswordSignInAsync(user, "Password123!", lockoutOnFailure: false);

        result.Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData(AccountStatusEnum.Active, true)]
    [InlineData(AccountStatusEnum.Banned, false)]
    public async Task SignInAsync_CalledDirectly_MakesNoSessionForABannedMember(AccountStatusEnum status, bool signsIn)
    {
        int userId = await SeedUserAsync();
        await SetAccountStatusAsync(userId, status);
        using IServiceScope scope = Factory.Services.CreateScope();
        SignInManager<User> signInManager = scope.ServiceProvider.GetRequiredService<SignInManager<User>>();
        signInManager.Context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        User user = (await signInManager.UserManager.FindByIdAsync(userId.ToString()))!;

        await signInManager.SignInAsync(user, isPersistent: false);

        (signInManager.Context.Response.Headers.SetCookie.Count > 0).Should().Be(signsIn);
    }

    // ── Security-stamp bump on Suspend/Ban (kills open sessions), not on Warn ────────

    [Fact]
    public async Task ApplyAccountActionAsync_SuspendUser_BumpsSecurityStamp()
    {
        int modId = await SeedUserAsync("Moderator");
        int targetUserId = await SeedUserAsync("ToSuspend");
        long reportId = await SeedReportAsync(ReportedEntityType.User, targetUserId, modId);

        string? stampBefore = await GetSecurityStampAsync(targetUserId);

        SetActiveUser(FakeActiveUserContext.Moderator(modId));
        await GetModWriteService().ApplyAccountActionAsync(
            reportId, ModeratorActionType.SuspendUser, "rule violation", DateTime.UtcNow.AddDays(7));

        string? stampAfter = await GetSecurityStampAsync(targetUserId);
        stampAfter.Should().NotBe(stampBefore,
            "suspending a user must invalidate any already-open session via the stamp revalidation");
    }

    [Fact]
    public async Task ApplyAccountActionAsync_BanUser_BumpsSecurityStamp()
    {
        int modId = await SeedUserAsync("Moderator");
        int targetUserId = await SeedUserAsync("ToBan");
        long reportId = await SeedReportAsync(ReportedEntityType.User, targetUserId, modId);

        string? stampBefore = await GetSecurityStampAsync(targetUserId);

        SetActiveUser(FakeActiveUserContext.Moderator(modId));
        await GetModWriteService().ApplyAccountActionAsync(reportId, ModeratorActionType.BanUser, "severe violation");

        string? stampAfter = await GetSecurityStampAsync(targetUserId);
        stampAfter.Should().NotBe(stampBefore);
    }

    [Fact]
    public async Task ApplyAccountActionAsync_WarnUser_DoesNotBumpSecurityStamp()
    {
        int modId = await SeedUserAsync("Moderator");
        int targetUserId = await SeedUserAsync("ToWarn");
        long reportId = await SeedReportAsync(ReportedEntityType.User, targetUserId, modId);

        string? stampBefore = await GetSecurityStampAsync(targetUserId);

        SetActiveUser(FakeActiveUserContext.Moderator(modId));
        await GetModWriteService().ApplyAccountActionAsync(reportId, ModeratorActionType.WarnUser, "minor issue");

        string? stampAfter = await GetSecurityStampAsync(targetUserId);
        stampAfter.Should().Be(stampBefore, "a warning must not log the user out of an open session");
    }

    // ── A renewal of the session the member still holds ───────────────────────────

    [Theory]
    [InlineData(ModeratorActionType.WarnUser, "/Account/Manage/ChangePassword", true)]
    [InlineData(ModeratorActionType.SuspendUser, "/content-gate/refresh-claims", false)]
    [InlineData(ModeratorActionType.BanUser, "/content-gate/mature", false)]
    [InlineData(ModeratorActionType.BanUser, "/Account/Manage/ChangePassword", false)]
    public async Task ARenewal_NeverCarriesASuspendedOrBannedMembersSessionPastTheStampCheck(
        ModeratorActionType action, string renewal, bool passes)
    {
        int modId = await SeedUserAsync("Moderator");
        int userId = await SeedUserAsync("Renewing");
        CookieContainerHandler cookies = new();
        using HttpClient client = RefusedAccountChangeTests.ClientOfItsOwnAddress(Factory, cookies);
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            string email = (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.FindAsync(userId))!.Email!;
            using HttpResponseMessage signedIn = await RefusedAccountChangeTests.SubmitAsync(client, "/Account/Login", "login",
                new() { ["Input.Email"] = email, ["Input.Password"] = "Password123!" });
            signedIn.StatusCode.Should().Be(HttpStatusCode.Redirect);
        }
        long reportId = await SeedReportAsync(ReportedEntityType.User, userId, modId);
        SetActiveUser(FakeActiveUserContext.Moderator(modId));
        await GetModWriteService().ApplyAccountActionAsync(reportId, action, "rule violation",
            action == ModeratorActionType.SuspendUser ? DateTime.UtcNow.AddDays(7) : null);
        SetActiveUser(userId);

        using HttpResponseMessage response = renewal switch
        {
            "/content-gate/refresh-claims" => await client.GetAsync(renewal + "?returnUrl=/"),
            "/content-gate/mature" => await RefusedAccountChangeTests.SubmitAsync(client, "/Account/Manage", null,
                new() { ["enable"] = "true", ["returnUrl"] = "/" }, sendTo: renewal),
            _ => await RefusedAccountChangeTests.SubmitAsync(client, renewal, "change-password", new()
            {
                ["Input.OldPassword"] = "Password123!",
                ["Input.NewPassword"] = "Password456!",
                ["Input.ConfirmPassword"] = "Password456!",
            }),
        };

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        CookieAuthenticationOptions cookie = Factory.Services
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        string held = cookies.Container.GetCookies(client.BaseAddress!)[cookie.Cookie.Name!]!.Value;
        using IServiceScope check = Factory.Services.CreateScope();
        User? validated = await check.ServiceProvider.GetRequiredService<SignInManager<User>>()
            .ValidateSecurityStampAsync(cookie.TicketDataFormat.Unprotect(held)!.Principal);
        (validated is not null).Should().Be(passes);
    }

    // ── Claim baking ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task ClaimsFactory_BakesAccountStatusClaim()
    {
        int userId = await SeedUserAsync();
        await SetAccountStatusAsync(userId, AccountStatusEnum.Warned);

        using IServiceScope scope = Factory.Services.CreateScope();
        UserManager<User> userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        IUserClaimsPrincipalFactory<User> claimsFactory =
            scope.ServiceProvider.GetRequiredService<IUserClaimsPrincipalFactory<User>>();
        User user = (await userManager.FindByIdAsync(userId.ToString()))!;

        ClaimsPrincipal principal = await claimsFactory.CreateAsync(user);

        principal.FindFirstValue(ActiveUserClaimTypes.AccountStatus).Should().Be(nameof(AccountStatusEnum.Warned));
    }

    // ── helpers ──────────────────────────────────────────────────────────────────

    private async Task<bool> CanSignInAsync(int userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        UserManager<User> userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        SignInManager<User> signInManager = scope.ServiceProvider.GetRequiredService<SignInManager<User>>();
        User user = (await userManager.FindByIdAsync(userId.ToString()))!;
        return await signInManager.CanSignInAsync(user);
    }

    private async Task<string?> GetSecurityStampAsync(int userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Users.Where(u => u.Id == userId).Select(u => u.SecurityStamp).SingleAsync();
    }

    private IModerationWriteService GetModWriteService()
    {
        IServiceScope scope = Factory.Services.CreateScope();
        _scopes.Add(scope);
        return scope.ServiceProvider.GetRequiredService<IModerationWriteService>();
    }

    private readonly List<IServiceScope> _scopes = [];

    public override async Task DisposeAsync()
    {
        foreach (IServiceScope scope in _scopes)
            scope.Dispose();
        await base.DisposeAsync();
    }
}
