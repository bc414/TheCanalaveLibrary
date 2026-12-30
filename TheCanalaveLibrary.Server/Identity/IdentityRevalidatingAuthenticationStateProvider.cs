using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Ends a page that runs on the server with its member's session. A circuit is given the sign-in as it opens and never sees
/// the session's cookie, so it checks by itself that the account still lets the member in and that the browser still holds
/// their session: first when the check of the cookie it was opened with is due, and as often from then on.
/// </summary>
internal sealed class IdentityRevalidatingAuthenticationStateProvider(
    ILoggerFactory loggerFactory,
    ILogger<IdentityRevalidatingAuthenticationStateProvider> logger,
    IServiceScopeFactory scopeFactory,
    IJSRuntime browser,
    IOptions<IdentityOptions> options,
    IOptions<SecurityStampValidatorOptions> stampCheck,
    IMemoryCache sessions,
    IDataProtectionProvider dataProtection)
    : RevalidatingServerAuthenticationStateProvider(loggerFactory)
{
    // Longer waits are the database's own: it tries for about a minute before it gives up.
    private static readonly TimeSpan UntilAskedAgain = TimeSpan.FromSeconds(10);

    // The sign-in that has had its first check. A connection made anew brings another, as does TakeUpAsync.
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
        bool holds = await StampAsync(authenticationState.User, cancellationToken) is { } stamp
            && (await BrowserHoldsAsync(stamp, cancellationToken)
                // It could not say. Whoever keeps the answer back could give a false one, so a page opened with this very stamp stays.
                ?? authenticationState.User.FindFirstValue(options.Value.ClaimsIdentity.SecurityStampClaimType) == stamp);
        // A false answer would end the sign-in that has taken this one's place.
        return holds || cancellationToken.IsCancellationRequested;
    }

    /// <summary>
    /// The account's present stamp, or null where the session has ended or the account lets the member in no more. Asked for
    /// until the account can be read: the framework signs the page out for any failure of its check, and what is typed there
    /// goes with it.
    /// </summary>
    private async Task<string?> StampAsync(ClaimsPrincipal signIn, CancellationToken cancellationToken)
    {
        while (!sessions.HasEnded(signIn))
        {
            try
            {
                // Get the user manager from a new scope to ensure it fetches fresh data
                await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                UserManager<User> userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
                return await userManager.GetUserAsync(signIn) is { } user && CanalaveSignInManager.StandingRefusal(user) is null
                    ? await userManager.GetSecurityStampAsync(user)
                    : null;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "The account of user {UserId} could not be read to check an open page's session",
                    signIn.FindFirstValue(options.Value.ClaimsIdentity.UserIdClaimType));
            }

            // Where another sign-in has taken this one's place, this throws what ends the check without ending that one.
            await Task.Delay(UntilAskedAgain, cancellationToken);
        }

        return null;
    }

    /// <summary>
    /// Whether the browser holds a session of the member's with the account's stamp, or null where it cannot say. Only the
    /// browser can show it, by its cookie: nothing tells the site that this was cleared or has run out. Where the stamp is
    /// new, the session that a new password was set in has it, and a copy of the old cookie, which has pages open too, has not.
    /// </summary>
    private Task<bool?> BrowserHoldsAsync(string stamp, CancellationToken cancellationToken) =>
        BrowserAnswersAsync(SessionStampPath, answer => Task.FromResult(answer == stamp), cancellationToken);

    /// <summary>
    /// Has a page whose session has ended go on with the sign-in that its browser holds by now, where that is the same
    /// member's. The browser gives back that sign-in itself, sealed by the site for this one question: the stamp alone, which
    /// a log-out leaves as it was, is known to whoever has the page, and what was sealed for an earlier question may be of a
    /// session that has gone since.
    /// </summary>
    public async Task TakeUpAsync(int userId, CancellationToken closed)
    {
        if (!await HasEndedAsync()) return;

        string question = Guid.NewGuid().ToString("N");
        ClaimsPrincipal? held = null;
        await BrowserAnswersAsync($"{SessionStampPath}?question={question}", async answer =>
        {
            if (SealedAnswers(dataProtection).Unprotect(answer, question)?.Principal is not { } session
                || session.GetUserId() != userId
                || await StampAsync(session, closed) is not { } stamp
                || session.FindFirstValue(options.Value.ClaimsIdentity.SecurityStampClaimType) != stamp) return false;
            held = session;
            return true;
        }, closed);

        // A connection made anew meanwhile has brought another.
        if (held is not null && await HasEndedAsync() && !closed.IsCancellationRequested)
            SetAuthenticationState(Task.FromResult(new AuthenticationState(held)));
    }

    private async Task<bool> HasEndedAsync() =>
        (await GetAuthenticationStateAsync()).User is var signIn
        && (signIn.Identity?.IsAuthenticated is not true || sessions.HasEnded(signIn));

    /// <summary>Whether what the browser is given at <paramref name="path"/> is <paramref name="right"/>, or null where it
    /// cannot say.</summary>
    private async Task<bool?> BrowserAnswersAsync(string path, Func<string, Task<bool>> right, CancellationToken cancellationToken)
    {
        // Answered twice, since the new cookie can still be on its way to the browser. A question is lost when the connection
        // drops, and given up after a minute: by the fourth the circuit is gone, or connected again, which gives it the
        // sign-in the browser has by then and starts the checks anew.
        for (int asked = 0, answered = 0; asked < 4; asked++)
        {
            if (asked > 0) await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            try
            {
                await using IJSObjectReference answer = await browser.InvokeAsync<IJSObjectReference>(
                    "fetch", path, new { cache = "no-store" });
                if (!await answer.GetValueAsync<bool>("ok")) continue; // an error's text, not the browser's session
                if (await right(await answer.InvokeAsync<string>("text"))) return true;
                if (++answered == 2) return false;
            }
            catch (Exception)
            {
                // sanctioned-silent: the browser is asked again, and the caller decides for one that never answers. It can fail in
                // any way, a page still being prerendered having none yet and whoever has the page being able to change its fetch.
            }
        }
        return null;
    }

    /// <summary>Where a browser is told which stamp the session cookie it holds has, or, for a page's `question`, given the
    /// sign-in in it, sealed.</summary>
    public const string SessionStampPath = "/Account/SessionStamp";

    /// <summary>Whether an open page can send this with nobody there: its question about the session, its circuit's connection,
    /// which Blazor makes anew by itself, or what it needs to be drawn, as it is anew after that. A page that somebody uses
    /// asks with `used` (ReconnectModal).</summary>
    public static bool IsSentByAnOpenPageItself(HttpRequest request) =>
        request.Path.StartsWithSegments("/_blazor")
        || (request.Path == SessionStampPath && !request.Query.ContainsKey("used"))
        // An image, a font, a script. The browser says so itself, and the address does not: a missing image is no file's.
        // The others are a page that is loaded, what a script asks for, and a browser too old to say.
        || request.Headers["Sec-Fetch-Dest"].ToString() is not ("document" or "empty" or "");

    /// <summary>Its purpose is not the cookie's own, so what a page's script can read here never passes for a cookie.</summary>
    public static TicketDataFormat SealedAnswers(IDataProtectionProvider dataProtection) =>
        new(dataProtection.CreateProtector(typeof(IdentityRevalidatingAuthenticationStateProvider).FullName!));
}
