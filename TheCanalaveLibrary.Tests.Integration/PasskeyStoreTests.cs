using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A passkey whose authenticator reported no transports reads back through the app's own
/// UserManager: EF Core 10.0.16 throws reading a null list from the passkey's JSON column, so the
/// store saves it empty (<c>CanalaveUserStore</c>).
/// </summary>
[Collection("Postgres")]
public class PasskeyStoreTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Fact]
    public async Task APasskeyWithNoTransports_ListsAndFindsBack()
    {
        int userId = await SeedUserAsync("passkeyowner");
        byte[] credentialId = [1, 2, 3];
        using IServiceScope scope = Factory.Services.CreateScope();
        UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        User user = (await users.FindByIdAsync(userId.ToString()))!;

        (await users.AddOrUpdatePasskeyAsync(user,
                new UserPasskeyInfo(credentialId, [1], DateTimeOffset.UtcNow, 0, null, true, false, false, [2], [3]) { Name = "Laptop" }))
            .Succeeded.Should().BeTrue();

        (await users.GetPasskeysAsync(user)).Should().ContainSingle()
            .Which.Name.Should().Be("Laptop");
        (await users.FindByPasskeyIdAsync(credentialId))!.Id.Should().Be(userId);
    }
}
