using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// Every account page that gives an account a new security stamp renews the session it is done in. Without that the
/// stamp check signs the member out within 30 minutes, in the middle of whatever they are writing. The password and
/// profile pages did it while turning two-factor sign-in on or off and the emailed password reset did not. The scan
/// sees a change with no renewal after it in the same method, by the calls of <c>UserManager</c> that change the stamp
/// in .NET 10. Whether that renews the right session is <c>SessionRenewalTests</c>' (Integration). Tier: Unit.
///
/// <para>A renewal by <c>RefreshSignInAsync</c> counts as none: its failure goes on to the site's error page, so a member
/// took the new password that was stored for refused (2026-12-27).</para>
/// </summary>
public class UnrenewedSessionTests
{
    [Fact]
    public void EveryPageThatChangesTheStamp_RenewsTheSession_ByTheCallThatDoesNotFail() =>
        string.Join(", ", UncaughtRefusalTests.Sources("TheCanalaveLibrary.Server", "*.razor")
                .SelectMany(f => Unrenewed(f.Text).Select(change => $"{f.Name}: {change}")))
            .Should().BeEmpty();

    [Theory]
    [InlineData("await Users.ChangePasswordAsync(user, a, b);", true)]
    [InlineData("user.SecurityStamp = a;", true)]
    [InlineData("await SignIn.TryRefreshSignInAsync(user); await Users.SetPhoneNumberAsync(user, a);", true)]
    [InlineData("await Users.SetPhoneNumberAsync(user, a); await SignIn.TryRefreshSignInAsync(user);", false)]
    [InlineData("await Users.SetPhoneNumberAsync(user, a); await SignIn.RefreshSignInAsync(user);", true)]
    [InlineData("await Users.AddOrUpdatePasskeyAsync(user, a);", false)]
    [InlineData("await UserStore.SetUserNameAsync(user, a, none);", false)]
    public void TheScanSeesAChangeWithoutARenewalAfterIt(string body, bool found) =>
        Unrenewed($$"""
            @code {
                private async Task ChangeAsync()
                {
                    {{body}}
                }

                private async Task OtherAsync()
                {
                    await SignIn.TryRefreshSignInAsync(user);
                }
            }
            """).Any().Should().Be(found);

    private static IEnumerable<string> Unrenewed(string source) =>
        UncaughtRefusalTests.Component("@inject INothing Nothing\n" + source).Methods
            .SelectMany(method => Regex.Matches(method.Body,
                @"(?s)(?:\w+(?<!Store)\.(?:(?:Set|Change)(?:UserName|Email|PhoneNumber)|(?:Add|Change|Remove|Reset)Password|RemoveLogin"
                + @"|SetTwoFactorEnabled|ResetAuthenticatorKey|UpdateSecurityStamp)Async\(|\bSecurityStamp = )(?!.*\.TryRefreshSignInAsync\()"))
            .Select(change => change.Value);
}
