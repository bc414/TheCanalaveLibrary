using System.Net;
using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A change that gives an account a new security stamp ends its sessions at their next stamp check, all but the one
/// it was made in, and nothing done in an ended one renews it. What is asked is whether the cookie a browser holds
/// would pass that check; when the check comes is the framework's. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public sealed class SessionRenewalTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    internal const string Password = "Password123!";

    private static readonly string[] StampChanges =
    [
        "new password", "first password", "password by emailed link", "phone number", "address", "outside sign-in removed",
        "authenticator reset", "two-factor on", "two-factor on again", "two-factor off",
    ];

    public static TheoryData<string> Changes => [.. StampChanges];

    /// <summary>All but the one that an emailed link makes as it is opened.</summary>
    public static TheoryData<string> FormChanges => [.. StampChanges.Where(change => change != "address")];

    public static TheoryData<string> Renewals => [.. StampChanges, "setting saved", "mature content", "profile as it was"];

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task AChangeOfTheStamp_KeepsTheSessionItWasMadeIn_AndNoOther(string change)
    {
        int userId = await SeedForAsync(change);
        using Browser own = await SignInAsync(Factory, userId);
        using Browser other = await SignInAsync(Factory, userId);

        (await DoAsync(change, own.Client, userId)).Dispose();

        (await own.PassesTheStampCheckAsync()).Should().BeTrue();
        (await other.PassesTheStampCheckAsync()).Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(FormChanges))]
    public async Task APressBeforeTheFirstAnswerCame_IsAnsweredAsThatOne_AndKeepsTheSession_AndNoCopyOfIt(string change)
    {
        int userId = await SeedForAsync(change);
        using Browser own = await SignInAsync(Factory, userId);
        using Browser copy = Open(Factory);
        copy.Cookies.Container.Add(own.Client.BaseAddress!, own.Cookies.Container.GetCookies(own.Client.BaseAddress!));
        CookieContainerHandler cookies = new(own.Cookies.Container);
        using HttpClient pressing = RefusedAccountChangeTests.ClientOfItsOwnAddress(Factory, cookies);
        PressedTwice button = new() { InnerHandler = cookies.InnerHandler! };
        cookies.InnerHandler = button;

        (await DoAsync(change, pressing, userId, twice: true)).Dispose();
        (await DoAsync("mature content", copy.Client, userId)).Dispose();

        // The one first answer that showed something is told of instead.
        if (change is "two-factor on") button.Answers[1].Should().Contain("Your%20recovery%20codes");
        else button.Answers[1].Should().Be(button.Answers[0]);
        (await own.PassesTheStampCheckAsync()).Should().BeTrue();
        (await copy.PassesTheStampCheckAsync()).Should().BeFalse("whoever took the member's cookie has not the page the change was sent from");
    }

    [Fact]
    public async Task OpeningTheTwoFactorSetup_EndsNoSession()
    {
        int userId = await SeedUserAsync("setting-up");
        using Browser own = await SignInAsync(Factory, userId);
        using Browser other = await SignInAsync(Factory, userId);

        (await DoAsync("two-factor setup opened", own.Client, userId)).Dispose();

        (await own.PassesTheStampCheckAsync()).Should().BeTrue();
        (await other.PassesTheStampCheckAsync()).Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(Renewals))]
    public async Task AnEndedSession_IsNotRenewed_WhateverIsDoneInIt(string renewal)
    {
        int userId = await SeedForAsync(renewal);
        using Browser ended = await SignInAsync(Factory, userId);
        using (IServiceScope elsewhere = Factory.Services.CreateScope())
        {
            UserManager<User> users = elsewhere.ServiceProvider.GetRequiredService<UserManager<User>>();
            (await users.UpdateSecurityStampAsync((await users.FindByIdAsync(userId.ToString()))!)).Succeeded.Should().BeTrue();
        }

        (await DoAsync(renewal, ended.Client, userId)).Dispose();

        (await ended.PassesTheStampCheckAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task TheFormsAlreadyAnswered_AreForgottenBeforeTheNextTest()
    {
        IMemoryCache forms = Factory.Services.GetRequiredService<IMemoryCache>();
        forms.Set("form", "stamp");

        await InitializeAsync();

        forms.TryGetValue("form", out _).Should().BeFalse();
    }

    internal async Task<int> SeedForAsync(string change)
    {
        int userId = await SeedUserAsync("renewing");
        using IServiceScope scope = Factory.Services.CreateScope();
        UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        User user = (await users.FindByIdAsync(userId.ToString()))!;
        if (change is "outside sign-in removed")
            (await users.AddLoginAsync(user, new("Test", "key", "Test"))).Succeeded.Should().BeTrue();
        if (change is "two-factor on" or "two-factor on again")
            (await users.ResetAuthenticatorKeyAsync(user)).Succeeded.Should().BeTrue();
        if (change is "two-factor on again")
            (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10)).Should().NotBeNull();
        return userId;
    }

    /// <summary>Does in <paramref name="client"/>'s session what a member does on the account pages or the consent routes.
    /// It is answered as made, whatever fails after it (<see cref="StoredAccountChangeTests"/>).</summary>
    internal async Task<HttpResponseMessage> DoAsync(string action, HttpClient client, int userId, bool twice = false)
    {
        SetActiveUser(userId);
        using IServiceScope scope = Factory.Services.CreateScope();
        UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        User user = (await users.FindByIdAsync(userId.ToString()))!;
        IQueryable<User> stored = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.Where(u => u.Id == userId);
        // What the member can only have come to after signing in with the password alone.
        if (action is "first password") await stored.ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordHash, (string?)null));
        if (action is "two-factor off") await stored.ExecuteUpdateAsync(set => set.SetProperty(u => u.TwoFactorEnabled, true));

        HttpResponseMessage response = action switch
        {
            "new password" => await SubmitAsync("/Account/Manage/ChangePassword", "change-password", new()
            {
                ["Input.OldPassword"] = Password, ["Input.NewPassword"] = "Password456!", ["Input.ConfirmPassword"] = "Password456!",
            }),
            "first password" => await SubmitAsync("/Account/Manage/SetPassword", "set-password",
                new() { ["Input.NewPassword"] = "Password456!", ["Input.ConfirmPassword"] = "Password456!" }),
            "password by emailed link" => await SubmitAsync(
                "/Account/ResetPassword?code=" + ForALink(await users.GeneratePasswordResetTokenAsync(user)), "reset-password", new()
                {
                    ["Input.Email"] = user.Email!, ["Input.Password"] = "Password456!", ["Input.ConfirmPassword"] = "Password456!",
                }),
            "phone number" => await SubmitAsync("/Account/Manage", "profile", new() { ["Input.PhoneNumber"] = "5550100" }),
            "profile as it was" => await SubmitAsync("/Account/Manage", "profile", new() { ["Input.PhoneNumber"] = "" }),
            "address" => await client.GetAsync($"/Account/ConfirmEmailChange?userId={userId}&email=new-{user.Email}&code="
                + ForALink(await users.GenerateChangeEmailTokenAsync(user, "new-" + user.Email))),
            "outside sign-in removed" => await SubmitAsync("/Account/Manage/ExternalLogins", "remove-login-Test-key",
                new() { ["LoginProvider"] = "Test", ["ProviderKey"] = "key" }),
            "authenticator reset" => await SubmitAsync("/Account/Manage/ResetAuthenticator", "reset-authenticator", []),
            "two-factor setup opened" => await client.GetAsync("/Account/Manage/EnableAuthenticator"),
            "two-factor on" or "two-factor on again" => await SubmitAsync("/Account/Manage/EnableAuthenticator", "send-code", new()
            {
                ["Input.Code"] = RefusedAccountChangeTests.AppCode((await users.GetAuthenticatorKeyAsync(user))!.ToLowerInvariant()),
            }),
            "two-factor off" => await SubmitAsync("/Account/Manage/Disable2fa", "disable-2fa", []),
            "setting saved" => await SaveAppearanceAndOpenAPageAsync(client),
            "mature content" => await RefusedAccountChangeTests.SubmitAsync(client, "/Account/Manage", null,
                new() { ["enable"] = "true", ["returnUrl"] = "/" }, sendTo: "/content-gate/mature"),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
        };

        // A second press of Verify is not shown the codes, which the first answer held.
        response.StatusCode.Should().Be(action is "address" or "two-factor setup opened" or "setting saved" || (action is "two-factor on" && !twice)
            ? HttpStatusCode.OK : HttpStatusCode.Redirect);
        return response;

        Task<HttpResponseMessage> SubmitAsync(string page, string handler, Dictionary<string, string> fields) =>
            RefusedAccountChangeTests.SubmitAsync(client, page, handler, fields);

        static string ForALink(string code) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(code));
    }

    /// <summary>Saves a setting the sign-in carries a copy of, and asks for the page that would renew the session for it.</summary>
    internal static async Task<HttpResponseMessage> SaveAppearanceAndOpenAPageAsync(HttpClient client)
    {
        using HttpResponseMessage saved = await client.PutAsync("/api/user-settings/appearance?themeId=1&prefersAnimated=false", null);
        saved.StatusCode.Should().Be(HttpStatusCode.NoContent);
        return await client.GetAsync("/");
    }

    /// <summary>Signs the member in on the login page, in a browser that holds no session yet.</summary>
    internal static async Task<Browser> SignInAsync(WebApplicationFactory<Program> factory, int userId)
    {
        Browser browser = Open(factory);
        await LogInAsync(browser, userId);
        return browser;
    }

    /// <summary>Signs the member in on the login page, whoever the browser's session is.</summary>
    internal static async Task LogInAsync(Browser browser, int userId)
    {
        using IServiceScope scope = browser.Factory.Services.CreateScope();
        string email = (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.FindAsync(userId))!.Email!;
        using HttpResponseMessage signedIn = await RefusedAccountChangeTests.SubmitAsync(browser.Client, "/Account/Login", "login",
            new() { ["Input.Email"] = email, ["Input.Password"] = Password });
        signedIn.StatusCode.Should().Be(HttpStatusCode.Redirect);
    }

    internal static Browser Open(WebApplicationFactory<Program> factory)
    {
        CookieContainerHandler cookies = new();
        return new(factory, RefusedAccountChangeTests.ClientOfItsOwnAddress(factory, cookies), cookies);
    }

    /// <summary>Sends each form twice and passes on the second answer alone: a browser whose button is pressed again
    /// before the first answer comes drops that one, and the cookie in it.</summary>
    internal sealed class PressedTwice : DelegatingHandler
    {
        /// <summary>What the two presses of each form were answered, in turn.</summary>
        public List<string> Answers { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Post) return await base.SendAsync(request, cancellationToken);

            using (HttpResponseMessage first = await base.SendAsync(request, cancellationToken)) Answers.Add(SentAgainTests.Tell(first));
            HttpResponseMessage second = await base.SendAsync(request, cancellationToken);
            Answers.Add(SentAgainTests.Tell(second));
            return second;
        }
    }

    internal sealed record Browser(WebApplicationFactory<Program> Factory, HttpClient Client, CookieContainerHandler Cookies) : IDisposable
    {
        /// <summary>Asks of the session cookie held now what the site asks of it every 30 minutes.</summary>
        public async Task<bool> PassesTheStampCheckAsync()
        {
            using IServiceScope scope = Factory.Services.CreateScope();
            SignInManager<User> signIn = scope.ServiceProvider.GetRequiredService<SignInManager<User>>();
            signIn.Context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            return await signIn.ValidateSecurityStampAsync(Session()) is not null;
        }

        /// <summary>What the session cookie held now says of its member.</summary>
        public string? Claim(string type) => Session().FindFirstValue(type);

        /// <summary>The sign-in in the session cookie held now, as a page's circuit is given it.</summary>
        public ClaimsPrincipal Session()
        {
            CookieAuthenticationOptions cookie = Factory.Services
                .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
            string held = Cookies.Container.GetCookies(Client.BaseAddress!)[cookie.Cookie.Name!]!.Value;
            return cookie.TicketDataFormat.Unprotect(held)!.Principal;
        }

        public void Dispose() => Client.Dispose();
    }
}
