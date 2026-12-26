using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A session that a new password elsewhere has ended goes on until its next stamp check, and in that time changes
/// nothing on the account pages, which ask it to sign in again. The shared host takes every request for
/// <see cref="FakeActiveUserContext"/>'s, so this class has one that takes it for the session cookie's, as the site does.
/// Tier: Integration.
/// </summary>
[Collection("Postgres")]
public sealed class EndedSessionTests(PostgresFixture postgres, EndedSessionTests.CookieHost host)
    : IntegrationTestBase(postgres), IClassFixture<EndedSessionTests.CookieHost>
{
    private const string AccountPage = "/Account/Manage";
    private const string DeletePage = "/Account/Manage/DeletePersonalData";
    private const string GoodbyePage = "/Account/AccountDeleted";
    private static readonly Dictionary<string, string> Confirmed = new() { ["Input.Password"] = "Password123!" };

    [Fact]
    public async Task AnAccountsDeletion_IsNotDoneInAnEndedSession()
    {
        int userId = await SeedUserAsync("staying");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        (string address, string token) = await OpenDeletionAsync(browser.Client);
        await EndSessionsAsync(userId);

        using HttpResponseMessage sent = await PostAsync(browser.Client, address, "delete-user", token, Confirmed);

        sent.Headers.Location!.OriginalString.Should().Be(SignInLink.Href(DeletePage));
        (await IsStoredAsync(userId)).Should().BeTrue();
    }

    [Fact]
    public async Task AnAccountsDeletion_PressedAgain_IsAnsweredAsDone()
    {
        int userId = await SeedUserAsync("leaving");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        (string address, string token) = await OpenDeletionAsync(browser.Client);
        using HttpClient pressing = PressingTwice(browser);

        using HttpResponseMessage second = await PostAsync(pressing, address, "delete-user", token, Confirmed);
        string[] held = [.. browser.Cookies.Container.GetCookies(browser.Client.BaseAddress!).Select(cookie => cookie.Name)];
        using HttpResponseMessage signedOut = await PostAsync(browser.Client, address, "delete-user", token, Confirmed);

        (await IsStoredAsync(userId)).Should().BeFalse();
        second.Headers.Location!.OriginalString.Should().Be(GoodbyePage);
        held.Should().NotContain($".AspNetCore.{IdentityConstants.ApplicationScheme}", "the answer that signed the browser out was dropped");
        signedOut.Headers.Location!.OriginalString.Should().Be(GoodbyePage);
    }

    [Fact]
    public async Task AnAccountsDeletion_PressedAgainWhileItIsDone_IsAnsweredAsDone()
    {
        int userId = await SeedUserAsync("leaving");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        (string address, string token) = await OpenDeletionAsync(browser.Client);

        await WhileUncommittedAsync($"DELETE FROM \"AspNetUsers\" WHERE id = {userId}", async () =>
        {
            using HttpResponseMessage second = await PostAsync(browser.Client, address, "delete-user", token, Confirmed);
            second.Headers.Location!.AbsolutePath.Should().Be(GoodbyePage);
        });
    }

    [Fact]
    public async Task EveryAccountPage_AndWhatItsFormsAreSentTo_AsksAnEndedSessionToSignIn()
    {
        int userId = await SeedUserAsync("member");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        string token = await TokenAsync(browser.Client);
        await EndSessionsAsync(userId);

        List<string> asked = [];
        foreach (RouteEndpoint endpoint in host.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            string address = "/" + endpoint.RoutePattern.RawText!.TrimStart('/').Replace("{Id}", "AQID");
            LayoutAttribute? layout = endpoint.Metadata.GetMetadata<ComponentTypeMetadata>()?.Type.GetCustomAttribute<LayoutAttribute>();
            if (layout?.LayoutType != typeof(ManageLayout) && !address.StartsWith(AccountPage, StringComparison.OrdinalIgnoreCase)) continue;
            bool isPage = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Contains("GET");
            asked.Add(address);

            if (isPage)
            {
                using HttpResponseMessage opened = await browser.Client.GetAsync(address);
                opened.StatusCode.Should().Be(HttpStatusCode.Unauthorized, address);
                (await opened.Content.ReadAsStringAsync()).Should().Contain($"href=\"{SignInLink.Href(address)}\"", address);
            }
            using HttpResponseMessage sent = await PostAsync(browser.Client, address, "any", token, []);
            sent.StatusCode.Should().Be(HttpStatusCode.Redirect, address);
            sent.Headers.Location!.OriginalString.Should().Be(SignInLink.Href(isPage ? address : AccountPage));
            (await browser.Client.GetStringAsync(sent.Headers.Location)).Should().Contain("Error: That was not done.", address);
        }

        asked.Should().Contain([AccountPage, "/Account/Manage/Passkeys", "/Account/Manage/Email", "/Account/Manage/LinkExternalLogin"]);
        foreach (string options in (string[])["/Account/PasskeyCreationOptions", "/Account/PasskeyCreationOptions/"])
        {
            using HttpResponseMessage passkey = await browser.Client.PostAsync(options, null);
            passkey.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the device would keep a passkey that the site does not take");
        }
    }

    [Fact]
    public async Task AFormSentTwice_LeavesItsOwnSessionOnTheAccountPages_AndNoCopyOfIt()
    {
        int userId = await SeedUserAsync("member");
        using SessionRenewalTests.Browser own = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        using SessionRenewalTests.Browser copy = SessionRenewalTests.Open(host.Factory);
        copy.Cookies.Container.Add(copy.Client.BaseAddress!, own.Cookies.Container.GetCookies(own.Client.BaseAddress!));
        string token = await TokenAsync(own.Client);
        using HttpClient pressing = PressingTwice(own);

        using HttpResponseMessage second = await PostAsync(pressing, AccountPage, "profile", token, new() { ["Input.PhoneNumber"] = "5550100" });

        second.Headers.Location!.AbsolutePath.Should().Be(AccountPage);
        (await own.Client.GetAsync(AccountPage)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await copy.Client.GetAsync(AccountPage)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    /// <summary>The same browser, which drops the first answer of every form it sends.</summary>
    private HttpClient PressingTwice(SessionRenewalTests.Browser browser)
    {
        CookieContainerHandler cookies = new(browser.Cookies.Container);
        HttpClient client = RefusedAccountChangeTests.ClientOfItsOwnAddress(host.Factory, cookies);
        cookies.InnerHandler = new SessionRenewalTests.PressedTwice { InnerHandler = cookies.InnerHandler! };
        return client;
    }

    /// <summary>What a new password in another session does to this one.</summary>
    private async Task EndSessionsAsync(int userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        (await users.UpdateSecurityStampAsync((await users.FindByIdAsync(userId.ToString()))!)).Succeeded.Should().BeTrue();
    }

    private async Task<bool> IsStoredAsync(int userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.AnyAsync(u => u.Id == userId);
    }

    /// <summary>Opens the page that deletes the account, and returns where its form is sent, with its token.</summary>
    private static async Task<(string Address, string Token)> OpenDeletionAsync(HttpClient client)
    {
        string page = await client.GetStringAsync(DeletePage);
        return (Regex.Match(page, $"action=\"({DeletePage}[^\"]*)\"").Groups[1].Value, TokenOf(page));
    }

    /// <summary>The token of a page the session opened while it was live, which any form of its takes.</summary>
    private static async Task<string> TokenAsync(HttpClient client) =>
        TokenOf(await client.GetStringAsync(AccountPage));

    private static string TokenOf(string page) =>
        Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;

    private static Task<HttpResponseMessage> PostAsync(
        HttpClient client, string address, string form, string token, Dictionary<string, string> fields) =>
        client.PostAsync(address, new FormUrlEncodedContent(new Dictionary<string, string>(fields)
        {
            ["_handler"] = form, ["__RequestVerificationToken"] = token,
        }));

    public sealed class CookieHost(PostgresFixture postgres) : IDisposable
    {
        public WebApplicationFactory<Program> Factory { get; } = postgres.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.PostConfigure<AuthenticationOptions>(options =>
                options.DefaultScheme = options.DefaultAuthenticateScheme = options.DefaultChallengeScheme
                    = IdentityConstants.ApplicationScheme)));

        public void Dispose() => Factory.Dispose();
    }
}
