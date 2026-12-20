using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="SignInRequired"/> as the router's not-authorized view, which the router keeps across an in-app
/// move from one denied page to another. Tier: RazorComponents (bUnit).
/// </summary>
public class SignInRequiredTests : BunitContext
{
    public SignInRequiredTests() => this.AddAuthorization(); // signed out

    [Fact]
    public void AMoveToAnotherDeniedPageShowsThatPagesCopyAndReturnUrl()
    {
        NavigationManager nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/settings");
        IRenderedComponent<SignInRequired> cut = Render<SignInRequired>();

        nav.NavigateTo("/mod/reports");

        cut.Find("h1").TextContent.Trim().Should().Be("Moderation tools");
        cut.Markup.Should().Contain("Sign in with a moderator account to continue.");
        cut.Find("a[href^='/Account/Login']").GetAttribute("href").Should().Be("/Account/Login?ReturnUrl=%2Fmod%2Freports");
    }
}
