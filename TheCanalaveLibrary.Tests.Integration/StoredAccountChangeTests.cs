using System.Data.Common;
using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A change of the account that was stored says so when what follows it fails: the renewal of the session, the account's
/// read after it or the email. Each ended in the error page, so a member took the new password for refused and never saw
/// the recovery codes. The changes are <see cref="SessionRenewalTests"/>' own. An email asked for by itself that cannot be
/// sent is said in place too. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public sealed class StoredAccountChangeTests(PostgresFixture postgres, StoredAccountChangeTests.FailingHost host)
    : IntegrationTestBase(postgres), IClassFixture<StoredAccountChangeTests.FailingHost>
{
    private const string Password = "Password123!";
    private const string SignInAgain = "Please sign in again";
    private const string TwoFactorPage = "/Account/Manage/TwoFactorAuthentication";
    private const string RecoveryCodePage = "/Account/LoginWithRecoveryCode";

    private const string SaveOfTheAccount = "UPDATE \"AspNetUsers\"";
    private const string ReadOfTheAccount = "FROM \"AspNetUsers\"";

    /// <summary>What the session holds of the account beside its name (<see cref="SavedClaims"/>).</summary>
    private const string ReadOfTheSettings = "slug";

    private readonly SessionRenewalTests _member = new(postgres);

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        host.Fail(null);
        host.NoMail = false;
        host.BeforeALostCommitIsTriedAgain = null;
    }

    public static TheoryData<string, string, string> Changes => new()
    {
        { "new password", "/Account/Manage/ChangePassword", "Your password has been changed." },
        { "first password", "/Account/Manage/ChangePassword", "Your password has been set." },
        { "phone number", "/Account/Manage", "Your profile has been updated." },
        { "outside sign-in removed", "/Account/Manage/ExternalLogins", "The external login was removed." },
        { "two-factor off", TwoFactorPage, "2fa has been disabled." },
        { "authenticator reset", "/Account/Manage/EnableAuthenticator", "key has been reset" },
        { "two-factor on again", TwoFactorPage, "Your authenticator app has been verified." },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task AChangeWhoseSessionIsNotRenewed_SaysSo_AndAsksToSignInAgain(string change, string next, string says)
    {
        int userId = await _member.SeedForAsync(change);
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        string? before = (await StoredAsync(userId)).SecurityStamp;

        using HttpResponseMessage answer = await FailingAsync(SaveOfTheAccount, () => _member.DoAsync(change, browser.Client, userId));

        (await StoredAsync(userId)).SecurityStamp.Should().NotBe(before, "the change is stored");
        answer.Headers.Location!.PathAndQuery.Should().Be("/Account/Login?ReturnUrl=" + Uri.EscapeDataString(next));
        (await browser.Client.GetStringAsync(answer.Headers.Location)).Should().Contain(says).And.Contain(SignInAgain);
    }

    /// <summary>A page that sends its reader on takes the message without showing it, as the one for a first password did.</summary>
    [Theory]
    [MemberData(nameof(Changes))]
    public async Task AChange_IsSaidOnThePageItLeadsTo(string change, string next, string says)
    {
        int userId = await _member.SeedForAsync(change);
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);

        using HttpResponseMessage answer = await _member.DoAsync(change, browser.Client, userId);

        answer.Headers.Location!.AbsolutePath.Should().Be(next);
        (await browser.Client.GetStringAsync(answer.Headers.Location)).Should().Contain(says);
    }

    /// <summary>Nothing gave the account a new stamp, or all that failed is the store's own read after the save.</summary>
    [Theory]
    [InlineData("profile as it was", ReadOfTheSettings, false, null)]
    [InlineData("phone number", SaveOfTheAccount, true, "5550100")]
    public async Task AnAnswerWhoseSessionIsStillGood_DoesNotAskToSignInAgain(string change, string from, bool once, string? stored)
    {
        int userId = await _member.SeedForAsync(change);
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);

        using HttpResponseMessage answer = await FailingAsync(from, () => _member.DoAsync(change, browser.Client, userId), once);

        answer.Headers.Location!.AbsolutePath.Should().Be("/Account/Manage");
        (await StoredAsync(userId)).PhoneNumber.Should().Be(stored);
        (await browser.PassesTheStampCheckAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task RecoveryCodesJustMade_AreShownAllTheSame()
    {
        int userId = await _member.SeedForAsync("two-factor on");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);

        using HttpResponseMessage answer = await FailingAsync(SaveOfTheAccount, () => _member.DoAsync("two-factor on", browser.Client, userId));

        (await answer.Content.ReadAsStringAsync()).Should().Contain("class=\"recovery-code").And.Contain(SignInAgain);
        (await StoredAsync(userId)).TwoFactorEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task ANewAddress_IsConfirmed()
    {
        int userId = await _member.SeedForAsync("address");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);

        using HttpResponseMessage answer = await FailingAsync(SaveOfTheAccount, () => _member.DoAsync("address", browser.Client, userId));

        (await answer.Content.ReadAsStringAsync()).Should().Contain("Thank you for confirming your email change.").And.Contain(SignInAgain);
        (await StoredAsync(userId)).Email.Should().StartWith("new-");
    }

    [Fact]
    public async Task APasswordByEmailedLink_LeadsOnToTheSignIn()
    {
        int userId = await _member.SeedForAsync("password by emailed link");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);

        using HttpResponseMessage answer = await FailingAsync(SaveOfTheAccount,
            () => _member.DoAsync("password by emailed link", browser.Client, userId));

        answer.Headers.Location!.AbsolutePath.Should().Be("/Account/ResetPasswordConfirmation");
    }

    /// <summary>The page it leads back to renews the session too, and failed in its turn.</summary>
    [Fact]
    public async Task TheMatureContentChoice_LeadsBackToThePage_AndReachesTheSessionOnceItCanBeRenewed()
    {
        int userId = await _member.SeedForAsync("mature content");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);

        (await FailingAsync(ReadOfTheSettings, () => _member.DoAsync("mature content", browser.Client, userId))).Dispose();

        (await StoredAsync(userId)).ShowMatureContent.Should().BeTrue();
        foreach (string read in new[] { ReadOfTheAccount, ReadOfTheSettings })
        {
            using HttpResponseMessage page = await FailingAsync(read, () => browser.Client.GetAsync("/"));
            page.StatusCode.Should().Be(HttpStatusCode.OK);
        }
        browser.Claim(ActiveUserClaimTypes.ShowMatureContent).Should().Be("False");
        (await browser.Client.GetAsync("/")).Dispose();
        browser.Claim(ActiveUserClaimTypes.ShowMatureContent).Should().Be("True");
    }

    [Fact]
    public async Task ADeletedAccount_EndsItsSession_AndLeadsToTheGoodbyePage()
    {
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, await SeedUserAsync("leaving"));

        using HttpResponseMessage answer = await FailingAsync("DELETE FROM \"AspNetUsers\"", () => RefusedAccountChangeTests.SubmitAsync(
            browser.Client, "/Account/Manage/DeletePersonalData", "delete-user", new() { ["Input.Password"] = Password }));

        answer.Headers.Location!.AbsolutePath.Should().Be("/Account/AccountDeleted");
        answer.Headers.GetValues("Set-Cookie").Should().Contain(c => c.StartsWith($".AspNetCore.{IdentityConstants.ApplicationScheme}=;"));
        (await CountAsync($"""SELECT count(*)::int AS "Value" FROM "AspNetUsers" """)).Should().Be(0);
    }

    [Fact]
    public async Task ARecoveryCode_WhoseSessionCannotBeMade_IsStillGood()
    {
        (int userId, string code) = await SeedWithARecoveryCodeAsync();
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);

        using (HttpResponseMessage failed = await FailingAsync(ReadOfTheSettings, () => SendRecoveryCodeAsync(browser, code)))
            (await failed.Content.ReadAsStringAsync()).Should().Contain("Something went wrong displaying this page.");
        using HttpResponseMessage signedIn = await SendRecoveryCodeAsync(browser, code);

        signedIn.StatusCode.Should().Be(HttpStatusCode.Redirect);
        (await browser.PassesTheStampCheckAsync()).Should().BeTrue();
        (await WithUserAsync(userId, (users, user) => users.CountRecoveryCodesAsync(user))).Should().Be(0);
    }

    /// <summary>The browser holds another member's session, which a sign-in ends. One that the second try refuses, though the
    /// first had made it, signs nobody in and ends no session.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARecoveryCode_WhoseCommitIsLostAndTriedAgain_IsAnsweredByTheSecondTryAlone(bool bannedBetween)
    {
        (int userId, string code) = await SeedWithARecoveryCodeAsync();
        int anotherId = await SeedUserAsync("another");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, anotherId);
        using SessionRenewalTests.Browser copy = SessionRenewalTests.Open(host.Factory);
        copy.Cookies.Container.Add(copy.Client.BaseAddress!, browser.Cookies.Container.GetCookies(browser.Client.BaseAddress!));
        await SessionRenewalTests.LogInAsync(browser, userId);
        host.BeforeALostCommitIsTriedAgain = () => bannedBetween ? SetAccountStatusAsync(userId, AccountStatusEnum.Banned) : Task.CompletedTask;

        using HttpResponseMessage answer = await SendRecoveryCodeAsync(browser, code);

        host.BeforeALostCommitIsTriedAgain.Should().BeNull();
        answer.StatusCode.Should().Be(bannedBetween ? HttpStatusCode.OK : HttpStatusCode.Redirect);
        (await answer.Content.ReadAsStringAsync()).Contains("permanently banned").Should().Be(bannedBetween);
        browser.Session().GetUserId().Should().Be(bannedBetween ? anotherId : userId);
        using HttpResponseMessage another = await copy.Client.GetAsync("/Account/Manage");
        another.StatusCode.Should().Be(bannedBetween ? HttpStatusCode.OK : HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ARegistrationWhoseEmailCannotBeSent_LeadsToThePageThatSendsItAgain()
    {
        using SessionRenewalTests.Browser browser = SessionRenewalTests.Open(host.Factory);
        host.NoMail = true;

        using HttpResponseMessage answer = await RefusedAccountChangeTests.SubmitAsync(browser.Client, "/Account/Register", "register", new()
        {
            ["Input.UserName"] = "Unmailed", ["Input.Email"] = "unmailed@test.invalid",
            ["Input.Password"] = Password, ["Input.ConfirmPassword"] = Password,
        });

        await ShouldLeadToResendAsync(browser.Client, answer);
    }

    [Fact]
    public async Task AnOutsideRegistrationWhoseEmailCannotBeSent_LeadsThereToo_AndACorrectionSaysThatItIsStored()
    {
        const string resend = "/Account/ResendEmailConfirmation";
        using HttpClient client = AccountUserNameTests.OutsideSignInClient(host.Factory, "outside@test.invalid");
        string token = await AccountUserNameTests.OpenOutsideFormAsync(client);
        host.NoMail = true;

        using HttpResponseMessage answer = await AccountUserNameTests.SendOutsideFormAsync(client, token, "Outside_Reader", "outside@test.invalid");
        await ShouldLeadToResendAsync(client, answer);
        Dictionary<string, string> corrected = new() { ["Input.Email"] = "corrected@test.invalid", ["Input.CorrectsAddress"] = "true" };
        using HttpResponseMessage unsent = await RefusedAccountChangeTests.SubmitAsync(client, resend, "resend-email-confirmation", corrected);

        (await unsent.Content.ReadAsStringAsync()).Should().Contain("could not be sent").And.Contain("is saved as your account");
        (await CountAsync($"""SELECT count(*)::int AS "Value" FROM "AspNetUsers" WHERE email = 'corrected@test.invalid'""")).Should().Be(1);
        host.NoMail = false;
        using HttpResponseMessage sent = await RefusedAccountChangeTests.SubmitAsync(client, resend, "resend-email-confirmation", corrected);
        (await sent.Content.ReadAsStringAsync()).Should().Contain("Verification email sent.");
    }

    [Theory]
    [InlineData("/Account/ResendEmailConfirmation", "resend-email-confirmation", "Input.Email")]
    [InlineData("/Account/ForgotPassword", "forgot-password", "Input.Email")]
    [InlineData("/Account/Manage/Email", "change-email", "Input.NewEmail")]
    [InlineData("/Account/Manage/Email", "send-verification", null)]
    public async Task AnEmailAskedForThatCannotBeSent_IsSaidInPlace_WithTheAddressStillThere(string page, string form, string? field)
    {
        int userId = await SeedUserAsync("asking");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        // That form's button is there only while the address is not confirmed, and no member with such an address can sign in.
        if (form is "send-verification") await ExecuteAsync($"""UPDATE "AspNetUsers" SET email_confirmed = false WHERE id = {userId}""");
        string address = (await StoredAsync(userId)).Email!;
        if (form is "change-email") address = "new-" + address;
        host.NoMail = true;

        using HttpResponseMessage answer = await RefusedAccountChangeTests.SubmitAsync(
            browser.Client, page, form, field is null ? [] : new() { [field] = address });

        answer.StatusCode.Should().Be(HttpStatusCode.OK);
        (await answer.Content.ReadAsStringAsync()).Should().Contain("The email could not be sent. Please try again later.")
            .And.Contain($"value=\"{address}\"").And.NotContain("Please check your email.");
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────

    private static async Task ShouldLeadToResendAsync(HttpClient client, HttpResponseMessage answer)
    {
        answer.StatusCode.Should().Be(HttpStatusCode.Redirect);
        answer.Headers.Location!.AbsolutePath.Should().Be("/Account/ResendEmailConfirmation");
        (await client.GetStringAsync(answer.Headers.Location)).Should().Contain("Your account was created");
    }

    /// <summary>The answer to what <paramref name="send"/> sends while reads fail as <see cref="FailingHost.Fail"/> says.</summary>
    private async Task<HttpResponseMessage> FailingAsync(string from, Func<Task<HttpResponseMessage>> send, bool once = false)
    {
        host.Fail(from, once);
        HttpResponseMessage answer = await send();
        host.Reached.Should().BeTrue();
        host.Fail(null);
        return answer;
    }

    private static Task<HttpResponseMessage> SendRecoveryCodeAsync(SessionRenewalTests.Browser browser, string code) =>
        RefusedAccountChangeTests.SubmitAsync(browser.Client, RecoveryCodePage, "login-with-recovery-code", new() { ["Input.RecoveryCode"] = code });

    private async Task<(int UserId, string Code)> SeedWithARecoveryCodeAsync()
    {
        int userId = await SeedUserAsync("recovering");
        return (userId, await WithUserAsync(userId, async (users, user) =>
        {
            user.TwoFactorEnabled = true;
            return (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
        }));
    }

    private Task<User> StoredAsync(int userId) => WithUserAsync(userId, (_, user) => Task.FromResult(user));

    private async Task<T> WithUserAsync<T>(int userId, Func<UserManager<User>, User, Task<T>> act)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        return await act(users, (await users.FindByIdAsync(userId.ToString()))!);
    }

    /// <summary>The site, whose account context stops reading or loses a commit, or whose mail stops being sent, where a
    /// test says so.</summary>
    public sealed class FailingHost(PostgresFixture postgres) : DbCommandInterceptor, IDbTransactionInterceptor, IEmailSender<User>, IDisposable
    {
        private WebApplicationFactory<Program>? _factory;
        private string? _from;
        private bool _once, _seen;

        public WebApplicationFactory<Program> Factory => _factory ??= postgres.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services
                .ConfigureDbContext<ApplicationDbContext>(options => options.AddInterceptors(this))
                .AddSingleton<IEmailSender<User>>(this)
                .AddScoped<IActiveUserContext, ServerActiveUserContext>()
                .PostConfigure<AuthenticationOptions>(options =>
                    options.DefaultScheme = options.DefaultAuthenticateScheme = options.DefaultChallengeScheme
                        = IdentityConstants.ApplicationScheme)));

        public bool NoMail { get; set; }

        /// <summary>Has the next commit never land, and runs this before it is tried again.</summary>
        public Func<Task>? BeforeALostCommitIsTriedAgain { get; set; }

        /// <summary>Whether reads fail now, or did, the one that was to.</summary>
        public bool Reached { get; private set; }

        /// <summary>Has every read fail, or the next one alone: from the commit of the write that holds <paramref name="from"/>,
        /// or from the read that does.</summary>
        public void Fail(string? from, bool once = false) => (_from, _once, _seen, Reached) = (from, once, false, false);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (_from is not null && command.CommandText.Contains(_from, StringComparison.Ordinal))
            {
                if (command.CommandText.StartsWith("SELECT", StringComparison.Ordinal)) Reached = true;
                else _seen = true;
            }
            if (_from is not null && Reached)
            {
                if (_once) _from = null;
                throw new InvalidDataException("Nothing can be read.");
            }
            return new(result);
        }

        public async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (BeforeALostCommitIsTriedAgain is not { } meanwhile) return result;
            BeforeALostCommitIsTriedAgain = null;
            await transaction.RollbackAsync(cancellationToken);
            await meanwhile();
            throw new NpgsqlException("The connection dropped before the commit.", new IOException("connection reset"));
        }

        public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            Reached |= _seen;
            return Task.CompletedTask;
        }

        public Task SendConfirmationLinkAsync(User user, string email, string confirmationLink) =>
            NoMail ? throw new InvalidOperationException("No mail server answers.") : Task.CompletedTask;

        public Task SendPasswordResetLinkAsync(User user, string email, string resetLink) =>
            SendConfirmationLinkAsync(user, email, resetLink);

        public Task SendPasswordResetCodeAsync(User user, string email, string resetCode) => Task.CompletedTask;

        public void Dispose() => _factory?.Dispose();
    }
}
