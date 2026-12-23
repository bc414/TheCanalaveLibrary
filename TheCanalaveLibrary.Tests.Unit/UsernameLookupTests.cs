using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// The account pages ask for an email, and no username is one, so an Identity call that takes a username finds no
/// account for what was typed. The password sign-in made that mistake, then the passkey sign-in (2026-12-22). The scan
/// lists what each such call is given; a call joins the list only when that is a username. Tier: Unit.
/// </summary>
public class UsernameLookupTests
{
    [Fact]
    public void ACallThatTakesAUsername_IsGivenOne() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.Server", "*.cs")
            .Concat(UncaughtRefusalTests.Sources("TheCanalaveLibrary.Server", "*.razor"))
            .SelectMany(f => GivenAsUsername(f.Text).Select(given => $"{f.Name}: {given}"))
            .Should().BeEquivalentTo(
            [
                "DevDiagnosticsEndpoints.cs: username", // the seeded name in the dev sign-in's address
                "DevDiagnosticsEndpoints.cs: \"TestUser\"",
                "Login.razor: account?.UserName ?? Input.Email", // an unknown email matches no username
            ]);

    [Theory]
    [InlineData("var user = await userManager.FindByNameAsync(email);", "email")]
    [InlineData("result = await SignInManager.PasswordSignInAsync(\n    Input.Email, Input.Password, false, true);", "Input.Email")]
    public void TheScanSeesAnEmailGivenAsAUsername(string source, string given) =>
        GivenAsUsername(source).Should().Equal(given);

    /// <summary>What a source gives each call that takes a username.</summary>
    private static IEnumerable<string> GivenAsUsername(string source) =>
        Regex.Matches(source, @"\.(?:FindByNameAsync|PasswordSignInAsync)\(\s*([^,)]+)").Select(call => call.Groups[1].Value);
}
