using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A redirect's return address: every address the redirect refuses by throwing goes home instead,
/// since the throw answered 500 (a backslash after the leading slash, a control character and a non-ASCII
/// letter were each seen live). Each case runs the real redirect over the sanitized address.
/// Tier: Unit.
/// </summary>
public class ContentGateReturnUrlTests
{
    [Theory]
    [InlineData(null, "/")]
    [InlineData("", "/")]
    [InlineData("   ", "/")]
    [InlineData("https://evil.com", "/")]
    [InlineData("//evil.com", "/")]
    [InlineData("/\\evil.com", "/")]
    [InlineData("/a\tb", "/")]
    [InlineData("/a\u007fb", "/")]
    [InlineData("/caf\u00e9", "/")]
    [InlineData("/\u200bx", "/")]
    [InlineData("/", "/")]
    [InlineData("~/settings", "~/settings")]
    [InlineData("/stories/12?x=1#c", "/stories/12?x=1#c")]
    // Sign-out's shape: "~/" plus the form's base-relative address.
    [InlineData("~/", "~/")]
    [InlineData("~/stories/12?x=1", "~/stories/12?x=1")]
    [InlineData("~//evil.com", "/")]
    [InlineData("~/\\evil.com", "/")]
    [InlineData("~/a\tb", "/")]
    [InlineData("~/caf\u00e9", "/")]
    public async Task Sanitize_SendsHomeEveryAddressTheRedirectRefuses(string? returnUrl, string expected)
    {
        string sanitized = ContentGateEndpoints.Sanitize(returnUrl);

        sanitized.Should().Be(expected);
        DefaultHttpContext http = new()
        {
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
        };
        await TypedResults.LocalRedirect(sanitized).ExecuteAsync(http);
        http.Response.StatusCode.Should().Be(StatusCodes.Status302Found);
        // Kestrel writes a header value only in printable ASCII and throws on the rest; DefaultHttpContext does not check.
        http.Response.Headers.Location.ToString().Should().MatchRegex("^[ -~]+$");
    }
}
