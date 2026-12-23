using System.Text;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Consent endpoints for the mature-content gate (WU-AccessGate; content-safety.md
/// §"The Three-Plane Access Model"). All three are FULL-DOCUMENT flows (plain form POST /
/// forceLoad GET → redirect) by architectural necessity, not preference: a circuit's viewer
/// context is frozen after first read (ServerActiveUserContext caches per scope), and the auth
/// cookie / prefs cookie can only be (re)issued on a real HTTP response — so every consent
/// action ends in a redirect that rebuilds the world with the new state. Forms carry
/// <c>&lt;AntiforgeryToken/&gt;</c> (Logout-form precedent); form-binding minimal APIs validate
/// it automatically. <c>LocalRedirect</c> supplies the open-redirect guard.
/// </summary>
public static class ContentGateEndpoints
{
    public static WebApplication MapContentGateEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/content-gate");

        // "View this story" / "View this group" / view-this-post — durable per-item consent.
        // Signed-in → UserContentReveal row (cross-device, revocable in /settings), recorded by
        // ContentRevealRecorder, which drops an undefined type, spends a Reveal token (owner ruling)
        // and drops a target the viewer may not see exactly like a missing one — the predicate
        // the /settings list titles with, so neither the redirect nor the list is an existence
        // oracle. Anonymous → prefs-cookie reveal list (180d sliding, LRU-capped), exempt — it writes
        // only the viewer's own cookie; an undefined type is skipped. Every no-op still redirects.
        group.MapPost("/reveal", async Task<IResult> (
            HttpContext http,
            IActiveUserContext activeUser,
            ContentRevealRecorder recorder,
            [FromForm] RevealedEntityType entityType,
            [FromForm] int entityId,
            [FromForm] string returnUrl) =>
        {
            if (activeUser.UserId is not null)
            {
                try
                {
                    await recorder.RecordAsync(entityType, entityId);
                }
                catch (WriteRateLimitExceededException ex)
                {
                    return RevealThrottled(http.Response, ex);
                }
            }
            else if (Enum.IsDefined(entityType))
            {
                AnonPrefs prefs = AnonPrefs.Read(http.Request);
                prefs.AddReveal(entityType, entityId);
                prefs.Append(http.Response);
            }

            return TypedResults.LocalRedirect(Sanitize(returnUrl));
        });

        // "Always show mature content" (and the settings toggle's transport): flips the global
        // Discovery-plane setting. Signed-in → DB write + RefreshSignInAsync so the claim is
        // reissued IMMEDIATELY (no more works-at-next-login); anonymous → the
        // prefs-cookie mature flag.
        group.MapPost("/mature", async (
            HttpContext http,
            IActiveUserContext activeUser,
            [FromServices] UserManager<User> userManager,
            [FromServices] SignInManager<User> signInManager,
            ApplicationDbContext writeDb,
            [FromForm] bool enable,
            [FromForm] string returnUrl) =>
        {
            if (activeUser.IsAuthenticated)
            {
                User? user = await userManager.GetUserAsync(http.User);
                if (user is not null)
                {
                    // Not by UserManager, which would refuse the choice when another of its writes came first. The
                    // new stamp makes it refuse the reverse: a write that read the account before the choice, and
                    // would put the old setting back with the rest of the row.
                    await writeDb.Users.Where(u => u.Id == user.Id)
                        .ExecuteUpdateAsync(set => set
                            .SetProperty(u => u.ShowMatureContent, enable)
                            .SetProperty(u => u.ConcurrencyStamp, Guid.NewGuid().ToString()));
                    user.ShowMatureContent = enable; // what the claim is made from
                    await signInManager.RefreshSignInAsync(user);
                }
            }
            else
            {
                AnonPrefs prefs = AnonPrefs.Read(http.Request);
                prefs.Mature = enable;
                prefs.Append(http.Response);
            }

            return TypedResults.LocalRedirect(Sanitize(returnUrl));
        });

        // Claim refresh only (no state change here — the interactive settings form has already
        // saved through IUserSettingsService): reissues the auth cookie from current DB state so
        // a ShowMatureContent change takes effect without re-login, then returns. Idempotent;
        // safe on GET (comparable to a sliding session refresh). Used by PrivacySettingsForm via
        // forceLoad navigation after a save that changed the mature flag.
        group.MapGet("/refresh-claims", async (
                HttpContext http,
                [FromServices] UserManager<User> userManager,
                [FromServices] SignInManager<User> signInManager,
                string returnUrl) =>
            {
                User? user = await userManager.GetUserAsync(http.User);
                if (user is not null)
                    await signInManager.RefreshSignInAsync(user);
                return TypedResults.LocalRedirect(Sanitize(returnUrl));
            })
            .RequireAuthorization();

        // ── Reveal management (the /settings "Mature content you've revealed" section) ──
        // JSON API (not form/redirect) — consumed by the interactive settings page; removing a
        // reveal doesn't change the CURRENT page's data, so no full-document trip is needed.

        RouteGroupBuilder api = app.MapGroup("/api/content-gate").RequireAuthorization();

        api.MapGet("/reveals", async (IContentRevealService reveals) =>
            Results.Ok(await reveals.GetMyRevealsAsync()));

        api.MapDelete("/reveals/{entityType:int}/{entityId:int}", (
                IContentRevealService reveals, int entityType, int entityId) =>
            EndpointHelpers.NoContentAsync(() => reveals.RemoveAsync((RevealedEntityType)entityType, entityId)));

        return app;
    }

    /// <summary>
    /// The refused reveal's response. A document flow, not a JSON API, so it takes the edge limiters'
    /// shape (Program.cs <c>OnRejected</c>): a plain-text body, which status-code pages skip, plus
    /// <c>Retry-After</c>. The charset is explicit because the message carries an em dash and
    /// <c>Results.Text</c> adds none to a caller-supplied content type: an unlabeled body is decoded
    /// as windows-1252 by a browser that does not sniff UTF-8. Public as a test seam (the repo
    /// deliberately has no InternalsVisibleTo).
    /// </summary>
    public static IResult RevealThrottled(HttpResponse response, WriteRateLimitExceededException ex)
    {
        response.Headers.RetryAfter = ((int)Math.Ceiling(ex.RetryAfter.TotalSeconds)).ToString();
        return Results.Text(ex.Message, "text/plain; charset=utf-8", statusCode: StatusCodes.Status429TooManyRequests);
    }

    /// <summary>
    /// Maps to home every return address the redirect would refuse by throwing (a 500): one
    /// <c>LocalRedirect</c>'s own check does not count as local, and one outside ASCII, which Kestrel
    /// will not write into the <c>Location</c> header. The forms send an already percent-encoded
    /// address, so only a hand-made one goes home. Public as a test seam (the repo deliberately has no
    /// InternalsVisibleTo).
    /// </summary>
    public static string Sanitize(string? returnUrl) =>
        RedirectHttpResult.IsLocalUrl(returnUrl) && Ascii.IsValid(returnUrl) ? returnUrl : "/";
}
