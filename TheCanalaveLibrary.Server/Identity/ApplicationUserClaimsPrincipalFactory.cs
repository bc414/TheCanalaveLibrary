using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Bakes the hot <see cref="User"/> columns <see cref="IActiveUserContext"/> needs
/// (<see cref="User.ShowMatureContent"/>, theme slug, <see cref="User.PrefersAnimatedSprites"/>) into the
/// auth cookie's claims at sign-in — settled WU12. This is what lets <c>ServerActiveUserContext</c> read
/// purely from claims with zero DbContext dependency, avoiding a circular dependency with the
/// DbContexts: both take <see cref="IActiveUserContext"/> in their constructor, and
/// <c>ReadOnlyApplicationDbContext</c>'s content-rating query filter closes over it. Role claims (<c>IsModerator</c>/<c>IsAdmin</c>) need no custom
/// work — they already come for free from the base <see cref="UserClaimsPrincipalFactory{TUser,TRole}"/>
/// once roles are configured (<c>.AddRoles&lt;ApplicationRole&gt;()</c> in Program.cs).
/// </summary>
/// <remarks>
/// Each of the three is a copy: a write that changes what one is made from calls <see cref="SavedClaims.KeepAsync"/>, which
/// has the member's sessions renewed at their next request. The account's standing has no claim: its banner reads it live
/// (<c>identity-and-authorization.md</c> §"Account Status Is Display-Only, Read Live").
/// </remarks>
public class ApplicationUserClaimsPrincipalFactory(
    UserManager<User> userManager,
    RoleManager<ApplicationRole> roleManager,
    IOptions<IdentityOptions> options,
    ApplicationDbContext writeDb)
    : UserClaimsPrincipalFactory<User, ApplicationRole>(userManager, roleManager, options)
{
    /// <summary>
    /// When the claims were made, in Unix milliseconds. Every stamp check that a session's cookie passes makes them anew, so
    /// this says how long ago the last one was, to a circuit, which sees the claims and not the cookie.
    /// </summary>
    public const string MadeAt = "canalave:made_at";

    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(User user)
    {
        ClaimsIdentity identity = await base.GenerateClaimsAsync(user);

        // Not from user, which this request may have read before the save that it renews the session for.
        foreach ((string type, string value) in await SavedClaims.ReadAsync(writeDb, user.Id))
            identity.AddClaim(new Claim(type, value));
        identity.AddClaim(new Claim(MadeAt, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString()));

        return identity;
    }
}
