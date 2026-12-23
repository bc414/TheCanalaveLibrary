using System.Text.RegularExpressions;
using FluentAssertions;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// <see cref="SafeUri"/> answers false for the addresses the framework's own parse throws on, and for those it
/// takes though they name no host, and nothing in the product calls that parse but it. The throw was first caught
/// in the sign-in redirect alone, while a story's external link, an outside account's profile address and the Word
/// export still answered an error page. Tier: Unit.
/// </summary>
public class SafeUriTests
{
    [Theory]
    [InlineData("\\\\\u202E")]
    [InlineData("//\u202E")]
    [InlineData("file://\u202E")]
    [InlineData("\\\\\u200E/a")]
    [InlineData("https://\u202E")]
    [InlineData("https://\u202E.")]
    [InlineData("https://\u2066")]
    [InlineData("https://\u3164")]
    [InlineData("not an address")]
    [InlineData("")]
    [InlineData(null)]
    public void ABadAddress_AnswersFalse(string? text)
    {
        SafeUri.TryCreate(text, out Uri? uri).Should().BeFalse();
        uri.Should().BeNull();
    }

    [Fact]
    public void AGoodAddress_IsParsed()
    {
        SafeUri.TryCreate("https://example.test/works/1", out Uri? absolute).Should().BeTrue();
        absolute.Should().Be(new Uri("https://example.test/works/1"));

        SafeUri.TryCreate("/story/1", out Uri? relative, relativeTo: new Uri("https://site.test/")).Should().BeTrue();
        relative.Should().Be(new Uri("https://site.test/story/1"));

        SafeUri.TryCreate("mailto:?subject=hello", out _).Should().BeTrue("a mail link may leave out the address");
    }

    [Fact]
    public void OnlySafeUriCallsTheFrameworksParse() =>
        (from project in new[] { "Core", "Server", "SharedUI", "Client" }
         from pattern in new[] { "*.cs", "*.razor" }
         from file in UncaughtRefusalTests.Sources($"TheCanalaveLibrary.{project}", pattern)
         where CallsTheFrameworksParse(file.Text)
         select file.Name)
        .Should().Equal("SafeUri.cs");

    [Theory]
    [InlineData("if (Uri.TryCreate(link.Url, UriKind.Absolute, out Uri? uri))", true)]
    [InlineData("System.Uri.TryCreate(home, text, out target);", true)]
    [InlineData("if (url.StartsWith(\"http://\") && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))", true)]
    [InlineData("if (SafeUri.TryCreate(link.Url, out Uri? uri))", false)]
    [InlineData("// Uri.TryCreate throws for some addresses", false)]
    public void TheScanSeesABareParse_AndNotAComment(string line, bool found) =>
        CallsTheFrameworksParse(line).Should().Be(found);

    private static bool CallsTheFrameworksParse(string source) =>
        Regex.IsMatch(UncaughtRefusalTests.WithoutComments(source), @"\bUri\.TryCreate\(");
}
