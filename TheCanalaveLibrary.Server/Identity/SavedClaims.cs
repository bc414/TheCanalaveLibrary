using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// The settings that a sign-in carries a copy of (<see cref="ApplicationUserClaimsPrincipalFactory"/>), for each member who
/// has saved one of them since the site started. A save cannot renew the sign-in itself: on a circuit there is no response
/// to put the cookie in. So the write has them read here, <see cref="RenewedSignIns.UseRenewedSignIns"/> renews each of the
/// member's sessions, in whatever browser, at its next request, and a circuit, which is given no new sign-in by a save,
/// asks here (<see cref="ServerActiveUserContext"/>). Nothing kept here runs out: a tab can lie idle for any time before it asks.
/// </summary>
public sealed class SavedClaims(ILogger<SavedClaims> logger)
{
    /// <summary>Kept beside what an earlier save left where the account could not be read: a claim that no sign-in has, so
    /// each of the member's sessions asks again at its next request.</summary>
    private const string Unread = "unread";

    private readonly ConcurrentDictionary<int, Dictionary<string, string>> _kept = new();

    /// <summary>Those settings as the account has them now, each under its claim's name; none where the account is gone.</summary>
    public static async Task<Dictionary<string, string>> ReadAsync(ApplicationDbContext writeDb, int userId)
    {
        var account = await writeDb.Users.Where(u => u.Id == userId)
            .Select(u => new { u.ShowMatureContent, u.Theme.Slug, u.PrefersAnimatedSprites })
            .SingleOrDefaultAsync();
        return account is null ? new() : new()
        {
            [ActiveUserClaimTypes.ShowMatureContent] = account.ShowMatureContent.ToString(),
            // Not the name: the claim is a segment of the sprites' addresses.
            [ActiveUserClaimTypes.Theme] = account.Slug,
            [ActiveUserClaimTypes.PrefersAnimatedSprites] = account.PrefersAnimatedSprites.ToString(),
        };
    }

    /// <summary>
    /// Called once a write to one of them is committed. The account is read, and read again where another save was kept
    /// meanwhile, so of two saves at once the one that the account has is kept, whichever comes here last. A read that fails
    /// is logged and goes no further, since the write is stored and must not be answered as refused.
    /// </summary>
    public async Task KeepAsync(ApplicationDbContext writeDb, int userId)
    {
        try
        {
            Dictionary<string, string>? before;
            Dictionary<string, string> now;
            do
            {
                before = _kept.GetValueOrDefault(userId);
                now = await ReadAsync(writeDb, userId);
            }
            // Compared by instance, so a save kept meanwhile counts though it says the same as the one before.
            while (before is null ? !_kept.TryAdd(userId, now) : !_kept.TryUpdate(userId, now, before));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The settings that user {UserId}'s sign-ins carry could not be read after a save of them", userId);
            _kept.AddOrUpdate(userId, _ => new() { [Unread] = "" }, (_, kept) => new(kept) { [Unread] = "" });
        }
    }

    public string? Find(int userId, string claimType) => _kept.GetValueOrDefault(userId)?.GetValueOrDefault(claimType);

    /// <summary>Whether <paramref name="signIn"/> carries another value than the one kept for its member.</summary>
    public bool Outdates(ClaimsPrincipal signIn) =>
        signIn.GetUserId() is int userId
        && _kept.GetValueOrDefault(userId) is { } kept
        && kept.Any(claim => claim.Value != signIn.FindFirstValue(claim.Key));

    /// <summary>Forgets every member. Test isolation only — never called in production.</summary>
    public void Clear() => _kept.Clear();
}

public static class RenewedSignIns
{
    /// <summary>
    /// Renews a session whose member has saved one of those settings since. After UseAuthentication: the renewal sets the
    /// request's own user too, so the page asked for goes by it already. One that may not be renewed, a suspended member's
    /// or one a new password has ended, stays as it is (<see cref="CanalaveSignInManager.RefreshSignInAsync"/>), and so does
    /// one whose renewal fails: the page asked for is answered with the session it came with.
    /// </summary>
    public static IApplicationBuilder UseRenewedSignIns(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        SavedClaims saved = http.RequestServices.GetRequiredService<SavedClaims>();
        ClaimsPrincipal session = http.User;
        if (saved.Outdates(session))
        {
            try
            {
                SignInManager<User> signIn = http.RequestServices.GetRequiredService<SignInManager<User>>();
                if (await signIn.UserManager.GetUserAsync(session) is { } user)
                {
                    // It can be the session that is right: another node has stored a later save.
                    await saved.KeepAsync(http.RequestServices.GetRequiredService<ApplicationDbContext>(), user.Id);
                    await signIn.RefreshSignInAsync(user);
                }
            }
            // The save is stored, and the next request tries again.
            catch (Exception ex)
            {
                http.RequestServices.GetRequiredService<ILogger<SavedClaims>>().LogWarning(
                    ex, "The session of user {UserId} could not be renewed after a save of a setting it carries", session.GetUserId());
            }

            // The new cookie forbids caches to store the answer, and an endpoint's own cache header would replace that.
            if (http.User != session)
                http.Response.OnStarting(() =>
                {
                    http.Response.Headers.CacheControl = "no-cache,no-store";
                    return Task.CompletedTask;
                });
        }

        await next(http);
    });
}
