using System.Security.Claims;

namespace TheCanalaveLibrary.SharedUI;

public static class ClaimsPrincipalExtensions
{
    /// <summary>The viewer's user id from the AuthenticationState cascade's principal; null when
    /// anonymous or the claim is not an int.</summary>
    public static int? GetUserId(this ClaimsPrincipal user) =>
        int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out int id) ? id : null;
}
