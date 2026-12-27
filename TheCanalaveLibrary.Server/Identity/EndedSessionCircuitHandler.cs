using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.Extensions.Caching.Memory;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Once its browser has logged out in another tab, signs an open page out as whoever is there goes on to another, which then
/// asks them to sign in where it needs that. Not at once, though <see cref="ServerActiveUserContext"/> has the page's services
/// refuse from the log-out on: what is typed in it stays on screen, until the page's next stamp check at the latest.
/// </summary>
public sealed class EndedSessionCircuitHandler(
    AuthenticationStateProvider signIn, NavigationManager navigation, IMemoryCache sessions) : CircuitHandler
{
    public override Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        navigation.LocationChanged += async (_, _) =>
        {
            if (sessions.HasEnded((await signIn.GetAuthenticationStateAsync()).User))
                ((IHostEnvironmentAuthenticationStateProvider)signIn).SetAuthenticationState(
                    Task.FromResult(new AuthenticationState(new(new ClaimsIdentity()))));
        };
        return Task.CompletedTask;
    }
}
