using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// What signs a member in, or is needed to, is changed by their session on the account pages alone: only there, and for
/// the passkey options those pages ask for, is a session checked at every request (the session cookie's events in
/// Program.cs), and one that a new password has ended could take the account over anywhere else. The scan sees .NET 10's
/// Identity calls that make such a change, and a write of the columns and tables behind them. That the account pages
/// refuse is <c>EndedSessionTests</c>' (Integration). Tier: Unit.
/// </summary>
public class AccountChangePlaceTests
{
    [Fact]
    public void ASessionChangesItsAccount_OnTheAccountPagesAlone() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.Server", "*.cs")
            .Concat(UncaughtRefusalTests.Sources("TheCanalaveLibrary.Server", "*.razor"))
            .Where(f => ChangesAnAccount(f.Text) && !f.Text.StartsWith("@page \"/Account/Manage"))
            .Select(f => f.Name)
            .Should().BeEquivalentTo(
                "ConfirmEmailChange.razor", "ResetPassword.razor", // by an emailed link, which a new password ends
                "Register.razor", "ExternalLoginRegistrationService.cs", // an account being made
                "CanalaveUserStore.cs", "UserDeletionService.cs", // what the pages' own calls come to
                "DevDiagnosticsEndpoints.cs"); // Development only

    [Theory]
    [InlineData("await users.AddLoginAsync(user, info);", true)]
    [InlineData("await UserManager.DeleteAsync(user);", true)]
    [InlineData("await store.SetAuthenticatorKeyAsync(user, key, none);", true)]
    [InlineData("user.TwoFactorEnabled = true;", true)]
    [InlineData("await stored.ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordHash, hash));", true)]
    [InlineData("writeDb.UserLogins.Add(new());", true)]
    [InlineData("await users.GetLoginsAsync(user);", false)]
    [InlineData("Input.Email = account.Email;", false)]
    public void TheScanSeesAChange(string source, bool seen) => ChangesAnAccount(source).Should().Be(seen);

    internal static bool ChangesAnAccount(string source)
    {
        const string columns = "(?:UserName|Email|PhoneNumber|PasswordHash|TwoFactorEnabled)";
        return Regex.IsMatch(source,
            @"\.(?:(?:Set|Change)(?:UserName|Email|PhoneNumber|TwoFactorEnabled)|GenerateChangeEmailToken|(?:Add|Change|Remove|Reset)Password"
            + @"|(?:Add|Remove)Login|AddOrUpdatePasskey|RemovePasskey|(?:Set|Reset)AuthenticatorKey|GenerateNewTwoFactorRecoveryCodes|DeleteUser)Async\("
            + @"|\b(?:[uU]serManager|users)\.DeleteAsync\("
            + $@"|(?<!Input)\.{columns} = |SetProperty\(\w+ => \w+\.{columns}\b"
            + @"|\b(?:Users|UserLogins|UserTokens|UserPasskeys)\.(?:Add|Remove)");
    }
}
