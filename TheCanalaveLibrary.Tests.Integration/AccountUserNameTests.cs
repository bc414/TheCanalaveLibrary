using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// The username is what every public page shows, so no account page makes it the member's address: the
/// scaffold's registration did, and so did its email change and outside sign-in pages.
/// </summary>
[Collection("Postgres")]
public sealed class AccountUserNameTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Fact]
    public async Task ConfirmingAnEmailChange_LeavesTheUsername()
    {
        int userId = await SeedUserAsync("emailchanger");
        const string newEmail = "changed@test.invalid";
        string userName, code;
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            User user = (await users.FindByIdAsync(userId.ToString()))!;
            userName = user.UserName!;
            code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(await users.GenerateChangeEmailTokenAsync(user, newEmail)));
        }
        using HttpClient client = Factory.CreateClient();

        string html = await client.GetStringAsync($"/Account/ConfirmEmailChange?userId={userId}&email={newEmail}&code={code}");

        html.Should().Contain("Thank you for confirming your email change.");
        User changed = await FindUserAsync(newEmail);
        changed.Id.Should().Be(userId);
        changed.UserName.Should().Be(userName);
    }

    [Fact]
    public async Task AnOutsideSignIn_TakesAChosenUsername_NeverTheAddress()
    {
        const string email = "outside@test.invalid";
        using HttpClient client = OutsideSignInClient(Factory, email);
        string token = await OpenOutsideFormAsync(client);

        using HttpResponseMessage refused = await SendOutsideFormAsync(client, token, email, email);
        refused.StatusCode.Should().Be(HttpStatusCode.OK);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("The Username must be 3 to 32 characters long");

        using HttpResponseMessage registered = await SendOutsideFormAsync(client, token, "Outside_Reader-1", email);
        registered.StatusCode.Should().Be(HttpStatusCode.Redirect);
        registered.Headers.Location!.ToString().Should().Contain("Account/RegisterConfirmation");
        User user = await FindUserAsync(email);
        user.UserName.Should().Be("Outside_Reader-1");
        user.ThemeId.Should().Be(1, "the default theme registration gives");
    }

    /// <summary>The check on every page to come: Identity itself refuses an address as a username.</summary>
    [Fact]
    public async Task AnAddress_IsNeverAUsername()
    {
        int userId = await SeedUserAsync("addressed");
        using IServiceScope scope = Factory.Services.CreateScope();
        UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        User user = (await users.FindByIdAsync(userId.ToString()))!;

        (await users.SetUserNameAsync(user, user.Email)).Errors.Should().ContainSingle()
            .Which.Code.Should().Be(nameof(IdentityErrorDescriber.InvalidUserName));
    }

    /// <summary>A browser holding the cookie an outside provider's callback leaves, begun by the member
    /// <paramref name="linkingUserId"/> to add the outside account to their own; no provider is configured to drive.</summary>
    internal static HttpClient OutsideSignInClient(WebApplicationFactory<Program> factory, string email, int? linkingUserId = null)
    {
        CookieAuthenticationOptions options = factory.Services
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ExternalScheme);
        ClaimsIdentity identity = new([new(ClaimTypes.NameIdentifier, "outside-key"), new(ClaimTypes.Email, email)], "Outside");
        AuthenticationProperties properties = new() { Items = { ["LoginProvider"] = "Outside" } };
        if (linkingUserId is not null) properties.Items["XsrfId"] = linkingUserId.ToString();
        CookieContainerHandler cookies = new();
        cookies.Container.Add(new Uri("https://localhost"), new Cookie(options.Cookie.Name!, options.TicketDataFormat.Protect(
            new AuthenticationTicket(new ClaimsPrincipal(identity), properties, IdentityConstants.ExternalScheme))));
        return RefusedAccountChangeTests.ClientOfItsOwnAddress(factory, cookies);
    }

    /// <summary>Opens the outside sign-in's registration form and returns the antiforgery token its sends carry.</summary>
    internal static async Task<string> OpenOutsideFormAsync(HttpClient client) =>
        Regex.Match(await client.GetStringAsync("/Account/ExternalLogin?Action=LoginCallback"),
            "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;

    internal static Task<HttpResponseMessage> SendOutsideFormAsync(HttpClient client, string token, string userName, string email) =>
        client.PostAsync("/Account/ExternalLogin", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "confirmation",
            ["__RequestVerificationToken"] = token,
            ["Input.UserName"] = userName,
            ["Input.Email"] = email,
        }));

    private async Task<User> FindUserAsync(string email)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.SingleAsync(u => u.Email == email);
    }
}
