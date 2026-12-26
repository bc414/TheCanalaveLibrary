using Microsoft.AspNetCore.Mvc;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Layer-5 API surface for <see cref="IFollowingReadService"/> / <see cref="IFollowingWriteService"/>
/// (Following + Vouches). Thin pass-throughs: no business logic or auth logic here — the
/// self-follow/self-vouch guards and the <see cref="FollowingConstants.MaxVouchesPerUser"/> limit
/// live in <c>ServerFollowingWriteService</c> (single enforcement point). Every write handler wraps in the
/// shared <see cref="EndpointHelpers.ExecuteAsync"/> for exception→status translation
/// (layer5-wasm.md §"The Error-Translation Contract").
/// <para>
/// Read auth: <c>RequireAuthorization()</c> on <see cref="IFollowingReadService.GetRelationshipStateAsync"/>
/// although the profile is public: the page asks for it only for a signed-in viewer, so a call without a
/// session is a WASM tab whose session has ended, and the service's zero-state would tell it that its
/// follow and its vouches are gone.
/// </para>
/// <para>
/// Write auth: <c>RequireAuthorization()</c> on every write — every
/// <see cref="IFollowingWriteService"/> method requires an authenticated user
/// (the shared <c>ActiveUser.RequireUserId()</c> guard). No <c>RequireRateLimiting(...)</c> —
/// unlike Tags, <c>ServerFollowingWriteService</c> doesn't call an <c>IWriteRateLimitService</c> token
/// bucket.
/// </para>
/// <para>
/// <b>Status-code seam resolved (2026-07-18).</b> <c>FollowAsync</c>/<c>VouchAsync</c>'s
/// self-target guards and <c>SetReceiveAlertsAsync</c>'s "you don't follow this user" guard are
/// genuine business-rule rejections, not auth failures — they now throw
/// <see cref="FollowingValidationException"/> (a <c>CanalaveValidationException</c>), which the shared
/// <see cref="EndpointHelpers.ExecuteAsync"/> maps to <b>400</b>, the accurate status. Only the
/// <c>RequireUserId()</c> guard's <see cref="InvalidOperationException"/> still maps to 401.
/// The <see cref="FollowingConstants.MaxVouchesPerUser"/> limit keeps its own
/// <see cref="VouchLimitException"/> (also 400). <c>ClientFollowingWriteService</c> reconstructs
/// both from the 400 body.
/// </para>
/// </summary>
public static class FollowingEndpoints
{
    public static WebApplication MapFollowingEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/following");

        // ── Reads ──

        group.MapGet("/relationship/{targetUserId:int}",
                async (IFollowingReadService following, int targetUserId) =>
                    Results.Ok(await following.GetRelationshipStateAsync(targetUserId)))
            .RequireAuthorization();

        // ── Writes (authenticated — business-rule rejections are 400 via FollowingValidationException;
        //    see class summary "Status-code seam resolved") ──

        group.MapPost("/{targetUserId:int}", (IFollowingWriteService following, int targetUserId) =>
                EndpointHelpers.ExecuteAsync(async () => Results.Ok(await following.FollowAsync(targetUserId))))
            .RequireAuthorization();

        group.MapDelete("/{targetUserId:int}", (IFollowingWriteService following, int targetUserId) =>
                EndpointHelpers.NoContentAsync(() => following.UnfollowAsync(targetUserId)))
            .RequireAuthorization();

        group.MapPut("/{targetUserId:int}/alerts",
                (IFollowingWriteService following, int targetUserId, bool receiveAlerts) =>
                    EndpointHelpers.NoContentAsync(() => following.SetReceiveAlertsAsync(targetUserId, receiveAlerts)))
            .RequireAuthorization();

        group.MapPost("/vouches/{targetUserId:int}",
                (IFollowingWriteService following, int targetUserId, [FromBody] string? vouchText) =>
                    EndpointHelpers.ExecuteAsync(async () => Results.Ok(await following.VouchAsync(targetUserId, vouchText))))
            .RequireAuthorization();

        group.MapDelete("/vouches/{targetUserId:int}",
                (IFollowingWriteService following, int targetUserId, bool withNote) =>
                    EndpointHelpers.ExecuteAsync(async () => Results.Ok(await following.RemoveVouchAsync(targetUserId, withNote))))
            .RequireAuthorization();

        return app;
    }
}
