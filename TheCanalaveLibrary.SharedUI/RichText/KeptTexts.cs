using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>The text that an editor or a plain box opened with, as the browser tab kept it (<see cref="EditorView.KeepAs"/>,
/// <see cref="KeptBox"/>).</summary>
/// <param name="Sent">It was sent and no answer came, so it may have been stored.</param>
/// <param name="Newer">The text that the site has is no longer the one it was begun on.</param>
/// <param name="Beside">What stood beside it (<see cref="EditorView.KeepBeside"/>), null where nothing there was changed.</param>
/// <param name="BesideOf">What the site had there as that was begun.</param>
public sealed record KeptText(bool Sent, bool Newer, string? Beside, string? BesideOf);

/// <summary>What becomes of a text that the browser tab keeps, told to the browser by the host that sends it or gives it up.
/// Nobody waits for these calls: what the host does does not hang on them.</summary>
public static class KeptTexts
{
    /// <summary>Awaits <paramref name="sending"/>, and has the browser know of it: a stored text is not in its box again once
    /// that is opened next, a refused one is, and one that got no answer is with a word that it may have been sent.</summary>
    /// <param name="stored">Whether the site has stored the text, where an accepted send can leave it out.</param>
    public static async Task UntilSentAsync(
        IJSRuntime js, ILogger logger, string keptAs, string html, Task sending, Func<bool>? stored = null)
    {
        bool? sent = false;
        _ = TellAsync(logger, js.InvokeVoidAsync("canalaveEditor.sending", keptAs, html).AsTask());
        try
        {
            await sending;
            sent = stored is null || stored();
        }
        catch (UnansweredCreateException)
        {
            sent = null;
            throw;
        }
        finally
        {
            _ = TellAsync(logger, js.InvokeUntilAnsweredAsync<IJSVoidResult>(() => true, "canalaveEditor.answered", keptAs, html, sent));
        }
    }

    /// <summary>For a Cancel, which gives the text up.</summary>
    public static void Drop(IJSRuntime js, ILogger logger, string keptAs) =>
        _ = TellAsync(logger, js.InvokeVoidAsync("canalaveEditor.store", keptAs).AsTask());

    private static async Task TellAsync(ILogger logger, Task call)
    {
        try { await call; }
        catch (Exception ex) when (ex is JSDisconnectedException or TaskCanceledException or ObjectDisposedException)
        {
            // Expected as the page goes with its circuit, and where a call that is not made again is lost: the tab then has the text still.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Telling the browser what became of a text it keeps failed unexpectedly");
        }
    }
}
