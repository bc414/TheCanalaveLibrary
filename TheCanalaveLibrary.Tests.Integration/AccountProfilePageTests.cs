using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>The account profile page saves without a phone number, and still refuses one that is not a number.</summary>
[Collection("Postgres")]
public sealed class AccountProfilePageTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Theory]
    [InlineData(null, "", null)]
    [InlineData("555-0100", "", null)]
    [InlineData("555-0100", "  ", null)]
    [InlineData("555-0100", "555-0199", "555-0199")]
    public async Task ASavedProfile_StoresTheNumberSent_OrNone(string? stored, string sent, string? kept)
    {
        int userId = await SeedMemberAsync(stored);

        using HttpResponseMessage response = await SaveProfileAsync(sent);

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        (await StoredNumberAsync(userId)).Should().Be(kept);
    }

    [Fact]
    public async Task ANumberThatIsNotOne_IsRefusedByName_AndTheStoredOneKept()
    {
        int userId = await SeedMemberAsync("555-0100");

        using HttpResponseMessage response = await SaveProfileAsync("call me");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain("The Phone number field is not a valid phone number.");
        (await StoredNumberAsync(userId)).Should().Be("555-0100");
    }

    private async Task<int> SeedMemberAsync(string? phoneNumber)
    {
        int userId = await SeedUserAsync("profile-saver");
        using IServiceScope scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.Where(u => u.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.PhoneNumber, phoneNumber));
        SetActiveUser(userId);
        return userId;
    }

    private async Task<HttpResponseMessage> SaveProfileAsync(string phoneNumber)
    {
        using HttpClient client = Factory.CreateClient(new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false });
        string form = await client.GetStringAsync("/Account/Manage");
        return await client.PostAsync("/Account/Manage", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "profile",
            ["__RequestVerificationToken"] =
                Regex.Match(form, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value,
            ["Input.PhoneNumber"] = phoneNumber,
        }));
    }

    private async Task<string?> StoredNumberAsync(int userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users
            .Where(u => u.Id == userId).Select(u => u.PhoneNumber).SingleAsync();
    }
}
