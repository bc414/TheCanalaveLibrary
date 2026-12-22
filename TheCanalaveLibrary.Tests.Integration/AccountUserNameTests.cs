using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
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
        CookieContainerHandler cookies = new();
        cookies.Container.Add(new Uri("https://localhost"), ExternalSignInCookie(email));
        using HttpClient client = Factory.CreateDefaultClient(new Uri("https://localhost"), cookies);
        string form = await client.GetStringAsync("/Account/ExternalLogin?Action=LoginCallback");
        string token = Regex.Match(form, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;

        using HttpResponseMessage refused = await RegisterAsync(email);
        refused.StatusCode.Should().Be(HttpStatusCode.OK);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("The Username must be 3 to 32 characters long");

        using HttpResponseMessage registered = await RegisterAsync("Outside_Reader-1");
        registered.StatusCode.Should().Be(HttpStatusCode.Redirect);
        registered.Headers.Location!.ToString().Should().Contain("Account/RegisterConfirmation");
        User user = await FindUserAsync(email);
        user.UserName.Should().Be("Outside_Reader-1");
        user.ThemeId.Should().Be(1, "the default theme registration gives");

        Task<HttpResponseMessage> RegisterAsync(string userName) => client.PostAsync("/Account/ExternalLogin",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["_handler"] = "confirmation",
                ["__RequestVerificationToken"] = token,
                ["Input.UserName"] = userName,
                ["Input.Email"] = email,
            }));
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

    /// <summary>The cookie an outside provider's callback leaves; no provider is configured to drive.</summary>
    private Cookie ExternalSignInCookie(string email)
    {
        CookieAuthenticationOptions options = Factory.Services
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ExternalScheme);
        ClaimsIdentity identity = new([new(ClaimTypes.NameIdentifier, "outside-key"), new(ClaimTypes.Email, email)], "Outside");
        AuthenticationProperties properties = new() { Items = { ["LoginProvider"] = "Outside" } };
        return new Cookie(options.Cookie.Name!, options.TicketDataFormat.Protect(
            new AuthenticationTicket(new ClaimsPrincipal(identity), properties, IdentityConstants.ExternalScheme)));
    }

    private async Task<User> FindUserAsync(string email)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.SingleAsync(u => u.Email == email);
    }
}
