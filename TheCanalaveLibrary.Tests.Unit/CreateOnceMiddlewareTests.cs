using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// What <see cref="CreateOnceMiddleware"/> keeps stays within its limit, whatever a member sends. With a key as long as the
/// server lets a header be, one member could have it hold gigabytes, since only the answers were counted (2026-12-28). How
/// it answers a create sent again is <c>CreateOnceTests</c>' (Integration). Tier: Unit.
/// </summary>
public class CreateOnceMiddlewareTests
{
    private const int TooLong = 34_000_000; // over the 64 MB, at two bytes a character

    [Theory]
    [InlineData(32, 1, true)]
    [InlineData(TooLong, 1, false)]
    [InlineData(32, TooLong, false)]
    public async Task AnAnswer_IsKeptOnlyWhereItsKeyAndQueryFitTheLimitToo(int keyLength, int queryLength, bool kept)
    {
        int ran = 0;
        CreateOnceMiddleware middleware = new(_ => { ran++; return Task.CompletedTask; });
        (string key, string query) = (new('k', keyLength), "?" + new string('q', queryLength));

        await SendAsync();
        await SendAsync();

        ran.Should().Be(kept ? 1 : 2);

        Task SendAsync()
        {
            DefaultHttpContext http = new() { User = new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, "7")])) };
            http.Request.Method = HttpMethods.Post;
            http.Request.QueryString = new(query);
            http.Request.Headers[UnansweredCreateException.KeyHeader] = key;
            return middleware.InvokeAsync(http);
        }
    }
}
