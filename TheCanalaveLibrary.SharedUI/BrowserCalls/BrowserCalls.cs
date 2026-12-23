using Microsoft.JSInterop;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// Calls to the browser that a circuit may lose, as when the connection drops with the call or its answer on the way.
/// The circuit cancels such a call after a minute, and Blazor drops a cancelled press or load without a word. A call
/// given a CancellationToken has no limit at all, so neither of these takes one. In WebAssembly no call is lost.
/// </summary>
public static class BrowserCalls
{
    /// <summary>One try: a lost call throws <see cref="TimeoutException"/>, a failure like any other, for what a press
    /// can say and the user press again.</summary>
    public static async Task<T> InvokeOnceAsync<T>(this IJSRuntime js, string function, params object?[] args)
    {
        try
        {
            return await js.InvokeAsync<T>(function, args);
        }
        catch (TaskCanceledException ex)
        {
            throw new TimeoutException("The browser did not answer.", ex);
        }
    }

    /// <summary>A lost call is made again until the browser answers, or <paramref name="wanted"/> says that nothing waits
    /// for it any more. The lost part may be the answer alone, so the function has to do no harm when it runs twice.</summary>
    public static async Task<T?> InvokeUntilAnsweredAsync<T>(
        this IJSRuntime js, Func<bool> wanted, string function, params object?[] args)
    {
        do
        {
            try
            {
                return await js.InvokeAsync<T>(function, args);
            }
            catch (TaskCanceledException)
            {
                // Lost a minute ago, and made again.
            }
            catch (JSDisconnectedException ex)
            {
                throw new TaskCanceledException("The circuit is gone, and with it whoever waited for the answer.", ex);
            }
        }
        while (wanted());

        return default;
    }
}
