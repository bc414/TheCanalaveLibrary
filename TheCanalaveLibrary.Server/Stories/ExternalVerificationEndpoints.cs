using Microsoft.AspNetCore.Mvc;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Layer-5 API surface for <see cref="IExternalVerificationReadService"/> /
/// <see cref="IExternalVerificationWriteService"/> (WU39). Thin pass-throughs: no
/// business logic here — validation and the mod/admin gate live in the service
/// (its calls to the shared <c>ActiveUser.RequireModerator()</c>, the enforcement point of
/// record). Every write handler wraps in <see cref="EndpointHelpers.ExecuteAsync"/> for
/// exception→status translation, mirroring <c>ModerationEndpoints</c>.
///
/// <para><b>Read auth.</b> The author-facing reads (platforms, my-accounts) are
/// <c>RequireAuthorization()</c>-only — any signed-in user's own data. The two moderator-queue
/// reads carry the named <see cref="AuthorizationPolicies.RequireModerator"/> policy here as the edge
/// half; the service gates them too (<c>ActiveUser.RequireModerator()</c>, owner ruling —
/// WU-ModerationIntegrity 2026-09-30), so both handlers wrap in <c>ExecuteAsync</c> like the writes
/// (layer5-wasm.md: every handler whose service can throw).</para>
///
/// <para><b>Write auth.</b> Every mod-only write carries the same edge policy on top of the
/// service's own <c>RequireModerator()</c> gate — defense in depth. The service
/// gate remains authoritative: a signed-in non-mod who somehow reaches it gets
/// <see cref="UnauthorizedAccessException"/> → 403; unauthenticated throws
/// <see cref="InvalidOperationException"/> → 401 via <c>ExecuteAsync</c>'s auth-safety-net case.
/// Business rules ("Verify your X account first", a malformed URL) throw
/// <see cref="ExternalVerificationValidationException"/> → 400, and an unknown identity, link or
/// platform id <see cref="KeyNotFoundException"/> → 404 — fixed at the throw sites
/// (WU-ModerationIntegrity; they used to arrive as 401).</para>
/// </summary>
public static class ExternalVerificationEndpoints
{
    public static WebApplication MapExternalVerificationEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/external-verification");

        // ── Reads — author's own data ─────────────────────────────────────────────

        group.MapGet("/platforms", async (IExternalVerificationReadService svc) =>
                Results.Ok(await svc.GetVerificationPlatformsAsync()))
            .RequireAuthorization();

        group.MapGet("/my-accounts", async (IExternalVerificationReadService svc) =>
                Results.Ok(await svc.GetMyExternalAccountsAsync()))
            .RequireAuthorization();

        // ── Reads — moderator queues (edge policy + the service's own RequireModerator(), owner ruling) ──

        group.MapGet("/pending-accounts", (IExternalVerificationReadService svc) =>
                EndpointHelpers.ExecuteAsync(async () =>
                    Results.Ok(await svc.GetPendingAccountVerificationsAsync())))
            .RequireAuthorization(AuthorizationPolicies.RequireModerator);

        group.MapGet("/pending-links", (IExternalVerificationReadService svc) =>
                EndpointHelpers.ExecuteAsync(async () =>
                    Results.Ok(await svc.GetPendingLinkVerificationsAsync())))
            .RequireAuthorization(AuthorizationPolicies.RequireModerator);

        // ── Writes — author, account tier ─────────────────────────────────────────

        group.MapPost("/my-code", (IExternalVerificationWriteService svc) =>
                EndpointHelpers.ExecuteAsync(async () =>
                    Results.Ok(await svc.EnsureMyVerificationCodeAsync())))
            .RequireAuthorization();

        // AddExternalAccountRequest is a request object → POST-with-body per layer5-wasm.md's
        // non-scalar-parameter rule.
        group.MapPost("/accounts", (IExternalVerificationWriteService svc, AddExternalAccountRequest request) =>
                EndpointHelpers.NoContentAsync(() => svc.SubmitAccountForVerificationAsync(request)))
            .RequireAuthorization();

        // ── Writes — author, per-link tier ────────────────────────────────────────

        group.MapPost("/links/{storyExternalLinkId:int}/request",
                (IExternalVerificationWriteService svc, int storyExternalLinkId, [FromBody] string? rejectionReasonShown) =>
                    EndpointHelpers.NoContentAsync(() => svc.RequestLinkVerificationAsync(storyExternalLinkId, rejectionReasonShown)))
            .RequireAuthorization();

        // ── Writes — moderator, account tier ──────────────────────────────────────

        group.MapPost("/accounts/{userExternalIdentityId:int}/approve",
                (IExternalVerificationWriteService svc, int userExternalIdentityId, ReviewedAccountDto reviewed) =>
                    EndpointHelpers.NoContentAsync(() => svc.ApproveAccountVerificationAsync(userExternalIdentityId, reviewed)))
            .RequireAuthorization(AuthorizationPolicies.RequireModerator);

        // The reason is in the JSON body, never the query, like every moderator reason (ModerationEndpoints).
        group.MapPost("/accounts/{userExternalIdentityId:int}/reject",
                (IExternalVerificationWriteService svc, int userExternalIdentityId, RejectAccountRequest request) =>
                    EndpointHelpers.NoContentAsync(() =>
                        svc.RejectAccountVerificationAsync(userExternalIdentityId, request.Reviewed, request.Reason)))
            .RequireAuthorization(AuthorizationPolicies.RequireModerator);

        // ── Writes — moderator, per-link tier ─────────────────────────────────────

        group.MapPost("/links/{storyExternalLinkId:int}/approve",
                (IExternalVerificationWriteService svc, int storyExternalLinkId) =>
                    EndpointHelpers.NoContentAsync(() => svc.ApproveLinkVerificationAsync(storyExternalLinkId)))
            .RequireAuthorization(AuthorizationPolicies.RequireModerator);

        group.MapPost("/links/{storyExternalLinkId:int}/reject",
                (IExternalVerificationWriteService svc, int storyExternalLinkId, [FromBody] string reason) =>
                    EndpointHelpers.NoContentAsync(() => svc.RejectLinkVerificationAsync(storyExternalLinkId, reason)))
            .RequireAuthorization(AuthorizationPolicies.RequireModerator);

        return app;
    }
}
