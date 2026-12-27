using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A passkey and an outside login go off the account only by the button inside the question that the page asks first
/// (<c>ConfirmSubmit</c>). Its page has no circuit, so the question is in the page from the start and the browser opens it,
/// which no test here sees; a submit left outside it would send the removal at one press, as both did until 2026-12-27.
/// Tier: Integration.
/// </summary>
[Collection("Postgres")]
public sealed class WayToSignInRemovalTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Theory]
    [InlineData("Passkeys", "rename", "\"Laptop\" will be deleted, and can no longer be used to sign in here.")]
    [InlineData("ExternalLogins", null, "You can no longer sign in here with Outside, unless you add it again.")]
    public async Task OnlyTheButtonInTheQuestion_SendsTheRemoval(string page, string? besideIt, string said)
    {
        int userId = await SeedUserAsync("signingin");
        using IServiceScope scope = Factory.Services.CreateScope();
        UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        User user = (await users.FindByIdAsync(userId.ToString()))!;
        foreach (string key in new[] { "one-key", "another-key" }) // of one provider, whose rows must not open each other's question
            (await users.AddLoginAsync(user, new("Outside", key, "Outside"))).Succeeded.Should().BeTrue();
        (await users.AddOrUpdatePasskeyAsync(user,
                new UserPasskeyInfo([1, 2, 3], [1], DateTimeOffset.UtcNow, 0, null, true, false, false, [2], [3]) { Name = "Laptop" }))
            .Succeeded.Should().BeTrue();
        SetActiveUser(userId);
        using HttpClient client = RefusedAccountChangeTests.ClientOfItsOwnAddress(Factory);
        string address = "/Account/Manage/" + page;

        string[] forms = [.. Regex.Matches(WebUtility.HtmlDecode(await client.GetStringAsync(address)), "(?s)<form.*?</form>")
            .Select(f => f.Value).Where(f => f.Contains(" popover "))];
        forms.Select(IdOfTheQuestion).Should().HaveCount(page == "Passkeys" ? 1 : 2).And.OnlyHaveUniqueItems();
        string form = forms[^1];
        string[] parts = form.Split("<div popover ");
        string question = parts[1];
        question.Should().Contain(said);
        parts[0].Should().Contain($"popovertarget=\"{IdOfTheQuestion(form)}\"");
        Submits(parts[0]).Should().Equal(besideIt is null ? [] : [("Action", besideIt)]);

        Dictionary<string, string> fields = Regex.Matches(form, "<input type=\"hidden\" name=\"([^\"]+)\" value=\"([^\"]+)\"")
            .ToDictionary(i => i.Groups[1].Value, i => i.Groups[2].Value);
        (string name, string value) = Submits(question).Should().ContainSingle().Subject;
        if (name is not "") fields[name] = value;
        using HttpResponseMessage response = await client.PostAsync(address, new FormUrlEncodedContent(fields));

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        (await users.GetPasskeysAsync(user)).Should().HaveCount(page == "Passkeys" ? 0 : 1);
        (await users.GetLoginsAsync(user)).Should().HaveCount(page == "Passkeys" ? 2 : 1)
            .And.NotContain(l => l.ProviderKey == fields.GetValueOrDefault("ProviderKey"));
    }

    private static string IdOfTheQuestion(string form) => Regex.Match(form, "<div popover [^>]*id=\"([^\"]+)\"").Groups[1].Value;

    private static (string Name, string Value)[] Submits(string markup) =>
        [.. Regex.Matches(markup, "<button type=\"submit\"(?: name=\"([^\"]*)\" value=\"([^\"]*)\")?").Select(b => (b.Groups[1].Value, b.Groups[2].Value))];
}
