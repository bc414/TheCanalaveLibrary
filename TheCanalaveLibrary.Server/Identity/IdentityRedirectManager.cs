using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Identity;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Server;

/// <summary>Public as a test seam (the repo deliberately has no InternalsVisibleTo).</summary>
public sealed class IdentityRedirectManager(NavigationManager navigationManager)
{
    public const string StatusCookieName = "Identity.StatusMessage";

    private static readonly CookieBuilder StatusCookieBuilder = new()
    {
        // A Strict cookie is not sent on a visit that began on another site, as the return from an outside sign-in does.
        SameSite = SameSiteMode.Lax,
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
        if (!SafeUri.TryCreate(uri, out Uri? target, relativeTo: home) || !home.IsBaseOf(target))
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

    /// <inheritdoc cref="PassOn"/>
    public void RedirectToWithStatus(string uri, string message, HttpContext context)
    {
        PassOn(message, context);
        RedirectTo(uri);
    }

    /// <summary>
    /// Answers a stored change of the account, whose message ends in a full stop, by going to <paramref name="uri"/>, or,
    /// where the session was not renewed after it, to the sign-in page, which leads on there: the account pages no longer
    /// take that session.
    /// </summary>
    public void RedirectAfterChange(bool renewed, string uri, string message, HttpContext context)
    {
        if (renewed) RedirectToWithStatus(uri, message, context);
        else RedirectToWithStatus(SignInLink.Href("/" + uri), message + SignInAgain, context);
    }

    /// <summary>Follows what says that a change is stored where the session was not renewed after it.</summary>
    public const string SignInAgain = " Please sign in again to go on.";

    /// <summary>Has the next page's <c>StatusMessage</c> show the message, which repeats nothing the request's address
    /// carries: a link on another site would choose it.</summary>
    public static void PassOn(string message, HttpContext context) =>
        context.Response.Cookies.Append(StatusCookieName, message, StatusCookieBuilder.Build(context));

    private string CurrentPath => navigationManager.ToAbsoluteUri(navigationManager.Uri).GetLeftPart(UriPartial.Path);

    public void RedirectToCurrentPage() => RedirectTo(CurrentPath);

    public void RedirectToCurrentPageWithStatus(string message, HttpContext context)
        => RedirectToWithStatus(CurrentPath, message, context);

    public void RedirectToInvalidUser(UserManager<User> userManager, HttpContext context)
        => RedirectToWithStatus("Account/InvalidUser",
            $"Error: Unable to load user with ID '{userManager.GetUserId(context.User)}'.", context);
}