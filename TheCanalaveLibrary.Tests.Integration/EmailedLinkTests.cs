using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// The links the site mails for an account, which a mail program can cut short or alter. A confirmation
/// link's own page then says it failed, as it does for a wrong or expired one; a reset link is called invalid.
/// </summary>
[Collection("Postgres")]
public sealed class EmailedLinkTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Theory]
    [InlineData("userId={0}&code=abcde")] // no base64url text is five long
    [InlineData("userId={0}&code=ab*d")]
    [InlineData("userId={0}x&code=YWJj")]
    [InlineData("userId=99999999999&code=YWJj")]
    [InlineData("userId=2000000000&code=YWJj")]
    public async Task AnAlteredConfirmationLink_SaysItFailed(string link)
    {
        link = string.Format(link, await SeedUserAsync("linked"));
        using HttpClient client = Factory.CreateClient();

        (await client.GetStringAsync($"/Account/ConfirmEmail?{link}"))
            .Should().Contain("Error confirming your email.");
        (await client.GetStringAsync($"/Account/ConfirmEmailChange?{link}&email=changed@test.invalid"))
            .Should().Contain("Error changing email.");
    }

    [Theory]
    [InlineData("")]
    [InlineData("userId=1")]
    [InlineData("userId=1&email=changed@test.invalid")]
    public async Task AConfirmationLinkCutBeforeItsCode_SaysItFailed(string link)
    {
        using HttpClient client = Factory.CreateClient();

        (await client.GetStringAsync($"/Account/ConfirmEmail?{link}")).Should().Contain("Error confirming your email.");
        (await client.GetStringAsync($"/Account/ConfirmEmailChange?{link}")).Should().Contain("Error changing email.");
    }

    [Theory]
    [InlineData("abcde")]
    [InlineData("ab*d")]
    [InlineData("")]
    public async Task AnAlteredResetLink_SaysItIsInvalid(string code)
    {
        using HttpClient client = Factory.CreateClient();

        (await client.GetStringAsync($"/Account/ResetPassword?code={code}"))
            .Should().Contain("The password reset link is invalid.");
    }

    [Fact]
    public async Task AWholeConfirmationLink_ConfirmsTheAddress()
    {
        int userId = await SeedUserAsync("confirming");
        string code;
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            User user = (await users.FindByIdAsync(userId.ToString()))!;
            user.EmailConfirmed = false;
            (await users.UpdateAsync(user)).Succeeded.Should().BeTrue();
            code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(await users.GenerateEmailConfirmationTokenAsync(user)));
        }
        using HttpClient client = Factory.CreateClient();

        string html = await client.GetStringAsync($"/Account/ConfirmEmail?userId={userId}&code={code}");

        html.Should().Contain("Thank you for confirming your email.").And.Contain("Sign in to get started");
        using IServiceScope check = Factory.Services.CreateScope();
        UserManager<User> stored = check.ServiceProvider.GetRequiredService<UserManager<User>>();
        (await stored.FindByIdAsync(userId.ToString()))!.EmailConfirmed.Should().BeTrue();
    }
}
