using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A member whose sign-in has proved the account, by whichever of the ways, is told why it is refused: only the right
/// password did (2026-12-23). Tier: Integration.
/// </summary>
[Collection("Postgres")]
public sealed class RefusedSignInTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private const string Banned = "This account has been permanently banned.";
    private const string Suspended = "This account is suspended until ";
    private const string Unconfirmed = "email address is not confirmed yet";
    private const string Invalid = "Invalid login attempt.";
    private const string Resend = "/Account/ResendEmailConfirmation";

    private int _userId;
    private string _email = null!;
    private HttpClient _client = null!;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _userId = await SeedUserAsync("refused");
        _email = (await StoredAsync()).Email!;
        _client = RefusedAccountChangeTests.ClientOfItsOwnAddress(Factory);
        _client.DefaultRequestHeaders.Add("Origin", "https://localhost");
    }

    [Theory]
    [InlineData(AccountStatusEnum.Banned, Banned)]
    [InlineData(AccountStatusEnum.Suspended, Suspended)]
    public async Task AnOutsideSignIn_IsToldTheAccountsStanding_AndNeverAskedToRegister(AccountStatusEnum status, string told)
    {
        await AttachOutsideLoginAsync();
        await RefuseAsync(status);
        using HttpClient client = AccountUserNameTests.OutsideSignInClient(Factory, _email);

        string page = await client.GetStringAsync("/Account/ExternalLogin?Action=LoginCallback");

        page.Should().Contain(told).And.NotContain("Input.UserName");
    }

    [Fact]
    public async Task AnOutsideSignIn_WhoseAddressIsNotConfirmed_CorrectsIt_AndSignsInOnceThatOneIs()
    {
        const string corrected = "corrected@test.invalid";
        await AttachOutsideLoginAsync();
        await UnconfirmAsync();
        string firstLink = await ConfirmationLinkAsync();
        using HttpClient client = AccountUserNameTests.OutsideSignInClient(Factory, _email);

        using HttpResponseMessage refused = await client.GetAsync("/Account/ExternalLogin?Action=LoginCallback");
        refused.Headers.Location!.AbsolutePath.Should().Be(Resend);
        (await client.GetStringAsync(Resend)).Should().Contain(Unconfirmed).And.Contain($"value=\"{_email}\"");
        using HttpResponseMessage sent = await ResendAsync(client, corrected);

        (await sent.Content.ReadAsStringAsync()).Should().Contain("Verification email sent.");
        (await StoredAsync()).Should().Match<User>(u => u.Email == corrected && !u.EmailConfirmed);
        (await _client.GetStringAsync(firstLink)).Should().Contain("Error confirming your email.", "that address is not the member's");
        (await _client.GetStringAsync(await ConfirmationLinkAsync())).Should().Contain("Thank you for confirming your email.");
        using HttpResponseMessage signedIn = await client.GetAsync("/Account/ExternalLogin?Action=LoginCallback");
        signedIn.Headers.Location!.AbsoluteUri.Should().Be("https://localhost/");
    }

    [Fact]
    public async Task AnAddressAnotherAccountHas_IsRefusedByName()
    {
        await AttachOutsideLoginAsync();
        await UnconfirmAsync();
        await ExecuteAsync($"""UPDATE "AspNetUsers" SET email = 'taken@test.invalid', normalized_email = 'TAKEN@TEST.INVALID' WHERE id = {await SeedUserAsync("taker")}""");
        using HttpClient client = AccountUserNameTests.OutsideSignInClient(Factory, _email);

        using HttpResponseMessage refused = await ResendAsync(client, "taken@test.invalid");

        WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()).Should().Contain("Email 'taken@test.invalid' is already taken.");
        (await StoredAsync()).Email.Should().Be(_email);
    }

    [Fact]
    public async Task AnAddressTakenBetweenTheCheckAndTheSave_IsRefusedByName()
    {
        await SeedUserAsync("taker");
        await UnconfirmAsync();
        InterleavingCommandInterceptor interceptor = new(ConnectionString, """UPDATE "AspNetUsers" SET""",
            $"""UPDATE "AspNetUsers" SET normalized_email = 'CORRECTED@TEST.INVALID' WHERE id <> {_userId}""", interceptReaders: true);
        using IServiceScope scope = Factory.Services.CreateScope();
        (CanalaveUserStore store, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<CanalaveUserStore>(scope, ConnectionString, interceptor);
        await using (writeDb)
        {
            UserManager<User> users = ActivatorUtilities.CreateInstance<UserManager<User>>(scope.ServiceProvider, store);

            IdentityResult result = await new ExternalLoginRegistrationService(writeDb, users)
                .CorrectAddressAsync(_userId, "corrected@test.invalid");

            interceptor.Fired.Should().BeTrue("the marker must match the save, or this test proves nothing");
            result.Errors.Should().ContainSingle().Which.Code.Should().Be(nameof(IdentityErrorDescriber.DuplicateEmail));
        }
        (await StoredAsync()).Email.Should().Be(_email);
    }

    [Theory]
    [InlineData("email = 'corrected@test.invalid', normalized_email = 'CORRECTED@TEST.INVALID'", true)]
    [InlineData("email_confirmed = true", false)]
    public async Task ACorrection_WaitsForAnotherChangeOfTheAccount_AndAnswersByWhatItLeft(string otherChange, bool succeeds)
    {
        await UnconfirmAsync();
        IdentityResult? result = null;

        await WhileUncommittedAsync(
            $"""UPDATE "AspNetUsers" SET concurrency_stamp = 'changed', {otherChange} WHERE id = {_userId}""", async () =>
            {
                using IServiceScope scope = Factory.Services.CreateScope();
                result = await scope.ServiceProvider.GetRequiredService<ExternalLoginRegistrationService>()
                    .CorrectAddressAsync(_userId, "corrected@test.invalid");
            });

        result!.Succeeded.Should().Be(succeeds);
        (await StoredAsync()).Email.Should().Be(succeeds ? "corrected@test.invalid" : _email, "a confirmed address is never replaced here");
    }

    [Fact]
    public async Task ACorrectionSentAfterTheOutsideSignInRanOut_SaysThatNothingWasSent()
    {
        using HttpResponseMessage response = await SubmitAsync(Resend, "resend-email-confirmation",
            new() { ["Input.Email"] = "corrected@test.invalid", ["Input.CorrectsAddress"] = "true" });

        response.Headers.Location!.AbsolutePath.Should().Be("/Account/Login");
        (await _client.GetStringAsync("/Account/Login")).Should().Contain("No email was sent.");
    }

    [Fact]
    public async Task AnAcceptedPasskey_IsToldTheAccountsStanding()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        ECPoint point = key.ExportParameters(includePrivateParameters: false).Q;
        await WithUserAsync(async (users, user) => (await users.AddOrUpdatePasskeyAsync(user, new UserPasskeyInfo([1, 2, 3],
            // The public key as CBOR: EC2, ES256, P-256, x and y.
            [0xA5, 0x01, 0x02, 0x03, 0x26, 0x20, 0x01, 0x21, 0x58, 0x20, .. point.X!, 0x22, 0x58, 0x20, .. point.Y!],
            DateTimeOffset.UtcNow, 0, null, true, false, false, [2], [3]))).Succeeded.Should().BeTrue());

        await RefuseAsync(AccountStatusEnum.Suspended);
        using HttpResponseMessage refused = await PasskeySignInAsync(key);
        (await refused.Content.ReadAsStringAsync()).Should().Contain(Suspended);

        await RefuseAsync(AccountStatusEnum.Active);
        using HttpResponseMessage signedIn = await PasskeySignInAsync(key);
        signedIn.StatusCode.Should().Be(HttpStatusCode.Redirect, "the passkey itself is a good one");
    }

    /// <summary>The framework signs a recovery code in without asking whether the account may.</summary>
    [Theory]
    [InlineData("/Account/LoginWith2fa", "login-with-2fa", "Input.TwoFactorCode")]
    [InlineData("/Account/LoginWithRecoveryCode", "login-with-recovery-code", "Input.RecoveryCode")]
    public async Task AMemberBannedBetweenThePasswordAndTheCode_IsToldSo_AndNotSignedIn(string page, string handler, string field)
    {
        string code = "";
        await WithUserAsync(async (users, user) =>
        {
            (await users.ResetAuthenticatorKeyAsync(user)).Succeeded.Should().BeTrue();
            (await users.SetTwoFactorEnabledAsync(user, true)).Succeeded.Should().BeTrue();
            code = handler == "login-with-2fa"
                ? RefusedAccountChangeTests.AppCode((await users.GetAuthenticatorKeyAsync(user))!.ToLowerInvariant())
                : (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
        });
        using HttpResponseMessage first = await PasswordSignInAsync();
        first.Headers.Location!.AbsolutePath.Should().Be("/Account/LoginWith2fa");
        await RefuseAsync(AccountStatusEnum.Banned);

        using HttpResponseMessage response = await SubmitAsync(page, handler, new() { [field] = code });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain(Banned);
    }

    [Fact]
    public async Task ARecoveryCode_WhoseSignInFailsToClearTheWrongPasswordsBeforeIt_IsNotSpent()
    {
        string code = "";
        await WithUserAsync(async (users, user) =>
        {
            (await users.SetTwoFactorEnabledAsync(user, true)).Succeeded.Should().BeTrue();
            code = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
        });
        await GuessWrongAsync(1);
        using HttpResponseMessage first = await PasswordSignInAsync();
        Task<HttpResponseMessage> SignInAsync() =>
            SubmitAsync("/Account/LoginWithRecoveryCode", "login-with-recovery-code", new() { ["Input.RecoveryCode"] = code });

        await ExecuteAsync("ALTER TABLE \"AspNetUsers\" ADD CONSTRAINT never_cleared CHECK (access_failed_count > 0) NOT VALID");
        try
        {
            using HttpResponseMessage failed = await SignInAsync();
            failed.StatusCode.Should().NotBe(HttpStatusCode.Redirect, "the count could not be cleared");
        }
        finally
        {
            await ExecuteAsync("ALTER TABLE \"AspNetUsers\" DROP CONSTRAINT never_cleared");
        }

        using HttpResponseMessage signedIn = await SignInAsync();
        signedIn.StatusCode.Should().Be(HttpStatusCode.Redirect);
        (await StoredAsync()).AccessFailedCount.Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheRightPassword_IsToldThatTheAddressIsNotConfirmed_AndClearsTheWrongOnesBeforeIt(bool twoFactor)
    {
        await UnconfirmAsync();
        await ExecuteAsync($"UPDATE \"AspNetUsers\" SET two_factor_enabled = {twoFactor} WHERE id = {_userId}");
        await GuessWrongAsync(4);

        using HttpResponseMessage right = await PasswordSignInAsync();

        (await right.Content.ReadAsStringAsync()).Should().Contain(Unconfirmed).And.NotContain(Invalid);
        await GuessWrongAsync(1);
    }

    /// <summary>The refused account answers as the active one does, so its lockout tells a stranger nothing of its
    /// standing.</summary>
    [Theory]
    [InlineData(AccountStatusEnum.Active)]
    [InlineData(AccountStatusEnum.Banned)]
    public async Task TheFifthWrongPassword_LocksARefusedAccountAsAnyOther_AndTheRightOneThenSaysNoMore(AccountStatusEnum status)
    {
        await RefuseAsync(status);
        await GuessWrongAsync(4);

        using HttpResponseMessage fifth = await PasswordSignInAsync("Wrong123!");
        using HttpResponseMessage right = await PasswordSignInAsync();

        fifth.Headers.Location!.AbsolutePath.Should().Be("/Account/Lockout");
        right.Headers.Location!.AbsolutePath.Should().Be("/Account/Lockout");
    }

    private async Task GuessWrongAsync(int times)
    {
        for (int guess = 0; guess < times; guess++)
        {
            using HttpResponseMessage wrong = await PasswordSignInAsync("Wrong123!");
            (await wrong.Content.ReadAsStringAsync()).Should().Contain(Invalid).And.NotContain(Unconfirmed).And.NotContain(Banned);
        }
    }

    private Task RefuseAsync(AccountStatusEnum status) => SetAccountStatusAsync(
        _userId, status, status == AccountStatusEnum.Suspended ? DateTime.UtcNow.AddDays(7) : null);

    private Task UnconfirmAsync() => ExecuteAsync($"""UPDATE "AspNetUsers" SET email_confirmed = false WHERE id = {_userId}""");

    private Task AttachOutsideLoginAsync() => WithUserAsync(async (users, user) =>
        (await users.AddLoginAsync(user, new UserLoginInfo("Outside", "outside-key", "Outside"))).Succeeded.Should().BeTrue());

    private async Task<string> ConfirmationLinkAsync()
    {
        string code = "";
        await WithUserAsync(async (users, user) => code = await users.GenerateEmailConfirmationTokenAsync(user));
        return $"/Account/ConfirmEmail?userId={_userId}&code={WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(code))}";
    }

    private async Task<User> StoredAsync()
    {
        User? stored = null;
        await WithUserAsync((_, user) => Task.FromResult(stored = user));
        return stored!;
    }

    private async Task WithUserAsync(Func<UserManager<User>, User, Task> act)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        await act(users, (await users.FindByIdAsync(_userId.ToString()))!);
    }

    private Task<HttpResponseMessage> PasswordSignInAsync(string password = "Password123!") =>
        SubmitAsync("/Account/Login", "login", new() { ["Input.Email"] = _email, ["Input.Password"] = password });

    /// <summary>Signs in as the login page's script does, with what an authenticator holding <paramref name="key"/> answers.</summary>
    private async Task<HttpResponseMessage> PasskeySignInAsync(ECDsa key)
    {
        using HttpRequestMessage asking = new(HttpMethod.Post, "/Account/PasskeyRequestOptions")
        {
            Content = new FormUrlEncodedContent([new("email", "")]),
        };
        asking.Headers.Add("RequestVerificationToken",
            Regex.Match(await _client.GetStringAsync("/Account/Login"), "request-token-value=\"([^\"]+)\"").Groups[1].Value);
        using HttpResponseMessage asked = await _client.SendAsync(asking);
        using JsonDocument options = JsonDocument.Parse(await asked.Content.ReadAsStringAsync());

        byte[] clientData = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "webauthn.get", challenge = options.RootElement.GetProperty("challenge").GetString(), origin = "https://localhost", crossOrigin = false,
        });
        // The site's name hashed, the flags for a present and verified user, and the signature count.
        byte[] authenticatorData = [.. SHA256.HashData("localhost"u8), 0x05, 0, 0, 0, 1];
        byte[] signature = key.SignData([.. authenticatorData, .. SHA256.HashData(clientData)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        string id = Base64Url.EncodeToString([1, 2, 3]);
        return await SubmitAsync("/Account/Login", "login", new()
        {
            ["Input.Passkey.CredentialJson"] = JsonSerializer.Serialize(new
            {
                id, rawId = id, type = "public-key", clientExtensionResults = new { },
                response = new
                {
                    authenticatorData = Base64Url.EncodeToString(authenticatorData),
                    clientDataJSON = Base64Url.EncodeToString(clientData),
                    signature = Base64Url.EncodeToString(signature),
                    userHandle = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(_userId.ToString())),
                },
            }),
        });
    }

    private static Task<HttpResponseMessage> ResendAsync(HttpClient client, string email) =>
        RefusedAccountChangeTests.SubmitAsync(client, Resend, "resend-email-confirmation", new() { ["Input.Email"] = email, ["Input.CorrectsAddress"] = "true" });

    private Task<HttpResponseMessage> SubmitAsync(string page, string handler, Dictionary<string, string> fields) =>
        RefusedAccountChangeTests.SubmitAsync(_client, page, handler, fields);
}
