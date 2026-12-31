using System.Net;
using FluentAssertions;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using static TheCanalaveLibrary.Tests.Unit.HttpTestSupport;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// The WASM side of WU-StoryLifecycle's status transition plus the pulled-forward moderation
/// 400 mapping — constructed directly over a canned
/// <see cref="HttpMessageHandler"/>, no host (mirrors <c>ClientCustomListServiceTests</c>). Pins the
/// route/verb shape against <c>StoryEndpoints</c>, the resulting-status
/// round-trip, and that a moderator guard's 400 reaches the page as the user-facing
/// <see cref="ModerationValidationException"/> rather than a generic error. The auto-approve
/// switch's wire shape is pinned with the other moderator reasons in <c>ModerationIntegrityClientTests</c>.
/// Tier: Unit.
/// </summary>
public class ClientStoryLifecycleServiceTests
{
    [Fact]
    public async Task TransitionStatusAsync_PostsNumericStatuses_AndReturnsTheResultingStatus()
    {
        // The server answers with the RESULTING status (a trusted submit lands published).
        var handler = new CannedHandler(HttpStatusCode.OK, ((short)StoryStatusEnum.Completed).ToString());
        ClientStoryWriteService svc = new(NewClient(handler));

        StoryStatusEnum result = await svc.TransitionStatusAsync(7, StoryStatusEnum.PendingApproval, StoryStatusEnum.Draft, null);

        handler.LastRequest!.Method.Should().Be(HttpMethod.Post);
        handler.LastRequest.RequestUri!.PathAndQuery.Should().Be("/api/stories/7/status?target=1&shown=0");
        result.Should().Be(StoryStatusEnum.Completed);
    }

    [Fact]
    public async Task TransitionStatusAsync_400_ThrowsStoryValidationException()
    {
        var handler = new CannedHandler(HttpStatusCode.BadRequest, """{"detail":"Story validation failed."}""");
        ClientStoryWriteService svc = new(NewClient(handler));

        Func<Task> act = () => svc.TransitionStatusAsync(7, StoryStatusEnum.Rejected, StoryStatusEnum.PendingApproval, null);

        await act.Should().ThrowAsync<StoryValidationException>();
    }

    [Fact]
    public async Task ApproveStoryAsync_400_ThrowsModerationValidationException_WithTheServerText()
    {
        // Before WU-StoryLifecycle this arm built an ArgumentException, which ExceptionPresenter
        // treats as non-user-facing — the guard text collapsed to the generic error on WASM.
        var handler = new CannedHandler(HttpStatusCode.BadRequest, """{"detail":"This submission was already handled."}""");
        ClientModerationWriteService svc = new(NewClient(handler));

        Func<Task> act = () => svc.ApproveStoryAsync(5, null);

        (await act.Should().ThrowAsync<ModerationValidationException>())
            .Which.Errors.Should().Equal("This submission was already handled.");
    }
}
