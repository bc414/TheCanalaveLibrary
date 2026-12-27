using System.Security.Claims;
using Microsoft.Extensions.Caching.Memory;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// The sessions that were logged out, or whose browser another member has signed in with since. The browser drops the cookie
/// then, but a page it has open on a circuit was given the sign-in before and never sees the cookie, so the page asks here
/// (<see cref="ServerActiveUserContext"/>, <see cref="IdentityRevalidatingAuthenticationStateProvider"/>). The cookie's own
/// check asks too, for one that is still sent. The account's stamp cannot tell: a new one would end the member's other sessions.
///
/// <para>shortcut: kept in this process until it stops, some hundred bytes for each, move them to a shared store with a
/// second web node.</para>
/// </summary>
internal static class EndedSessions
{
    private const string SessionId = "canalave:session";

    /// <summary>The claim that tells which session a sign-in is of: <paramref name="session"/>'s, for claims that are made
    /// anew for it, or a new one.</summary>
    public static Claim IdOf(ClaimsPrincipal? session) =>
        new(SessionId, session?.FindFirstValue(SessionId) ?? Guid.NewGuid().ToString("N"));

    /// <summary>Never forgotten: a page can lie open for any time before something is pressed on it.</summary>
    public static void End(this IMemoryCache sessions, ClaimsPrincipal session)
    {
        if (session.FindFirstValue(SessionId) is { } id) sessions.Set(id, true);
    }

    public static bool HasEnded(this IMemoryCache sessions, ClaimsPrincipal? session) =>
        session?.FindFirstValue(SessionId) is { } id && sessions.TryGetValue(id, out _);
}
