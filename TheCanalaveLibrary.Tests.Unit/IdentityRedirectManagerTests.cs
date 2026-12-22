using FluentAssertions;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// Where the account pages' redirect goes for the return address a request carries: a page of the site is
/// followed, and any address that leads to another site, or to none, goes home. Before, an absolute one
/// threw after the sign-in had finished and <c>//host</c> sent the member to that host. Tier: Unit.
/// </summary>
public class IdentityRedirectManagerTests
{
    private const string Home = "https://site.test/";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://evil.test")]
    [InlineData("//evil.test")]
    [InlineData("///evil.test")]
    [InlineData("\\\\evil.test")]
    [InlineData("\t//evil.test")]
    [InlineData("https://site.test.evil.test/")]
    [InlineData("https://site.test@evil.test/")]
    [InlineData("http://site.test/")]
    [InlineData("https://site.test:444/")]
    [InlineData("https://[bad")]
    [InlineData("javascript:alert(1)")]
    // The framework's own parse throws for these.
    [InlineData("\\\\\u202E")]
    [InlineData("file://\u200E")]
    public void AnAddressOutsideTheSite_GoesHome(string? address) => Follow(address).Should().Be(Home);

    [Theory]
    [InlineData("Account/Login", "Account/Login")]
    [InlineData("/story/1?x=1&y=2#comments", "story/1?x=1&y=2#comments")]
    [InlineData("/caf%C3%A9", "caf%C3%A9")]
    [InlineData("/caf\u00e9", "caf%C3%A9")]
    [InlineData("/a\r\nb", "a%0D%0Ab")]
    [InlineData("https://site.test/settings", "settings")]
    // Odd, and still this site: the host stays the site's own.
    [InlineData("/\\evil.test", "/evil.test")]
    [InlineData("https://site.test///evil.test", "//evil.test")]
    public void AnAddressInsideTheSite_IsFollowed(string address, string path) => Follow(address).Should().Be(Home + path);

    private static string Follow(string? address)
    {
        RecordingNavigationManager navigation = new();
        new IdentityRedirectManager(navigation).RedirectTo(address);
        return navigation.Target!;
    }

    private sealed class RecordingNavigationManager : NavigationManager
    {
        public string? Target { get; private set; }

        public RecordingNavigationManager() => Initialize(Home, Home + "Account/Login");

        // As the server's own manager does: the redirect goes to the resolved address.
        protected override void NavigateToCore(string uri, NavigationOptions options) => Target = ToAbsoluteUri(uri).AbsoluteUri;
    }
}
