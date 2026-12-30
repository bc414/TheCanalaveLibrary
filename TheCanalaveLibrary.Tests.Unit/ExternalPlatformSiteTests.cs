using FluentAssertions;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Unit;

public class ExternalPlatformSiteTests
{
    [Theory]
    [InlineData("https://archiveofourown.org/users/a", true)]
    [InlineData("http://www.ArchiveOfOurOwn.org/users/a", true)]
    [InlineData("https://example.com/users/a", false)]
    [InlineData("https://notarchiveofourown.org/users/a", false)]
    [InlineData("https://archiveofourown.org.example.com/users/a", false)]
    [InlineData("https://archiveofourown.org@example.com/users/a", false)]
    [InlineData("https://example.com/https://archiveofourown.org", false)]
    [InlineData("https://example.com?.archiveofourown.org", false)]
    // A browser opens the platform's site for these three.
    [InlineData("https://archiveofourown.org\u200B/users/a", true)]
    [InlineData("https://archiveo\u00ADfourown.org/users/a", true)]
    [InlineData("https://www\uFF0Earchiveofourown\u3002org/users/a", true)]
    // And none for these: another site's look-alike letter, and a name the framework refuses to give.
    [InlineData("https://\u0430rchiveofourown.org/users/a", false)]
    [InlineData("https://example.com\uFF0F.archiveofourown.org/users/a", false)]
    public void AnAddress_IsOnTheSiteByItsHostAlone(string address, bool onSite) =>
        ExternalPlatformSite.Contains("archiveofourown.org", new Uri(address)).Should().Be(onSite);

    [Theory]
    [InlineData("https://example.com/works/123?a=b", "example.com")]
    [InlineData("http://Someone.Example.com:8080/works", "someone.example.com")]
    [InlineData("https://archiveofourown.org@example.com/works/123", "example.com")]
    // A look-alike letter is not shown as the site it copies.
    [InlineData("https://\u0430rchiveofourown.org/works/123", "xn--rchiveofourown-utl.org")]
    // The framework refuses to give this one's name.
    [InlineData("https://example.com\uFF0F.archiveofourown.org/works/123", "Other")]
    [InlineData("not an address", "Other")]
    public void ALinkStoredAsOther_IsNamedByTheSiteItsAddressLeadsTo(string address, string name) =>
        ExternalPlatformSite.LinkName("Other", null, address).Should().Be(name);
}
