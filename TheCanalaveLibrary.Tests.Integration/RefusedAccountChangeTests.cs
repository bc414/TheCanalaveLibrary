using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A change to an account that was not stored is never shown as made. Identity's managers return their refusal
/// instead of throwing it: here the one that a change to the same account causes when it lands between the
/// request's read and its save. That a page takes the answer at all is <c>DroppedIdentityAnswerTests</c>' (Unit).
/// </summary>
[Collection("Postgres")]
public sealed class RefusedAccountChangeTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private const string TwoFactorPage = "https://localhost/Account/Manage/TwoFactorAuthentication";
    private const string SetupPage = "/Account/Manage/EnableAuthenticator";
    private const string CodesNotSeen = "if you have not seen and saved them, make new ones";

    private HttpClient _client = null!;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _client = ClientOfItsOwnAddress(Factory);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AKeyReset_TurnsTwoFactorOffWithIt_OrChangesNeither(bool refused)
    {
        int userId = await SeedMemberAsync(twoFactor: true);
        Account before = await StoredAsync(userId);

        using HttpResponseMessage response = await SendAsync(userId, refused,
            () => SubmitAsync("/Account/Manage/ResetAuthenticator", "reset-authenticator"));

        Account after = await StoredAsync(userId);
        if (refused)
        {
            after.Should().Be(before);
            await ShouldSayNotStoredAsync(response);
        }
        else
        {
            after.TwoFactor.Should().BeFalse();
            after.Key.Should().NotBe(before.Key);
            (await FollowAsync(response, "https://localhost" + SetupPage)).Should().Contain("Your authenticator app key has been reset")
                .And.Contain(after.Key, "the page shows the stored key");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TurningTwoFactorOff_IsStored_OrSaysThatItWasNot(bool refused)
    {
        int userId = await SeedMemberAsync(twoFactor: true);

        using HttpResponseMessage response = await SendAsync(userId, refused, () => SubmitAsync("/Account/Manage/Disable2fa", "disable-2fa"));

        (await StoredAsync(userId)).TwoFactor.Should().Be(refused);
        if (refused) await ShouldSayNotStoredAsync(response);
        else (await FollowAsync(response, TwoFactorPage)).Should().Contain("2fa has been disabled.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASetUp_TurnsTwoFactorOnWithItsCodes_OrChangesNothing(bool refused)
    {
        int userId = await SeedMemberAsync();
        Account before = await StoredAsync(userId);

        using HttpResponseMessage response = await SendAsync(userId, refused, () => VerifyAsync(userId));

        Account after = await StoredAsync(userId);
        if (refused)
        {
            after.Should().Be(before);
            await ShouldSayNotStoredAsync(response);
        }
        else
        {
            after.Should().Be(before with { TwoFactor = true, Codes = 10, Stamp = after.Stamp });
            after.Stamp.Should().NotBe(before.Stamp, "it ends the account's other sessions");
            Regex.Count(await response.Content.ReadAsStringAsync(), "class=\"recovery-code ").Should().Be(10);
        }
    }

    [Fact]
    public async Task ASecondPressOfVerify_IsNotToldThatTheFirstWasNotStored()
    {
        int userId = await SeedMemberAsync();

        using HttpResponseMessage response = await SendAsync(userId, refused: true, () => VerifyAsync(userId),
            otherChange: "two_factor_enabled = true");

        (await FollowAsync(response, TwoFactorPage)).Should().Contain("Your authenticator app has been verified").And.NotContain("not stored")
            .And.Contain(CodesNotSeen);
    }

    [Fact]
    public async Task APressOfVerifyAfterTheOneThatMadeTheCodes_TellsOfThem()
    {
        int userId = await SeedMemberAsync();
        (await VerifyAsync(userId)).Dispose();

        using HttpResponseMessage response = await VerifyAsync(userId);

        (await FollowAsync(response, TwoFactorPage)).Should().Contain("Your authenticator app has been verified").And.Contain(CodesNotSeen);
    }

    [Fact]
    public async Task ASetUpWhoseCodesAreRefused_LeavesTwoFactorOff()
    {
        int userId = await SeedMemberAsync();
        HttpResponseMessage? response = null;

        await WhileUncommittedAsync($"INSERT INTO \"AspNetUserTokens\" VALUES ({userId}, '[AspNetUserStore]', 'RecoveryCodes', 'other')",
            async () => response = await VerifyAsync(userId));

        using (response)
        {
            (await StoredAsync(userId)).TwoFactor.Should().BeFalse("the member was shown no codes");
            await ShouldSayNotStoredAsync(response!);
        }
    }

    [Fact]
    public async Task TheSetupPage_NeverShowsAKeyThatIsNotStored()
    {
        int userId = await SeedUserAsync("setting-up");
        SetActiveUser(userId);

        using HttpResponseMessage response = await SendAsync(userId, refused: true, () => _client.GetAsync(SetupPage));

        (await StoredAsync(userId)).Key.Should().BeNull();
        await ShouldSayNotStoredAsync(response);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveryCodes_AreShownAsGenerated_OnlyWhenStored(bool refused)
    {
        int userId = await SeedMemberAsync(twoFactor: true);

        using HttpResponseMessage response = await SendAsync(userId, refused,
            () => SubmitAsync("/Account/Manage/GenerateRecoveryCodes", "generate-recovery-codes"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        string page = await response.Content.ReadAsStringAsync();
        (await StoredAsync(userId)).Codes.Should().Be(refused ? 0 : 10);
        Regex.Count(page, "class=\"recovery-code ").Should().Be(refused ? 0 : 10);
        page.Contains("You have generated new recovery codes.").Should().Be(!refused);
        page.Contains("were not stored").Should().Be(refused);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheMatureContentChoice_ReachesTheAccountAndTheSessionAlike(bool changedMeanwhile)
    {
        int userId = await SeedUserAsync("consenting");
        using IServiceScope scope = Factory.Services.CreateScope();
        UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        User readBefore = (await users.FindByIdAsync(userId.ToString()))!;
        using HttpResponseMessage signedIn = await SubmitAsync("/Account/Login", "login",
            new() { ["Input.Email"] = readBefore.Email!, ["Input.Password"] = "Password123!" });
        signedIn.StatusCode.Should().Be(HttpStatusCode.Redirect);
        SetActiveUser(userId);

        using HttpResponseMessage response = await SendAsync(userId, changedMeanwhile, () => SubmitAsync("/Account/Manage", null,
            new() { ["enable"] = "true", ["returnUrl"] = "/" }, sendTo: "/content-gate/mature"));

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        (await users.UpdateAsync(readBefore)).Succeeded.Should().Be(!changedMeanwhile, "the choice alone refuses no other change");
        (await StoredAsync(userId)).Mature.Should().BeTrue();
        CookieAuthenticationOptions cookie = Factory.Services
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        string issued = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(cookie.Cookie.Name + "=", StringComparison.Ordinal));
        AuthenticationTicket session = cookie.TicketDataFormat.Unprotect(issued.Split('=', 2)[1].Split(';')[0])!;
        session.Principal.FindFirst(ActiveUserClaimTypes.ShowMatureContent)!.Value.Should().Be("True");
    }

    private sealed record Account(bool TwoFactor, string? Key, int Codes, bool Mature, string? Stamp);

    private async Task<Account> StoredAsync(int userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        User user = (await users.FindByIdAsync(userId.ToString()))!;
        string? key = await users.GetAuthenticatorKeyAsync(user);
        // As the setup page prints it.
        return new(user.TwoFactorEnabled, key is null ? null : string.Join(' ', key.ToLowerInvariant().Chunk(4).Select(c => new string(c))),
            await users.CountRecoveryCodesAsync(user), user.ShowMatureContent, user.SecurityStamp);
    }

    private async Task<int> SeedMemberAsync(bool twoFactor = false)
    {
        int userId = await SeedUserAsync("member");
        using IServiceScope scope = Factory.Services.CreateScope();
        UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        User user = (await users.FindByIdAsync(userId.ToString()))!;
        user.TwoFactorEnabled = twoFactor;
        (await users.ResetAuthenticatorKeyAsync(user)).Succeeded.Should().BeTrue();
        SetActiveUser(userId);
        return userId;
    }

    /// <summary>The answer to a request that, when <paramref name="refused"/>, saves only once another change to the
    /// account it has read is committed.</summary>
    private async Task<HttpResponseMessage> SendAsync(
        int userId, bool refused, Func<Task<HttpResponseMessage>> request, string otherChange = "phone_number = '1'")
    {
        if (!refused) return await request();

        await using NpgsqlConnection other = new(ConnectionString);
        await other.OpenAsync();
        await using NpgsqlTransaction change = await other.BeginTransactionAsync();
        await using (NpgsqlCommand update = new(
            $"UPDATE \"AspNetUsers\" SET concurrency_stamp = 'changed', {otherChange} WHERE id = {userId}", other, change))
            await update.ExecuteNonQueryAsync();

        Task<HttpResponseMessage> running = request();
        (await WaitUntilAsync(AnyLockWaitAsync)).Should().BeTrue("the request reached the account the other change holds");
        await change.CommitAsync();
        return await running;
    }

    /// <summary>A browser that posts from an address of its own: the shared host's one is near the edge limit on
    /// account posts (HttpRateLimitTests).</summary>
    internal static HttpClient ClientOfItsOwnAddress(WebApplicationFactory<Program> factory, CookieContainerHandler? cookies = null)
    {
        IPAddress address = new(Guid.NewGuid().ToByteArray());
        cookies ??= new();
        cookies.InnerHandler = factory.Server.CreateHandler(http => http.Connection.RemoteIpAddress = address);
        return new(cookies) { BaseAddress = new("https://localhost") };
    }

    private Task<HttpResponseMessage> SubmitAsync(string page, string? handler, Dictionary<string, string>? fields = null, string? sendTo = null) =>
        SubmitAsync(_client, page, handler, fields, sendTo);

    /// <summary>Opens <paramref name="page"/> and sends its form <paramref name="handler"/> with these fields.</summary>
    internal static async Task<HttpResponseMessage> SubmitAsync(
        HttpClient client, string page, string? handler, Dictionary<string, string>? fields = null, string? sendTo = null)
    {
        string form = await client.GetStringAsync(page);
        fields ??= [];
        if (handler is not null) fields["_handler"] = handler;
        fields["__RequestVerificationToken"] =
            Regex.Match(form, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        return await client.PostAsync(sendTo ?? page, new FormUrlEncodedContent(fields));
    }

    private async Task<HttpResponseMessage> VerifyAsync(int userId) =>
        await SubmitAsync(SetupPage, "send-code", new() { ["Input.Code"] = AppCode((await StoredAsync(userId)).Key!) });

    private async Task<string> FollowAsync(HttpResponseMessage response, string expected)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.AbsoluteUri.Should().Be(expected);
        return await _client.GetStringAsync(response.Headers.Location);
    }

    private async Task ShouldSayNotStoredAsync(HttpResponseMessage response) =>
        (await FollowAsync(response, TwoFactorPage)).Should().Contain("not stored").And.NotContain("has been reset");

    /// <summary>What an authenticator app shows now for a key (RFC 6238).</summary>
    internal static string AppCode(string key)
    {
        string bits = string.Concat(key.Replace(" ", "").Select(c => "abcdefghijklmnopqrstuvwxyz234567".IndexOf(c).ToString("b5")));
        byte[] secret = [.. bits.Chunk(8).Where(b => b.Length == 8).Select(b => Convert.ToByte(new string(b), 2))];
        byte[] step = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(step, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        byte[] hash = HMACSHA1.HashData(secret, step);
        return ((BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(hash[^1] & 0xf)) & 0x7fffffff) % 1_000_000).ToString("D6");
    }
}
