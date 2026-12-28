using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// An account form whose button is pressed again before the next page has come is answered as the first press was, which
/// the second would otherwise meet as a change already made. The browser keeps the second answer alone. The changes that
/// end sessions are <see cref="SessionRenewalTests"/>'. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public sealed class SentAgainTests(PostgresFixture postgres, EndedSessionTests.CookieHost host)
    : IntegrationTestBase(postgres), IClassFixture<EndedSessionTests.CookieHost>
{
    private const string Password = "Password123!";
    private const string AccountPage = "/Account/Manage";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARegistration_IsAnsweredAsMade(bool together)
    {
        using SessionRenewalTests.Browser browser = SessionRenewalTests.Open(host.Factory);
        Press register = await FillAsync(browser, "/Account/Register", "register", new()
        {
            ["Input.UserName"] = "Pressed_Twice", ["Input.Email"] = "twice@test.invalid",
            ["Input.Password"] = Password, ["Input.ConfirmPassword"] = Password,
        });

        (string first, string second) = await PressTwiceAsync(browser, register, together);

        first.Should().Contain("/Account/RegisterConfirmation?email=twice%40test.invalid");
        second.Should().Be(first);
        (await CountAsync($"""SELECT count(*)::int AS "Value" FROM "AspNetUsers" """)).Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARecoveryCode_SignsIn_AndIsTheOnlyOneSpent(bool together)
    {
        int userId = await SeedUserAsync("member");
        using IServiceScope scope = Factory.Services.CreateScope();
        UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        User user = (await users.FindByIdAsync(userId.ToString()))!;
        user.TwoFactorEnabled = true;
        string[] codes = [.. (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 2))!];
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        Press send = await FillAsync(browser, "/Account/LoginWithRecoveryCode", "login-with-recovery-code",
            new() { ["Input.RecoveryCode"] = codes[0] });

        (string first, string second) = await PressTwiceAsync(browser, send, together);

        second.Should().Be(first);
        (await IsSignedInAsync(browser)).Should().BeTrue();
        using IServiceScope after = Factory.Services.CreateScope();
        users = after.ServiceProvider.GetRequiredService<UserManager<User>>();
        (await users.CountRecoveryCodesAsync((await users.FindByIdAsync(userId.ToString()))!)).Should().Be(1);
    }

    /// <summary>Whoever has forgotten the password holds no session that the answer renews.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APasswordByEmailedLink_IsAnsweredAsSet_WithNoSession(bool together)
    {
        int userId = await SeedUserAsync("forgetful");
        string link, email;
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            User user = (await users.FindByIdAsync(userId.ToString()))!;
            email = user.Email!;
            link = "/Account/ResetPassword?code=" + WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(await users.GeneratePasswordResetTokenAsync(user)));
        }
        using SessionRenewalTests.Browser browser = SessionRenewalTests.Open(host.Factory);
        Press set = await FillAsync(browser, link, "reset-password", new()
        {
            ["Input.Email"] = email, ["Input.Password"] = "Password456!", ["Input.ConfirmPassword"] = "Password456!",
        });

        (string first, string second) = await PressTwiceAsync(browser, set, together);

        first.Should().Contain("/Account/ResetPasswordConfirmation");
        second.Should().Be(first);
    }

    /// <summary>By then the browser has the first answer's cookies, which the page's antiforgery token does not fit.</summary>
    [Fact]
    public async Task ASignInAndASignOut_PressedAgainWhileTheNextPageLoads_AreAnsweredAsDone()
    {
        int userId = await SeedUserAsync("member");
        using SessionRenewalTests.Browser browser = SessionRenewalTests.Open(host.Factory);
        Press signIn = await FillAsync(browser, "/Account/Login", "login", new()
        {
            ["Input.Email"] = (await StoredAsync(userId)).Email!, ["Input.Password"] = Password,
        });

        string[] signedIn = [await TellAsync(signIn(browser.Client)), await TellAsync(signIn(browser.Client))];
        bool isIn = await IsSignedInAsync(browser);
        Press signOut = await FillSignOutAsync(browser);
        string[] signedOut = [await TellAsync(signOut(browser.Client)), await TellAsync(signOut(browser.Client))];

        signedIn.Should().Equal("302 https://localhost/ ", "302 https://localhost/ ");
        isIn.Should().BeTrue();
        signedOut.Should().Equal("302 / ", "302 / ");
        (await IsSignedInAsync(browser)).Should().BeFalse();
    }

    [Fact]
    public async Task AFieldCorrectedBeforeTheSecondPress_IsStored_AndTheSessionKept()
    {
        int userId = await SeedUserAsync("member");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        Dictionary<string, string> fields = new() { ["Input.PhoneNumber"] = "5550100" };
        Press save = await FillAsync(browser, AccountPage, "profile", fields);
        using (SessionRenewalTests.Browser givenUp = CopyOf(browser)) (await save(givenUp.Client)).Dispose();

        fields["Input.PhoneNumber"] = "5550199";
        (await save(browser.Client)).Dispose();

        (await StoredAsync(userId)).PhoneNumber.Should().Be("5550199");
        (await IsSignedInAsync(browser)).Should().BeTrue();
    }

    [Fact]
    public async Task AFormSentAgainOnceTheAccountHasChanged_IsDoneAgain()
    {
        int userId = await SeedUserAsync("member");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        Press save = await FillAsync(browser, AccountPage, "profile", new() { ["Input.PhoneNumber"] = "5550100" });
        (await save(browser.Client)).Dispose();
        Press saveInAnotherTab = await FillAsync(browser, AccountPage, "profile", new() { ["Input.PhoneNumber"] = "5550199" });
        (await saveInAnotherTab(browser.Client)).Dispose();

        (await save(browser.Client)).Dispose();

        (await StoredAsync(userId)).PhoneNumber.Should().Be("5550100");
    }

    [Fact]
    public async Task AFormSentAgainAfterSigningOut_SignsNobodyIn()
    {
        int userId = await SeedUserAsync("member");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        Press save = await FillAsync(browser, AccountPage, "profile", new() { ["Input.PhoneNumber"] = "5550100" });
        (await save(browser.Client)).Dispose();
        (await (await FillSignOutAsync(browser))(browser.Client)).Dispose();

        (await save(browser.Client)).Dispose();

        (await IsSignedInAsync(browser)).Should().BeFalse();
    }

    [Fact]
    public async Task AnotherBrowser_IsNotGivenTheSignIn_ByTheSameForm()
    {
        int userId = await SeedUserAsync("member");
        using SessionRenewalTests.Browser browser = SessionRenewalTests.Open(host.Factory);
        using SessionRenewalTests.Browser another = SessionRenewalTests.Open(host.Factory);
        Press signIn = await FillAsync(browser, "/Account/Login", "login", new()
        {
            ["Input.Email"] = (await StoredAsync(userId)).Email!, ["Input.Password"] = Password,
        });
        (await signIn(browser.Client)).Dispose();

        using HttpResponseMessage answer = await signIn(another.Client);

        answer.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        answer.Headers.Contains("Set-Cookie").Should().BeFalse();
    }

    [Fact]
    public async Task AFormThatCannotBeRead_IsABadRequest()
    {
        using SessionRenewalTests.Browser browser = SessionRenewalTests.Open(host.Factory);
        Press tooMany = await FillAsync(browser, "/Account/Register", "register",
            Enumerable.Range(0, 1100).ToDictionary(field => "x" + field, _ => "1"));

        using HttpResponseMessage answer = await tooMany(browser.Client);

        answer.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    /// <summary>Sends the one page's form as it is filled in then.</summary>
    internal delegate Task<HttpResponseMessage> Press(HttpClient by);

    internal static async Task<Press> FillAsync(
        SessionRenewalTests.Browser browser, string page, string? form, Dictionary<string, string> fields, string? sendTo = null)
    {
        string token = Regex.Match(await browser.Client.GetStringAsync(page),
            "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        fields["__RequestVerificationToken"] = token;
        if (form is not null) fields["_handler"] = form;
        return by => by.PostAsync(sendTo ?? page, new FormUrlEncodedContent(fields));
    }

    private static Task<Press> FillSignOutAsync(SessionRenewalTests.Browser browser) =>
        FillAsync(browser, AccountPage, null, new() { ["returnUrl"] = "" }, sendTo: "/Account/Logout");

    /// <summary>What the two presses are answered. The second comes once the first is answered, whose answer the browser
    /// has dropped, or, <paramref name="together"/>, while the first is being stored.</summary>
    private async Task<(string First, string Second)> PressTwiceAsync(SessionRenewalTests.Browser browser, Press press, bool together)
    {
        using SessionRenewalTests.Browser givenUp = CopyOf(browser);
        if (!together) return (await TellAsync(press(givenUp.Client)), await TellAsync(press(browser.Client)));

        string[] answers = [];
        await WhileUncommittedAsync("""LOCK TABLE "AspNetUsers" IN SHARE MODE""", async () =>
        {
            Task<string> first = TellAsync(press(givenUp.Client));
            (await WaitUntilAsync(AnyLockWaitAsync)).Should().BeTrue("the first press has begun to store");
            answers = await Task.WhenAll(first, TellAsync(press(browser.Client)));
        }, then: "SELECT pg_sleep(0.3)"); // for the second press to come
        return (answers[0], answers[1]);
    }

    /// <summary>The status, where it leads and what it has the next page say.</summary>
    internal static string Tell(HttpResponseMessage answer) =>
        $"{(int)answer.StatusCode} {answer.Headers.Location} {(answer.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies)
            ? cookies.SingleOrDefault(cookie => cookie.StartsWith(IdentityRedirectManager.StatusCookieName, StringComparison.Ordinal)) : null)}";

    private static async Task<string> TellAsync(Task<HttpResponseMessage> sending)
    {
        using HttpResponseMessage answer = await sending;
        return Tell(answer);
    }

    private SessionRenewalTests.Browser CopyOf(SessionRenewalTests.Browser browser)
    {
        SessionRenewalTests.Browser copy = SessionRenewalTests.Open(host.Factory);
        copy.Cookies.Container.Add(copy.Client.BaseAddress!, browser.Cookies.Container.GetCookies(browser.Client.BaseAddress!));
        return copy;
    }

    private static async Task<bool> IsSignedInAsync(SessionRenewalTests.Browser browser)
    {
        using HttpResponseMessage page = await browser.Client.GetAsync(AccountPage);
        return page.StatusCode == HttpStatusCode.OK;
    }

    private async Task<User> StoredAsync(int userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == userId);
    }
}
