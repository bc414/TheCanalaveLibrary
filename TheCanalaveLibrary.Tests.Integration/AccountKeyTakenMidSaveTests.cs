using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Identity looks whether a username, an address, an outside sign-in or an authenticator key is stored, and saves after
/// it, so what another request stores between the two breaks a unique key (23505). The outside sign-in's page got a
/// catch of its own on 2026-12-22 while the registration, the email change, the account page's linking and the two-factor
/// pages still answered the error page. The user store answers it for them all, and every unique key of the
/// account tables is in one of two tables here: <see cref="Writes"/> drives the writes that can meet it, the other
/// request still uncommitted when they check, and <see cref="NotDriven"/> says why no case does. A new key fails the
/// inventory until it is placed.
/// Tier: Integration.
/// </summary>
[Collection("Postgres")]
public sealed class AccountKeyTakenMidSaveTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private const string TwoFactorPage = "/Account/Manage/TwoFactorAuthentication";

    private int _takerId;
    private int _memberId;
    private HttpClient _client = null!;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _takerId = await SeedUserAsync("taker");
        _memberId = await SeedUserAsync("member");
        _client = RefusedAccountChangeTests.ClientOfItsOwnAddress(Factory);
    }

    /// <summary>Keyed "the unique key · the write".</summary>
    private static readonly Dictionary<string, Func<AccountKeyTakenMidSaveTests, Task>> Writes = new()
    {
        ["UserNameIndex · Register"] = t => t.RegisterAsync("normalized_user_name = 'NEWCOMER'",
            "Error: Username 'Newcomer' is already taken."),
        ["EmailIndex · Register"] = t => t.RegisterAsync("normalized_email = 'NEWCOMER@TEST.INVALID'",
            "Error: Email 'newcomer@test.invalid' is already taken."),
        ["UserNameIndex · Register, pressed twice"] = t => t.RegisterAsync(
            "normalized_user_name = 'NEWCOMER', normalized_email = 'NEWCOMER@TEST.INVALID'",
            "Error: Username 'Newcomer' is already taken., Email 'newcomer@test.invalid' is already taken."),

        ["EmailIndex · ConfirmEmailChange"] = async t =>
        {
            User before = await t.MemberAsync();
            string code;
            using (IServiceScope scope = t.Factory.Services.CreateScope())
            {
                UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
                code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(await users.GenerateChangeEmailTokenAsync(
                    (await users.FindByIdAsync(t._memberId.ToString()))!, "wanted@test.invalid")));
            }

            using HttpResponseMessage response = await t.WhileTakenAsync(
                $"UPDATE \"AspNetUsers\" SET normalized_email = 'WANTED@TEST.INVALID' WHERE id = {t._takerId}",
                () => t._client.GetAsync($"/Account/ConfirmEmailChange?userId={t._memberId}&email=wanted@test.invalid&code={code}"));

            await SaysAsync(response, "Error changing email.");
            (await t.MemberAsync()).Email.Should().Be(before.Email);
        },

        ["pk_asp_net_user_logins · ExternalLogins"] = async t =>
        {
            t.SetActiveUser(t._memberId);
            using HttpClient linking = AccountUserNameTests.OutsideSignInClient(t.Factory, "outside@test.invalid", t._memberId);

            using HttpResponseMessage response = await t.WhileTakenAsync(
                $"INSERT INTO \"AspNetUserLogins\" (login_provider, provider_key, user_id) VALUES ('Outside', 'outside-key', {t._takerId})",
                () => linking.GetAsync("/Account/Manage/ExternalLogins?Action=LinkLoginCallback"));

            await PassesOnAsync(linking, response, "/Account/Manage/ExternalLogins", "Error: The external login was not added.");
        },

        ["pk_asp_net_user_tokens · EnableAuthenticator"] = async t =>
        {
            t.SetActiveUser(t._memberId);

            using HttpResponseMessage response = await t.WhileTakenAsync(t.StoresToken("AuthenticatorKey"),
                () => t._client.GetAsync("/Account/Manage/EnableAuthenticator"));

            await PassesOnAsync(t._client, response, TwoFactorPage, "Error: A key for your authenticator app was not stored");
        },
        ["pk_asp_net_user_tokens · GenerateRecoveryCodes"] = async t =>
        {
            t.SetActiveUser(t._memberId);
            await t.ExecuteAsync($"UPDATE \"AspNetUsers\" SET two_factor_enabled = true WHERE id = {t._memberId}");

            using HttpResponseMessage response = await t.WhileTakenAsync(t.StoresToken("RecoveryCodes"),
                () => RefusedAccountChangeTests.SubmitAsync(t._client, "/Account/Manage/GenerateRecoveryCodes", "generate-recovery-codes"));

            (await SaysAsync(response, "Error: These recovery codes were not stored")).Should().NotContain("class=\"recovery-code ");
        },

        // Not on its page: the browser's part of it needs a device.
        ["pk_asp_net_user_passkeys · AddOrUpdatePasskey"] = async t =>
        {
            using IServiceScope scope = t.Factory.Services.CreateScope();
            UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            User member = (await users.FindByIdAsync(t._memberId.ToString()))!;
            UserPasskeyInfo passkey = new([1, 2, 3], [1], DateTimeOffset.UtcNow, 0, null, true, false, false, [2], [3]);

            await t.WhileUncommittedAsync(
                $"INSERT INTO \"AspNetUserPasskeys\" (credential_id, user_id, data) VALUES ('\\x010203', {t._takerId}, '{{}}')",
                async () => (await users.AddOrUpdatePasskeyAsync(member, passkey)).Succeeded.Should().BeFalse());
        },
    };

    /// <summary>The unique keys no case drives, each with its reason.</summary>
    private static readonly Dictionary<string, string> NotDriven = new()
    {
        ["pk_asp_net_user_roles"] = "only the development seeder gives a role",
        ["ix_asp_net_users_verification_code"] = "a random code of the site's own, which no request chooses",
    };

    public static TheoryData<string> WriteNames => new(Writes.Keys);

    [Theory]
    [MemberData(nameof(WriteNames))]
    public Task AKeyTakenBetweenTheCheckAndTheSave_IsAnsweredAsOneTakenBefore(string name) => Writes[name](this);

    [Fact]
    public void EveryUniqueKeyOfTheAccountTables_IsPlaced()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IEntityType[] tables = [.. scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Model.GetEntityTypes()
            .Where(type => type.GetTableName()?.StartsWith("AspNetUser", StringComparison.Ordinal) == true && !type.IsMappedToJson())];

        // A number the database gives is taken by no one.
        IEnumerable<string?> keys = tables.SelectMany(type => type.GetKeys())
            .Where(key => key.Properties.All(property => property.ValueGenerated == ValueGenerated.Never)).Select(key => key.GetName())
            .Concat(tables.SelectMany(type => type.GetIndexes()).Where(index => index.IsUnique).Select(index => index.GetDatabaseName()));

        keys.Distinct().Should().BeEquivalentTo(Writes.Keys.Select(name => name.Split(" · ")[0]).Distinct().Concat(NotDriven.Keys));
    }

    private string StoresToken(string name) =>
        $"INSERT INTO \"AspNetUserTokens\" (user_id, login_provider, name, value) VALUES ({_memberId}, '[AspNetUserStore]', '{name}', 'theirs')";

    private async Task RegisterAsync(string taken, string told)
    {
        using HttpResponseMessage response = await WhileTakenAsync($"UPDATE \"AspNetUsers\" SET {taken} WHERE id = {_takerId}", SendAsync);
        using HttpResponseMessage sentAgain = await SendAsync();

        foreach (HttpResponseMessage answer in new[] { response, sentAgain })
            (await SaysAsync(answer, told)).Should().NotContain($"{told},", "it names only what is taken");
        (await CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM \"AspNetUsers\"")).Should().Be(2, "no account is stored");

        Task<HttpResponseMessage> SendAsync() => RefusedAccountChangeTests.SubmitAsync(_client, "/Account/Register", "register", new()
        {
            ["Input.UserName"] = "Newcomer", ["Input.Email"] = "newcomer@test.invalid",
            ["Input.Password"] = "Password123!", ["Input.ConfirmPassword"] = "Password123!",
        });
    }

    /// <summary>The answer to a request that checks while <paramref name="taking"/> is uncommitted, and saves once it is committed.</summary>
    private async Task<HttpResponseMessage> WhileTakenAsync(string taking, Func<Task<HttpResponseMessage>> request)
    {
        HttpResponseMessage? response = null;
        await WhileUncommittedAsync(taking, async () => response = await request());
        return response!;
    }

    private static async Task<string> SaysAsync(HttpResponseMessage response, string told)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        page.Should().Contain(told);
        return page;
    }

    private static async Task PassesOnAsync(HttpClient client, HttpResponseMessage response, string to, string told)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.AbsoluteUri.Should().Be("https://localhost" + to);
        using HttpResponseMessage next = await client.GetAsync(response.Headers.Location);
        await SaysAsync(next, told);
    }

    private async Task<User> MemberAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == _memberId);
    }
}
