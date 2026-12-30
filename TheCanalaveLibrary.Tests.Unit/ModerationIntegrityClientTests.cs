using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using static TheCanalaveLibrary.Tests.Unit.HttpTestSupport;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// The Unit-tier half of WU-ModerationIntegrity (2026-09-30):
/// <list type="bullet">
///   <item>The shared <see cref="ActiveUserContextExtensions.RequireModerator"/> guard (owner ruling —
///   one copy, one pair of exception semantics for every role gate).</item>
///   <item><see cref="ClientReportSubmissionService"/>, the WASM twin of the member-facing interface
///   split out of the mod surface: routes, 400 → <see cref="ModerationValidationException"/> (a duplicate
///   report's message reaches the reporter), and 429 → <see cref="WriteRateLimitExceededException"/>
///   (submission sits behind the Report throttle; the shared helper reads the kind off the 429 body —
///   <c>WriteThrottleWireContractTests</c>).</item>
///   <item>Every moderator write carrying free text sends it as the JSON body, never in the URL.</item>
///   <item><see cref="ClientModerationWriteService.AssignGroupAdminAsync"/>'s route, its JSON body and its
///   400 mapping (WU-UserDeletion review fixes, 2026-10-13).</item>
/// </list>
/// Clients are constructed directly over a canned <see cref="HttpMessageHandler"/>, no host. Tier: Unit.
/// </summary>
public class ModerationIntegrityClientTests
{
    // ── RequireModerator ─────────────────────────────────────────────────────────

    [Fact]
    public void RequireModerator_Anonymous_IsInvalidOperation_TheUnauthenticatedBranch()
    {
        Action act = () => new StubActiveUserContext().RequireModerator();
        act.Should().Throw<InvalidOperationException>("anonymous maps to 401 — the same type RequireUserId throws");
    }

    [Fact]
    public void RequireModerator_SignedInNonModerator_IsUnauthorizedAccess()
    {
        Action act = () => new StubActiveUserContext { UserId = 5, IsAuthenticated = true }.RequireModerator();
        act.Should().Throw<UnauthorizedAccessException>().WithMessage("*Moderator*",
            "a signed-in non-moderator is forbidden (403), not unauthenticated");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)] // IsInRole is literal — Admin does not inherit Moderator, so both are listed
    [InlineData(true, true)]
    public void RequireModerator_ModeratorOrAdmin_ReturnsTheirId(bool isModerator, bool isAdmin)
    {
        new StubActiveUserContext { UserId = 7, IsAuthenticated = true, IsModerator = isModerator, IsAdmin = isAdmin }
            .RequireModerator().Should().Be(7);
    }

    // ── ClientReportSubmissionService ────────────────────────────────────────────

    [Fact]
    public async Task GetReportReasonsAsync_GetsTheReasonsRoute()
    {
        var handler = new CannedHandler(HttpStatusCode.OK, """[{"reasonId":2,"reasonName":"Spam","description":null}]""");
        ClientReportSubmissionService svc = new(NewClient(handler));

        ReportReasonDto[] reasons = await svc.GetReportReasonsAsync();

        handler.LastRequest!.Method.Should().Be(HttpMethod.Get);
        handler.LastRequest.RequestUri!.PathAndQuery.Should().Be("/api/moderation/report-reasons");
        reasons.Should().ContainSingle(r => r.ReasonName == "Spam");
    }

    [Fact]
    public async Task GetReportReasonsAsync_ExpiredSession_IsSessionExpired()
    {
        // ReportDialog shows a SessionExpiredException with Sign in. The bare GetFromJsonAsync threw
        // HttpRequestException, which no catch site presents (WU-TrackerFixes browser pass, 2026-10-13).
        ClientReportSubmissionService svc = new(NewClient(new CannedHandler(HttpStatusCode.Unauthorized, "")));

        Func<Task> act = () => svc.GetReportReasonsAsync();

        await act.Should().ThrowAsync<SessionExpiredException>();
    }

    [Fact]
    public async Task SubmitReportAsync_PostsTheReportsRouteWithABody()
    {
        var handler = new CannedHandler(HttpStatusCode.NoContent, "");
        ClientReportSubmissionService svc = new(NewClient(handler));

        await svc.SubmitReportAsync(new SubmitReportRequest(ReportedEntityType.Story, 42, 2, "notes"));

        handler.LastRequest!.Method.Should().Be(HttpMethod.Post);
        handler.LastRequest.RequestUri!.PathAndQuery.Should().Be("/api/moderation/reports");
        SubmitReportRequest? sent = await handler.LastRequest.Content!.ReadFromJsonAsync<SubmitReportRequest>();
        sent.Should().Be(new SubmitReportRequest(ReportedEntityType.Story, 42, 2, "notes"));
    }

    [Fact]
    public async Task SubmitReportAsync_400_IsAModerationValidationException_WithTheServerText()
    {
        var handler = new CannedHandler(HttpStatusCode.BadRequest,
            """{"detail":"You've already reported this — a moderator will review your open report."}""");
        ClientReportSubmissionService svc = new(NewClient(handler));

        Func<Task> act = () => svc.SubmitReportAsync(new SubmitReportRequest(ReportedEntityType.Story, 42, 2, null));

        (await act.Should().ThrowAsync<ModerationValidationException>())
            .Which.Errors.Should().Equal("You've already reported this — a moderator will review your open report.");
    }

    [Fact]
    public async Task SubmitReportAsync_429_IsAWriteRateLimitExceededException_ForTheReportThrottle()
    {
        // The server's 429 names its kind (EndpointHelpers, WU-ThrottleCoverage); the client no longer
        // supplies one, so a body without it is not a throttle (WriteThrottleWireContractTests).
        var handler = new CannedHandler(HttpStatusCode.TooManyRequests,
            """{"detail":"Slow down.","retryAfterSeconds":30,"writeActionKind":"Report"}""");
        ClientReportSubmissionService svc = new(NewClient(handler));

        Func<Task> act = () => svc.SubmitReportAsync(new SubmitReportRequest(ReportedEntityType.Story, 42, 2, null));

        WriteRateLimitExceededException ex = (await act.Should().ThrowAsync<WriteRateLimitExceededException>()).Which;
        ex.Kind.Should().Be(WriteActionKind.Report);
        ex.RetryAfter.Should().Be(TimeSpan.FromSeconds(30));
    }

    // ── A moderator's free text rides the JSON body, never the URL ───────────────

    public static TheoryData<string, Func<ClientModerationWriteService, string, Task>, string>
        ModeratorTextCalls => new()
    {
        { "reinstate", (svc, text) => svc.ReinstateUserAsync(42, text, new(AccountStatusEnum.Suspended, new(2027, 1, 31, 12, 0, 0, DateTimeKind.Utc))),
            "/api/moderation/users/42/reinstate?shownStatus=Suspended&shownUntilUtc=2027-01-31T12%3A00%3A00.0000000Z" },
        { "no action", (svc, text) => svc.ResolveNoActionAsync(9, text), "/api/moderation/reports/9/resolve-no-action" },
        { "removal", (svc, text) => svc.ResolveWithRemovalAsync(9, text, hardDelete: true),
            "/api/moderation/reports/9/resolve-removal?hardDelete=True" },
        { "report account action", (svc, text) => svc.ApplyAccountActionAsync(9, ModeratorActionType.WarnUser, text, new(AccountStatusEnum.Active, null)),
            "/api/moderation/reports/9/account-action?action=WarnUser&shownStatus=Active" },
        { "user account action", (svc, text) => svc.ApplyAccountActionToUserAsync(42, 3, ModeratorActionType.BanUser, text, new(AccountStatusEnum.Warned, null)),
            "/api/moderation/users/42/account-action?reasonId=3&action=BanUser&shownStatus=Warned" },
        { "reject", (svc, text) => svc.RejectStoryAsync(5, text, new(2027, 1, 31, 12, 0, 0, DateTimeKind.Utc)),
            "/api/moderation/submissions/5/reject?submittedShown=2027-01-31T12%3A00%3A00.0000000Z" },
        { "auto-approve", (svc, text) => svc.SetCanAutoApproveAsync(42, false, 3, text),
            "/api/moderation/users/42/auto-approve?enabled=False&reasonId=3" },
    };

    [Theory]
    [MemberData(nameof(ModeratorTextCalls))]
    public async Task ModeratorText_IsTheJsonBody_NeverInTheUrl(
        string _, Func<ClientModerationWriteService, string, Task> call, string expectedPathAndQuery)
    {
        var handler = new CannedHandler(HttpStatusCode.NoContent, "");
        ClientModerationWriteService svc = new(NewClient(handler));

        await call(svc, "Appeal upheld & noted, see #12?");

        handler.LastRequest!.Method.Should().Be(HttpMethod.Post);
        handler.LastRequest.RequestUri!.PathAndQuery.Should().Be(expectedPathAndQuery,
            "a URL is what proxies and access logs record");
        (await handler.LastRequest.Content!.ReadFromJsonAsync<string>()).Should().Be("Appeal upheld & noted, see #12?");
    }

    [Fact]
    public async Task ResolveNoActionAsync_NoNotes_SendsAJsonNullBody()
    {
        var handler = new CannedHandler(HttpStatusCode.NoContent, "");
        ClientModerationWriteService svc = new(NewClient(handler));

        await svc.ResolveNoActionAsync(9, null);

        handler.LastRequest!.RequestUri!.PathAndQuery.Should().Be("/api/moderation/reports/9/resolve-no-action");
        (await handler.LastRequest.Content!.ReadAsStringAsync()).Should().Be("null");
    }

    // ── ClientModerationWriteService.ReinstateUserAsync ──────────────────────────

    [Fact]
    public async Task ReinstateUserAsync_400_IsAModerationValidationException()
    {
        var handler = new CannedHandler(HttpStatusCode.BadRequest, """{"detail":"This account is already active."}""");
        ClientModerationWriteService svc = new(NewClient(handler));

        Func<Task> act = () => svc.ReinstateUserAsync(42, "x", new(AccountStatusEnum.Banned, null));

        (await act.Should().ThrowAsync<ModerationValidationException>())
            .Which.Errors.Should().Equal("This account is already active.");
    }

    // ── ClientModerationWriteService.AssignGroupAdminAsync (WU-UserDeletion, owner ruling) ──

    [Fact]
    public async Task AssignGroupAdminAsync_PostsTheAssignAdminRoute_WithTheTargetAndNotesInAJsonBody()
    {
        // The wire names are pinned here: the endpoint binds AssignGroupAdminRequest from exactly these.
        var handler = new CannedHandler(HttpStatusCode.NoContent, "");
        ClientModerationWriteService svc = new(NewClient(handler));

        await svc.AssignGroupAdminAsync(7, 42, "Members asked & Dawn volunteered");

        handler.LastRequest!.Method.Should().Be(HttpMethod.Post);
        handler.LastRequest.RequestUri!.PathAndQuery.Should().Be("/api/moderation/groups/7/assign-admin",
            "the target and notes travel in the body, never the query string");
        using JsonDocument body = JsonDocument.Parse(await handler.LastRequest.Content!.ReadAsStringAsync());
        body.RootElement.GetProperty("targetUserId").GetInt32().Should().Be(42);
        body.RootElement.GetProperty("notes").GetString().Should().Be("Members asked & Dawn volunteered");
    }

    [Fact]
    public async Task AssignGroupAdminAsync_400_IsAModerationValidationException_WithTheServerText()
    {
        // What the rescue panel shows over WASM when another moderator got there first.
        var handler = new CannedHandler(HttpStatusCode.BadRequest,
            """{"detail":"This group still has an admin. A moderator can only assign an admin to a group that has none."}""");
        ClientModerationWriteService svc = new(NewClient(handler));

        Func<Task> act = () => svc.AssignGroupAdminAsync(7, 42, "x");

        (await act.Should().ThrowAsync<ModerationValidationException>())
            .Which.Errors.Should().Equal(
                "This group still has an admin. A moderator can only assign an admin to a group that has none.");
    }
}
