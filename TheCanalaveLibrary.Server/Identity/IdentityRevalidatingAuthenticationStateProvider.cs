using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Ends a page that runs on the server with its member's session. A circuit is given the sign-in as it opens and never sees
/// the session's cookie, so it checks the security stamp by itself: first when the check of the cookie it was opened with is
/// due, and as often from then on.
/// </summary>
internal sealed class IdentityRevalidatingAuthenticationStateProvider(
    ILoggerFactory loggerFactory,
    IServiceScopeFactory scopeFactory,
    IJSRuntime browser,
    IOptions<IdentityOptions> options,
    IOptions<SecurityStampValidatorOptions> stampCheck,
    IMemoryCache sessions)
    : RevalidatingServerAuthenticationStateProvider(loggerFactory)
{
    // The sign-in that has had its first check. A connection made anew brings another.
    private ClaimsPrincipal? _checked;

    protected override TimeSpan RevalidationInterval
    {
        get
        {
            TimeSpan interval = stampCheck.Value.ValidationInterval;
            // Never waits: this is asked only once a sign-in is set, and that is set as a finished task.
            ClaimsPrincipal signIn = GetAuthenticationStateAsync().GetAwaiter().GetResult().User;
            if (signIn == _checked || !long.TryParse(signIn.FindFirstValue(ApplicationUserClaimsPrincipalFactory.MadeAt), out long madeAt))
                return interval;

            TimeSpan left = DateTimeOffset.FromUnixTimeMilliseconds(madeAt) + interval - DateTimeOffset.UtcNow;
            // Due already where that fell between the page's connection, which the cookie was read for, and its circuit. Not at
            // once, or the check could end the sign-in while it is still being set.
            return left > TimeSpan.Zero ? left : TimeSpan.FromSeconds(1);
        }
    }

    protected override async Task<bool> ValidateAuthenticationStateAsync(
        AuthenticationState authenticationState, CancellationToken cancellationToken)
    {
        _checked = authenticationState.User;
        if (sessions.HasEnded(authenticationState.User)) return false;

        string stamp;
        // Get the user manager from a new scope to ensure it fetches fresh data
        await using (AsyncServiceScope scope = scopeFactory.CreateAsyncScope())
        {
            UserManager<User> userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            if (await userManager.GetUserAsync(authenticationState.User) is not { } user
                || CanalaveSignInManager.StandingRefusal(user) is not null)
                return false;
            stamp = await userManager.GetSecurityStampAsync(user);
        }

        return authenticationState.User.FindFirstValue(options.Value.ClaimsIdentity.SecurityStampClaimType) == stamp
            || await BrowserHoldsAsync(stamp, cancellationToken);
    }

    /// <summary>
    /// Whether the session has the account's new stamp by now, as the one that a new password was set in does. Only the
    /// browser can show it, by the cookie it holds: a copy of the old cookie has pages open too, and those are to end.
    /// </summary>
    private async Task<bool> BrowserHoldsAsync(string stamp, CancellationToken cancellationToken)
    {
        // Answered twice, since the new cookie can still be on its way to the browser. A question is lost when the connection
        // drops, and given up after a minute: by the fourth the circuit is gone, or connected again, which gives it the
        // sign-in the browser has by then and starts the checks anew.
        for (int asked = 0, answered = 0; asked < 4 && answered < 2; asked++)
        {
            if (asked > 0) await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            try
            {
                await using IJSObjectReference answer = await browser.InvokeAsync<IJSObjectReference>(
                    "fetch", SessionStampPath, new { cache = "no-store" });
                if (await answer.InvokeAsync<string>("text") == stamp) return true;
                answered++;
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException or TaskCanceledException)
            {
                // sanctioned-silent: the browser is asked again, and a page that it never answers for ends.
            }
        }
        // A false answer would end the sign-in that has taken this one's place.
        return cancellationToken.IsCancellationRequested;
    }

    /// <summary>Where a browser is told which stamp the session cookie it holds has.</summary>
    public const string SessionStampPath = "/Account/SessionStamp";
}
