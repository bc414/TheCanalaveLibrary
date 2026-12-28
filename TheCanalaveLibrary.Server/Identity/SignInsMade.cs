namespace TheCanalaveLibrary.Server;

/// <summary>
/// Tells the open pages on circuits that a member's browser has been sent a session cookie: one whose session has ended asks
/// its own browser whether it was that one (<see cref="EndedSessionCircuitHandler"/>).
///
/// <para>shortcut: tells the circuits of this process alone, move it to a shared channel with a second web node.</para>
/// </summary>
public sealed class SignInsMade
{
    /// <summary>With the member's id.</summary>
    public event Action<int>? Made;

    /// <summary>Tells of the cookie in <paramref name="response"/> once that has been sent.</summary>
    public void Tell(HttpResponse response, int userId) => response.OnCompleted(() =>
    {
        Made?.Invoke(userId);
        return Task.CompletedTask;
    });

    public void Clear() => Made = null;
}
