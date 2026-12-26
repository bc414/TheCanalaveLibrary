using System.Text.Json;
using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="AccountStatusBanner"/> (WU38a + WU-AccountEnforcement): the standing it shows is
/// <see cref="IAccountStatusReadService"/>'s, on a full page load and on every
/// <see cref="NavigationManager.LocationChanged"/> alike, following the <c>MessagesNavLink</c> pattern. The first paint
/// went by a claim of the sign-in, so a member warned, suspended or banned since saw an ordinary site on each full load,
/// and one whose suspension was over still read of it (2026-12-24). Tier: RazorComponents (bUnit).
/// </summary>
public class AccountStatusBannerTests : BunitContext
{
    private readonly BunitAuthorizationContext _auth;
    private readonly FakeAccountStatusReadService _statusService = new();

    public AccountStatusBannerTests()
    {
        _auth = this.AddAuthorization(); // anonymous/not-authorized by default
        Services.AddSingleton<IAccountStatusReadService>(_statusService);
        Services.AddLogging();
        this.AddPersistentComponentState();
    }

    private void Navigate() =>
        Services.GetRequiredService<NavigationManager>().NavigateTo("/somewhere-else");

    // ── A full page load ──────────────────────────────────────────────────────────

    [Fact]
    public void Anonymous_RendersNothing_AndNeverCallsTheService()
    {
        IRenderedComponent<AccountStatusBanner> cut = Render<AccountStatusBanner>();
        Navigate();

        cut.Markup.Should().BeEmpty();
        _statusService.CallCount.Should().Be(0,
            "an anonymous viewer never renders AccountStatusBanner's Authorized branch, so it must " +
            "short-circuit before querying");
    }

    [Theory]
    [InlineData(AccountStatusEnum.Active, null)]
    [InlineData(AccountStatusEnum.Warned, "warning")]
    [InlineData(AccountStatusEnum.Suspended, "suspended until")]
    [InlineData(AccountStatusEnum.Banned, "permanently banned")]
    public void AFullPageLoad_ShowsTheStandingAsItIsNow(AccountStatusEnum status, string? says)
    {
        _auth.SetAuthorized("user");
        (_statusService.Status, _statusService.SuspendedUntilUtc) = (status, new(2027, 8, 15, 0, 0, 0, DateTimeKind.Utc));

        IRenderedComponent<AccountStatusBanner> cut = Render<AccountStatusBanner>();

        if (says is null) cut.Markup.Should().BeEmpty();
        else cut.Find("[role='alert']").TextContent.Should().Contain(says);
        cut.Markup.Contains("Log out").Should().Be(status is AccountStatusEnum.Suspended or AccountStatusEnum.Banned,
            "a warning must not eject the user — no sign-out affordance");
    }

    [Fact]
    public async Task ThePagesOwnReading_IsTakenUpByTheInteractiveRender_WithoutAnother()
    {
        _auth.SetAuthorized("user");
        await this.RestoreAsync(new()
        {
            ["account-status"] = JsonSerializer.SerializeToUtf8Bytes(
                new AccountStatusDto(AccountStatusEnum.Warned, null), JsonSerializerOptions.Web),
        });

        IRenderedComponent<AccountStatusBanner> cut = Render<AccountStatusBanner>();

        cut.Find("[role='alert']").TextContent.Should().Contain("warning");
        _statusService.CallCount.Should().Be(0);
    }

    // ── An in-app navigation ──────────────────────────────────────────────────────

    [Fact]
    public void Navigation_WarnedFromLiveRead_RendersWarningBanner()
    {
        _auth.SetAuthorized("user");
        IRenderedComponent<AccountStatusBanner> cut = Render<AccountStatusBanner>();
        cut.Markup.Should().BeEmpty("the account is still Active before the first navigation");

        _statusService.Status = AccountStatusEnum.Warned;
        Navigate();

        cut.Find("[role='alert']").TextContent.Should().Contain("warning");
    }

    [Fact]
    public void Navigation_SuspendedFromLiveRead_RendersSuspendedCopyWithDateAndLogOut()
    {
        _auth.SetAuthorized("user");
        IRenderedComponent<AccountStatusBanner> cut = Render<AccountStatusBanner>();
        DateTime suspendedUntil = new(2026, 8, 15, 0, 0, 0, DateTimeKind.Utc);
        _statusService.Status = AccountStatusEnum.Suspended;
        _statusService.SuspendedUntilUtc = suspendedUntil;

        Navigate();

        string alert = cut.Find("[role='alert']").TextContent;
        alert.Should().Contain("suspended until");
        alert.Should().Contain(suspendedUntil.ToString("d"),
            "the copy must match CanalaveSignInManager.StandingRefusal verbatim, including the {0:d} date format");
        cut.Markup.Should().Contain("Log out");
    }

    [Fact]
    public void Navigation_BannedFromLiveRead_RendersBannedCopyWithLogOut()
    {
        _auth.SetAuthorized("user");
        IRenderedComponent<AccountStatusBanner> cut = Render<AccountStatusBanner>();
        _statusService.Status = AccountStatusEnum.Banned;

        Navigate();

        cut.Find("[role='alert']").TextContent.Should().Contain("permanently banned");
        cut.Markup.Should().Contain("Log out");
    }

    [Fact]
    public void Navigation_ActiveFromLiveRead_RemovesAnEarlierWarnedBanner()
    {
        _auth.SetAuthorized("user");
        _statusService.Status = AccountStatusEnum.Warned;
        IRenderedComponent<AccountStatusBanner> cut = Render<AccountStatusBanner>();
        cut.Markup.Should().NotBeEmpty("the account is Warned as the page loads");

        _statusService.Status = AccountStatusEnum.Active;
        Navigate();

        cut.Markup.Should().BeEmpty();
    }

    [Fact]
    public void Navigation_ServiceThrows_DegradesToLastKnownStatus()
    {
        _auth.SetAuthorized("user");
        _statusService.Status = AccountStatusEnum.Warned;
        IRenderedComponent<AccountStatusBanner> cut = Render<AccountStatusBanner>();
        _statusService.ThrowOnNextCall = true;

        Navigate();

        // Degraded but continuing (logging.md §"No silent catches" — the throw is still logged;
        // this test only pins the user-visible fallback behavior).
        cut.Find("[role='alert']").TextContent.Should().Contain("warning",
            "a failed refresh must keep showing the last-known status, not silently clear the banner");
    }
}
