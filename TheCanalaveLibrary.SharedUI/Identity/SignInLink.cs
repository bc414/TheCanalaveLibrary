using Microsoft.AspNetCore.Components;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>The sign-in page's href, carrying the path to come back to as its ReturnUrl.</summary>
public static class SignInLink
{
    public static string Href(string returnPath) =>
        $"/Account/Login?ReturnUrl={Uri.EscapeDataString(returnPath)}";

    /// <summary>The sign-in href that comes back to the current page.</summary>
    public static string SignInHref(this NavigationManager nav) =>
        Href("/" + nav.ToBaseRelativePath(nav.Uri));
}
