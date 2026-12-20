using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary><see cref="UserMenu"/>, layout chrome that outlives every in-app move. Tier: RazorComponents (bUnit).</summary>
public class UserMenuTests : BunitContext
{
    public UserMenuTests() => this.AddAuthorization(); // signed out

    [Fact]
    public void TheLogInLinkReturnsToThePageMovedTo()
    {
        NavigationManager nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/news");
        IRenderedComponent<UserMenu> cut = Render<UserMenu>();

        nav.NavigateTo("/discover");

        cut.Find("a").GetAttribute("href").Should().Be("/Account/Login?ReturnUrl=%2Fdiscover");
    }
}
