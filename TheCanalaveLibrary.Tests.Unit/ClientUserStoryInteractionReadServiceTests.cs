using System.Net;
using FluentAssertions;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using static TheCanalaveLibrary.Tests.Unit.HttpTestSupport;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// <see cref="ClientUserStoryInteractionReadService"/>'s mark reads over a canned handler: the
/// cookie handler's bare 401 for an expired session reaches the caller as
/// <see cref="SessionExpiredException"/>, never a bare <see cref="HttpRequestException"/>.
/// Tier: Unit.
/// </summary>
public class ClientUserStoryInteractionReadServiceTests
{
    [Fact]
    public async Task GetStateAsync_A401_IsAnExpiredSession()
    {
        ClientUserStoryInteractionReadService svc = new(NewClient(new CannedHandler(HttpStatusCode.Unauthorized, "")));

        Func<Task> act = () => svc.GetStateAsync(5);

        await act.Should().ThrowAsync<SessionExpiredException>();
    }

    [Fact]
    public async Task GetStatesByStoryIdsAsync_A401_IsAnExpiredSession()
    {
        ClientUserStoryInteractionReadService svc = new(NewClient(new CannedHandler(HttpStatusCode.Unauthorized, "")));

        Func<Task> act = () => svc.GetStatesByStoryIdsAsync([5, 6]);

        await act.Should().ThrowAsync<SessionExpiredException>();
    }

    [Fact]
    public async Task GetStatesByStoryIdsAsync_ReadsTheServersMarks()
    {
        CannedHandler handler = new(HttpStatusCode.OK,
            """{"5":{"storyId":5,"isFavorite":true}}""");
        ClientUserStoryInteractionReadService svc = new(NewClient(handler));

        IReadOnlyDictionary<int, UserStoryInteractionStateDto> states = await svc.GetStatesByStoryIdsAsync([5, 6]);

        handler.LastRequest!.Method.Should().Be(HttpMethod.Post);
        handler.LastRequest.RequestUri!.PathAndQuery.Should().Be("/api/user-story-interactions/by-ids");
        (await handler.LastRequest.Content!.ReadAsStringAsync()).Should().Be("[5,6]");
        states.Should().ContainKey(5).WhoseValue.IsFavorite.Should().BeTrue();
    }
}
