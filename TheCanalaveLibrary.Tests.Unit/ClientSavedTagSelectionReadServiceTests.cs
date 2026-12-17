using System.Net;
using FluentAssertions;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using static TheCanalaveLibrary.Tests.Unit.HttpTestSupport;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// <see cref="ClientSavedTagSelectionReadService"/>'s two owner reads over a canned handler: the
/// cookie handler's bare 401 for an expired session reaches the flyout as
/// <see cref="SessionExpiredException"/>, never a bare <see cref="HttpRequestException"/>.
/// Tier: Unit.
/// </summary>
public class ClientSavedTagSelectionReadServiceTests
{
    [Fact]
    public async Task GetMySelectionsAsync_A401_IsAnExpiredSession()
    {
        ClientSavedTagSelectionReadService svc = new(NewClient(new CannedHandler(HttpStatusCode.Unauthorized, "")));

        Func<Task> act = () => svc.GetMySelectionsAsync(SavedTagSelectionSortEnum.DateCreatedDesc);

        await act.Should().ThrowAsync<SessionExpiredException>();
    }

    [Fact]
    public async Task GetSelectionDetailAsync_A401_IsAnExpiredSession()
    {
        ClientSavedTagSelectionReadService svc = new(NewClient(new CannedHandler(HttpStatusCode.Unauthorized, "")));

        Func<Task> act = () => svc.GetSelectionDetailAsync(5);

        await act.Should().ThrowAsync<SessionExpiredException>();
    }
}
