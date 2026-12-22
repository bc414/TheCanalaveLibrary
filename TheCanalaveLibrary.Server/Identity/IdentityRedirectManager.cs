using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Identity;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>Public as a test seam (the repo deliberately has no InternalsVisibleTo).</summary>
public sealed class IdentityRedirectManager(NavigationManager navigationManager)
{
    public const string StatusCookieName = "Identity.StatusMessage";

    private static readonly CookieBuilder StatusCookieBuilder = new()
    {
        SameSite = SameSiteMode.Strict,
        HttpOnly = true,
        IsEssential = true,
        MaxAge = TimeSpan.FromSeconds(5),
    };

    /// <summary>
    /// Goes to an address inside the site, and home for any other: the sign-in pages pass their query's
    /// ReturnUrl as it came. It is the resolved address that is checked, the one the browser is sent, since
    /// <c>//host</c> is a well-formed relative address that leads to another site.
    /// </summary>
    public void RedirectTo(string? uri)
    {
        Uri home = new(navigationManager.BaseUri);
        Uri? target = null;
        try
        {
            Uri.TryCreate(home, uri, out target);
        }
        catch (IndexOutOfRangeException)
        {
            // sanctioned-silent: the framework throws, where it should answer false, for a \\ or file: address
            // whose host is only a text-direction mark (U+202E). It leads nowhere, so it goes home as well.
        }

        if (target is null || !home.IsBaseOf(target))
        {
            target = home;
        }

        navigationManager.NavigateTo(target.AbsoluteUri);
    }

    public void RedirectTo(string uri, Dictionary<string, object?> queryParameters)
    {
        var uriWithoutQuery = navigationManager.ToAbsoluteUri(uri).GetLeftPart(UriPartial.Path);
        var newUri = navigationManager.GetUriWithQueryParameters(uriWithoutQuery, queryParameters);
        RedirectTo(newUri);
    }

    public void RedirectToWithStatus(string uri, string message, HttpContext context)
    {
        context.Response.Cookies.Append(StatusCookieName, message, StatusCookieBuilder.Build(context));
        RedirectTo(uri);
    }

    private string CurrentPath => navigationManager.ToAbsoluteUri(navigationManager.Uri).GetLeftPart(UriPartial.Path);

    public void RedirectToCurrentPage() => RedirectTo(CurrentPath);

    public void RedirectToCurrentPageWithStatus(string message, HttpContext context)
        => RedirectToWithStatus(CurrentPath, message, context);

    public void RedirectToInvalidUser(UserManager<User> userManager, HttpContext context)
        => RedirectToWithStatus("Account/InvalidUser",
            $"Error: Unable to load user with ID '{userManager.GetUserId(context.User)}'.", context);
}