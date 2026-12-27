using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Client;

/// <summary>
/// WASM-side <see cref="IActiveUserContext"/> (Global Flip). Mirrors
/// <c>ServerActiveUserContext</c>'s reads of the claims, sourcing the principal from the
/// deserializing <see cref="AuthenticationStateProvider"/> that
/// <c>AddAuthenticationStateDeserialization</c> registers — with <c>SerializeAllClaims = true</c>
/// on the server, every claim this interface reads (<see cref="ActiveUserClaimTypes"/> + Identity
/// role claims) crosses into the WASM runtime verbatim.
/// <para>
/// The synchronous <c>GetAwaiter().GetResult()</c> is safe here: the deserialization provider
/// materializes auth state from the persisted payload during host startup, so the task is already
/// completed by the time any component resolves this scoped service. Unlike the server twin, no
/// HttpContext source exists and no middleware-ordering hazard applies — but resolution stays lazy
/// for symmetry and to keep construction free.
/// </para>
/// </summary>
public class WasmActiveUserContext(AuthenticationStateProvider authenticationStateProvider)
    : IActiveUserContext
{
    private ClaimsPrincipal? _principal;

    private ClaimsPrincipal Principal => _principal ??=
        authenticationStateProvider.GetAuthenticationStateAsync().GetAwaiter().GetResult().User;

    public bool IsAuthenticated => Principal.Identity?.IsAuthenticated ?? false;

    public int? UserId =>
        IsAuthenticated && int.TryParse(Principal.FindFirstValue(ClaimTypes.NameIdentifier), out int id)
            ? id
            : null;

    // Anonymous defaults mirror ServerActiveUserContext exactly — the two impls must never drift,
    // or the prerendered (server) and hydrated (WASM) renders of the same page diverge.
    // One difference is deliberate: the server puts a choice saved since the sign-in was read (SavedClaims)
    // before the claim. Nothing in WASM consumes this value, and every HTTP call is answered by the server's.
    public bool ShowMatureContent =>
        IsAuthenticated
        && bool.TryParse(Principal.FindFirstValue(ActiveUserClaimTypes.ShowMatureContent), out bool mature)
        && mature;

    public string Theme => Principal.FindFirstValue(ActiveUserClaimTypes.Theme) ?? "pokemon";

    public bool PrefersAnimatedSprites =>
        !IsAuthenticated
        || !bool.TryParse(Principal.FindFirstValue(ActiveUserClaimTypes.PrefersAnimatedSprites), out bool animated)
        || animated;

    public bool IsModerator => Principal.IsInRole("Moderator");
    public bool IsAdmin => Principal.IsInRole("Admin");

    public Rating MaxRating => ShowMatureContent ? Rating.M : Rating.T;

    // Deliberately constant on WASM (WU-AccessGate; identity-and-authorization.md §"Viewer
    // Consent State"): crawlers never reach the Client host, and anonymous reveals live in the
    // prefs cookie which every HTTP call carries to the SERVER context — nothing in WASM
    // consumes either value (SharedUI never injects this interface). Explicit rather than a
    // hidden interface default so the non-participation is visible here.
    public bool IsVerifiedBot => false;
    public bool SessionEnded => false; // every request carries the cookie, and its 401 tells
    public bool HasAnonRevealed(RevealedEntityType entityType, int entityId) => false;
}
