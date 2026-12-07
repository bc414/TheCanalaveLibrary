using System.Net;
using FluentAssertions;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using static TheCanalaveLibrary.Tests.Unit.HttpTestSupport;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// Unit tests for <see cref="ClientAccountStatusReadService"/> (WU-AccountEnforcement) —
/// constructed directly over a canned <see cref="HttpMessageHandler"/>, no host. Pins the
/// Layer-5 boundary: request URL/verb shape and DTO deserialization, including the
/// <c>SuspendedUntilUtc</c> field the banner needs for its Suspended copy. Tier: Unit.
/// </summary>
public class ClientAccountStatusServiceTests
{
    [Fact]
    public async Task GetMyAccountStatusAsync_GetsAccountStatusRouteAndDeserializes()
    {
        var handler = new CannedHandler(HttpStatusCode.OK, """{"status":0,"suspendedUntilUtc":null}""");
        ClientAccountStatusReadService svc = new(NewClient(handler));

        AccountStatusDto dto = await svc.GetMyAccountStatusAsync();

        handler.LastRequest!.Method.Should().Be(HttpMethod.Get);
        handler.LastRequest.RequestUri!.PathAndQuery.Should().Be("/api/account-status");
        dto.Status.Should().Be(AccountStatusEnum.Active);
        dto.SuspendedUntilUtc.Should().BeNull();
    }

    [Fact]
    public async Task GetMyAccountStatusAsync_Suspended_DeserializesSuspendedUntilUtc()
    {
        var handler = new CannedHandler(HttpStatusCode.OK,
            """{"status":2,"suspendedUntilUtc":"2026-08-15T00:00:00Z"}""");
        ClientAccountStatusReadService svc = new(NewClient(handler));

        AccountStatusDto dto = await svc.GetMyAccountStatusAsync();

        dto.Status.Should().Be(AccountStatusEnum.Suspended);
        dto.SuspendedUntilUtc.Should().Be(new DateTime(2026, 8, 15, 0, 0, 0, DateTimeKind.Utc));
    }
}
