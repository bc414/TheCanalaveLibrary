using System.Security.Claims;
using Bunit.TestDoubles;

namespace TheCanalaveLibrary.Tests.RazorComponents;

public static class AuthorizationTestSupport
{
    /// <summary>Signs the viewer in as the given user id, carried as the NameIdentifier claim the pages read.</summary>
    public static void SignInAs(this BunitAuthorizationContext auth, int userId) =>
        auth.SetAuthorized($"user-{userId}")
            .SetClaims(new Claim(ClaimTypes.NameIdentifier, userId.ToString()));
}
