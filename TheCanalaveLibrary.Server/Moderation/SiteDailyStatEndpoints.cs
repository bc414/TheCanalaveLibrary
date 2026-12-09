using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Layer-5 API surface for <see cref="ISiteDailyStatReadService"/>, backing the
/// <c>/mod/stats</c> dashboard (<c>ModStatsPage.razor</c>, <c>[Authorize(Roles = "Moderator,Admin")]</c>).
/// Read-only, no write counterpart. Thin pass-through: no business logic here.
/// <para>
/// <b>Auth.</b> Defense in depth: <c>ServerSiteDailyStatReadService</c> gates both reads with the
/// shared <c>RequireModerator()</c> (an owner ruling's sweep, WU-ModerationIntegrity 2026-09-30 — the
/// circuit has no endpoint, so the service is the enforcement point of record), and this group carries
/// the named <see cref="AuthorizationPolicies.RequireModerator"/> policy as the edge half
/// (2026-07-18). Both handlers wrap in <see cref="EndpointHelpers.ExecuteAsync"/>, since the service can
/// now throw (layer5-wasm.md: every handler, write or read, whose service can throw).
/// </para>
/// </summary>
public static class SiteDailyStatEndpoints
{
    public static WebApplication MapSiteDailyStatEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/site-daily-stats")
            .RequireAuthorization(AuthorizationPolicies.RequireModerator);

        group.MapGet("/latest", (ISiteDailyStatReadService stats, CancellationToken ct) =>
                EndpointHelpers.ExecuteAsync(async () =>
                    Results.Json(await stats.GetLatestAsync(ct))));

        group.MapGet("/series", (ISiteDailyStatReadService stats, int days, CancellationToken ct) =>
                EndpointHelpers.ExecuteAsync(async () =>
                    Results.Ok(await stats.GetSeriesAsync(days, ct))));

        return app;
    }
}
