using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A sign-in returns to the page it started from, and is remembered where its address says so. Which
/// addresses the redirect refuses is <c>IdentityRedirectManagerTests</c>' (Unit).
/// </summary>
[Collection("Postgres")]
public sealed class SignInReturnUrlTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Fact]
    public async Task ARecoveryCodeSignIn_ReturnsToThePageItStartedFrom()
    {
        const string page = "/story/1?x=1&y=2#comments";
        int userId = await SeedUserAsync("recovering");
        string email, recoveryCode;
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            User user = (await users.FindByIdAsync(userId.ToString()))!;
            email = user.Email!;
            (await users.SetTwoFactorEnabledAsync(user, true)).Succeeded.Should().BeTrue();
            recoveryCode = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
        }
        using HttpClient client = Factory.CreateClient(new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false });

        Uri secondFactor = (await SubmitAsync(client, $"/Account/Login?ReturnUrl={Uri.EscapeDataString(page)}", "login",
            new() { ["Input.Email"] = email, ["Input.Password"] = "Password123!" })).Location!;
        string html = await client.GetStringAsync(secondFactor);
        string recoveryLink = WebUtility.HtmlDecode(Regex.Match(html, "href=\"(Account/LoginWithRecoveryCode[^\"]*)\"").Groups[1].Value);
        Uri end = (await SubmitAsync(client, "/" + recoveryLink, "login-with-recovery-code",
            new() { ["Input.RecoveryCode"] = recoveryCode })).Location!;

        end.AbsoluteUri.Should().Be("https://localhost" + page);
    }

    [Theory]
    [InlineData("True", true)]
    [InlineData("maybe", false)]
    public async Task AnAuthenticatorCodeSignIn_IsRemembered_OnlyWhereItsAddressSaysTrue(string rememberMe, bool remembered)
    {
        int userId = await SeedUserAsync("remembering");
        string email, key;
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            User user = (await users.FindByIdAsync(userId.ToString()))!;
            email = user.Email!;
            (await users.ResetAuthenticatorKeyAsync(user)).Succeeded.Should().BeTrue();
            (await users.SetTwoFactorEnabledAsync(user, true)).Succeeded.Should().BeTrue();
            key = (await users.GetAuthenticatorKeyAsync(user))!;
        }
        // An address of its own, for the edge limit on account posts, as in RefusedAccountChangeTests.
        IPAddress address = new(Guid.NewGuid().ToByteArray());
        using HttpClient client = new(new CookieContainerHandler
        {
            InnerHandler = Factory.Server.CreateHandler(http => http.Connection.RemoteIpAddress = address),
        }) { BaseAddress = new("https://localhost") };
        await SubmitAsync(client, "/Account/Login", "login",
            new() { ["Input.Email"] = email, ["Input.Password"] = "Password123!" });

        HttpResponseHeaders signedIn = await SubmitAsync(client, $"/Account/LoginWith2fa?rememberMe={rememberMe}", "login-with-2fa",
            new() { ["Input.TwoFactorCode"] = RefusedAccountChangeTests.AppCode(key.ToLowerInvariant()) });

        // A cookie with no end goes when the browser closes.
        signedIn.GetValues("Set-Cookie").Single(c => c.StartsWith($".AspNetCore.{IdentityConstants.ApplicationScheme}=", StringComparison.Ordinal))
            .Contains("expires=").Should().Be(remembered);
    }

    private static async Task<HttpResponseHeaders> SubmitAsync(
        HttpClient client, string address, string handler, Dictionary<string, string> fields)
    {
        string form = await client.GetStringAsync(address);
        fields["_handler"] = handler;
        fields["__RequestVerificationToken"] =
            Regex.Match(form, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        using HttpResponseMessage response = await client.PostAsync(address, new FormUrlEncodedContent(fields));
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        return response.Headers;
    }

    /// <summary>
    /// A cookie handler's own redirect, on a sign-in or a sign-out, writes the address as it came, which
    /// Kestrel refuses outside ASCII. The test host does not, so each handler's event is asked itself.
    /// </summary>
    [Fact]
    public async Task NoCookieHandler_RedirectsToTheReturnAddress()
    {
        IOptionsMonitor<CookieAuthenticationOptions> cookies = Factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>();
        IEnumerable<AuthenticationScheme> schemes = (await Factory.Services.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync())
            .Where(scheme => scheme.HandlerType == typeof(CookieAuthenticationHandler));

        schemes.Select(scheme => scheme.Name).Should().Contain([IdentityConstants.ApplicationScheme, IdentityConstants.ExternalScheme]);
        foreach (AuthenticationScheme scheme in schemes)
        {
            CookieAuthenticationOptions options = cookies.Get(scheme.Name);
            DefaultHttpContext http = new();

            await options.Events.RedirectToReturnUrl(new(http, scheme, options, new AuthenticationProperties(), "/caf\u00e9"));

            http.Response.Headers.Location.Should().BeEmpty(scheme.Name);
        }
    }
}
