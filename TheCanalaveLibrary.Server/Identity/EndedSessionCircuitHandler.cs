using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.Extensions.Caching.Memory;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Once its browser has logged out in another tab, signs an open page out as whoever is there goes on to another, which then
/// asks them to sign in where it needs that. Not at once, though <see cref="ServerActiveUserContext"/> has the page's services
/// refuse from the log-out on: what is typed in it stays on screen, until the page's next stamp check at the latest.
/// Once the same member signs in again in that browser, the page goes on with that sign-in, however its session has ended.
/// </summary>
public sealed class EndedSessionCircuitHandler(
    AuthenticationStateProvider signIn, IActiveUserContext viewer, NavigationManager navigation, IMemoryCache sessions,
    SignInsMade signIns, ILogger<EndedSessionCircuitHandler> logger) : CircuitHandler
{
    private readonly CancellationTokenSource _closed = new();

    // The last one the page was signed in as: once it is signed out, its sign-in no longer says.
    private int? _member;

    public override async Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        (viewer as ServerActiveUserContext)?.FollowCircuit();
        _member = (await signIn.GetAuthenticationStateAsync()).User.GetUserId();
        signIn.AuthenticationStateChanged += async state => _member = (await state).User.GetUserId() ?? _member;
        signIns.Made += TakeUp;
        navigation.LocationChanged += async (_, _) =>
        {
            if (sessions.HasEnded((await signIn.GetAuthenticationStateAsync()).User))
                ((IHostEnvironmentAuthenticationStateProvider)signIn).SetAuthenticationState(
                    Task.FromResult(new AuthenticationState(new(new ClaimsIdentity()))));
        };
    }

    public override Task OnCircuitClosedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        signIns.Made -= TakeUp;
        _closed.Cancel();
        return Task.CompletedTask;
    }

    private async void TakeUp(int userId)
    {
        if (userId != _member) return;
        try
        {
            await ((IdentityRevalidatingAuthenticationStateProvider)signIn).TakeUpAsync(userId, _closed.Token);
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
            // sanctioned-silent: the page is gone.
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "An open page of user {UserId} could not be given their new sign-in", userId);
        }
    }
}
