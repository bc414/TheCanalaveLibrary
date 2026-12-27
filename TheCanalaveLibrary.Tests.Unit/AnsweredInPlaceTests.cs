using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// An account page answers the change it makes with a redirect. Only such an answer is given again to a second press of
/// its button (<c>SentAgainMiddleware</c>); any other press is run again, against what the first has changed, and a new
/// password, a recovery code and a registration were refused so though they were stored. The scan sees a change that
/// <see cref="AccountChangePlaceTests"/> sees with no redirect after it in its method, not one followed by the redirect
/// of its refusal alone. What the second press is answered is <c>SentAgainTests</c>' (Integration). Tier: Unit.
/// </summary>
public class AnsweredInPlaceTests
{
    [Fact]
    public void AnAccountPage_AnswersAChangeWithARedirect() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.Server", "*.razor")
            .Where(f => f.Text.StartsWith("@page \"/Account") && AnswersInPlace(f.Text))
            .Select(f => f.Name)
            .Should().BeEquivalentTo(
                "GenerateRecoveryCodes.razor", // shows what it made, and makes and shows others at a second press
                "Email.razor", // changes nothing yet: it sends a link, and another at a second press
                "ConfirmEmailChange.razor"); // opened by an emailed link, not sent by a form

    [Theory]
    [InlineData("await Users.SetPhoneNumberAsync(user, a); message = b;", true)]
    [InlineData("Redirects.RedirectTo(a); await Users.SetPhoneNumberAsync(user, b);", true)]
    [InlineData("await Users.SetPhoneNumberAsync(user, a); Redirects.RedirectToWithStatus(b, c, d);", false)]
    [InlineData("await Users.GetPhoneNumberAsync(user); message = a;", false)]
    public void TheScanSeesAChangeWithoutARedirectAfterIt(string body, bool found) =>
        AnswersInPlace($$"""
            @code {
                private async Task ChangeAsync()
                {
                    {{body}}
                }

                private void Leave()
                {
                    Redirects.RedirectTo(a);
                }
            }
            """).Should().Be(found);

    private static bool AnswersInPlace(string source) =>
        UncaughtRefusalTests.Component("@inject INothing Nothing\n" + source).Methods
            .Any(method => AccountChangePlaceTests.ChangesAnAccount(method.Body[(method.Body.LastIndexOf(".RedirectTo", StringComparison.Ordinal) + 1)..]));
}
