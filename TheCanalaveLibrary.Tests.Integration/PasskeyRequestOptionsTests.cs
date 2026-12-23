using System.Buffers.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// The login page's passkey sign-in names the passkeys of the account whose email was typed, without which a
/// passkey the device cannot list by itself is never asked for. A host of its own: the shared one's account
/// posts already near the edge limit (<see cref="HttpRateLimitTests"/>).
/// </summary>
[Collection("Postgres")]
public sealed class PasskeyRequestOptionsTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Fact]
    public async Task TheTypedEmail_NamesItsAccountsPasskeys_AndAnUnknownOneNamesNone()
    {
        const string email = "passkey+owner@test.invalid";
        byte[] credentialId = [1, 2, 3];
        int userId = await SeedUserAsync("passkeyowner");
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            User user = (await users.FindByIdAsync(userId.ToString()))!;
            (await users.SetEmailAsync(user, email)).Succeeded.Should().BeTrue();
            (await users.AddOrUpdatePasskeyAsync(user,
                    new UserPasskeyInfo(credentialId, [1], DateTimeOffset.UtcNow, 0, null, true, false, false, [2], [3])))
                .Succeeded.Should().BeTrue();
        }
        using TestAppFactory factory = new(ConnectionString);
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("RequestVerificationToken",
            Regex.Match(await client.GetStringAsync("/Account/Login"), "request-token-value=\"([^\"]+)\"").Groups[1].Value);

        (await AskedForAsync(email)).Should().Equal(Base64Url.EncodeToString(credentialId));
        (await AskedForAsync("nobody@test.invalid")).Should().BeEmpty();
        (await AskedForAsync("")).Should().BeEmpty();

        async Task<string?[]> AskedForAsync(string typed)
        {
            using HttpResponseMessage response = await client.PostAsync("/Account/PasskeyRequestOptions",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["email"] = typed }));
            response.EnsureSuccessStatusCode();
            using JsonDocument options = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return [.. options.RootElement.GetProperty("allowCredentials").EnumerateArray()
                .Select(credential => credential.GetProperty("id").GetString())];
        }
    }
}
