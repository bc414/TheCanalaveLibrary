using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Layer-5 API surface for <see cref="IViewCountWriteService"/>. Buffered-signal
/// "ping" endpoint (layer5-wasm.md §"Buffered-signal ping endpoints") — the handler calls the same
/// <see cref="IViewCountWriteService.RecordViewAsync"/> method as everywhere else; its server body
/// is already an in-process buffer merge (no <c>DbContext</c>), so the endpoint returns
/// <c>202 Accepted</c> rather than <c>200 Ok</c>/<c>204 NoContent</c>.
/// <para>
/// No auth gate — the interface's own doc comment is explicit: "Anonymous viewers count
/// (deliberately no auth gate)." Not wrapped in <see cref="EndpointHelpers.ExecuteAsync"/>: the
/// buffer merge throws nothing, where its canonical pair <c>ReadingProgressEndpoints</c> refuses a
/// progress outside 0 to 1.
/// No <c>RequireRateLimiting(...)</c> — a view ping is loss-tolerant and unbounded by
/// design (spec: "a view is a view"), not a token-bucket-guarded content write. Ratified anonymous
/// and unthrottled by owner ruling (security.md's unthrottled-surface enumeration).
/// </para>
/// </summary>
public static class ViewCountEndpoints
{
    public static WebApplication MapViewCountEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/view-counts");

        group.MapPost("/{storyId:int}", async (IViewCountWriteService viewCounts, int storyId) =>
        {
            await viewCounts.RecordViewAsync(storyId);
            return Results.Accepted();
        });

        return app;
    }
}
