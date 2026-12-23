using System.Net;
using FluentAssertions;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// The message an account page passes to the next one after a visit that began on another site, as the return from an
/// outside sign-in does. Its cookie was <c>SameSite=Strict</c>, which a browser does not send on such a visit
/// (2026-12-23); the client here sends every cookie, so what the browser goes by is asserted. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public sealed class PassedOnMessageTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Fact]
    public async Task AFailedOutsideSignIn_IsSaidOnTheSignInPage_InTheSitesOwnWords()
    {
        using HttpClient client = RefusedAccountChangeTests.ClientOfItsOwnAddress(Factory);

        string page = await FollowAsync(client, "/Account/ExternalLogin?RemoteError=chosen-by-a-stranger", "/Account/Login");

        page.Should().Contain("The external login failed.").And.NotContain("chosen-by-a-stranger");
    }

    [Theory]
    [InlineData(false, "The external login was added.")]
    [InlineData(true, "Error: The external login was not added.")]
    public async Task TheAccountPage_SaysWhetherTheOutsideAccountWasAdded(bool anotherHasIt, string told)
    {
        if (anotherHasIt)
        {
            int other = await SeedUserAsync("other");
            await ExecuteAsync(
                $"""INSERT INTO "AspNetUserLogins" (login_provider, provider_key, user_id) VALUES ('Outside', 'outside-key', {other})""");
        }
        int userId = await SeedUserAsync("linking");
        SetActiveUser(userId);
        using HttpClient client = AccountUserNameTests.OutsideSignInClient(Factory, "linking@test.invalid", linkingUserId: userId);

        string page = await FollowAsync(client, "/Account/Manage/ExternalLogins?Action=LinkLoginCallback", "/Account/Manage/ExternalLogins");

        page.Should().Contain(told);
    }

    private static async Task<string> FollowAsync(HttpClient client, string address, string expected)
    {
        using HttpResponseMessage response = await client.GetAsync(address);

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.AbsoluteUri.Should().Be("https://localhost" + expected);
        response.Headers.GetValues("Set-Cookie")
            .Single(cookie => cookie.StartsWith(IdentityRedirectManager.StatusCookieName + "=", StringComparison.Ordinal))
            .Should().Contain("samesite=lax");
        return await client.GetStringAsync(response.Headers.Location);
    }
}
