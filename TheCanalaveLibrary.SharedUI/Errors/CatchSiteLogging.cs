using Microsoft.Extensions.Logging;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>The catch-site half of the exception-message discipline, shared by components.</summary>
public static class CatchSiteLogging
{
    /// <summary>
    /// The message to show for a caught <paramref name="ex"/>, logged as
    /// <see cref="LogUnexpected"/> says. Raw <c>ex.Message</c> never reaches the UI.
    /// </summary>
    public static string UserMessageFor(this ILogger logger, Exception ex, string unexpectedTemplate, params object?[] args)
    {
        logger.LogUnexpected(ex, unexpectedTemplate, args);
        return ExceptionPresenter.GetUserMessage(ex);
    }

    /// <summary>
    /// <see cref="UserMessageFor"/> for a reload that failed after an action, accepted or refused. The generic message
    /// says to try again, which here would read as the action, so this one says to reload the page.
    /// </summary>
    public static string ReloadMessageFor(this ILogger logger, Exception ex, string unexpectedTemplate, params object?[] args) =>
        logger.UserMessageFor(ex, unexpectedTemplate, args).Replace(ExceptionPresenter.GenericMessage,
            "Something went wrong on our end. Reload the page to bring it up to date.");

    /// <summary>
    /// Logs a caught <paramref name="ex"/> at Error with <paramref name="unexpectedTemplate"/>,
    /// unless it is a typed user-facing exception (expected traffic, translated without a log) or a
    /// <see cref="ServerFaultException"/> (the server logged it at Error when it produced the
    /// envelope; the catch site only shows its trace id).
    /// </summary>
    public static void LogUnexpected(this ILogger logger, Exception ex, string unexpectedTemplate, params object?[] args)
    {
        if (ExceptionPresenter.IsUserFacing(ex) || ex is ServerFaultException) return;
#pragma warning disable CA2254 // every caller passes a literal template, forwards its caller's, or puts one into its own
        logger.LogError(ex, unexpectedTemplate, args);
#pragma warning restore CA2254
    }

    /// <summary>
    /// Logs a caught <paramref name="ex"/> that is shown to no one, because what it was about has left the screen:
    /// a refusal, which <see cref="LogUnexpected"/> leaves to the message shown for it, as a Warning, and anything
    /// else as that says.
    /// </summary>
    public static void LogUnshown(this ILogger logger, Exception ex, string template, params object?[] args)
    {
#pragma warning disable CA2254 // as above
        if (ExceptionPresenter.IsUserFacing(ex)) logger.LogWarning(ex, template, args);
#pragma warning restore CA2254
        else logger.LogUnexpected(ex, template, args);
    }

    /// <summary>
    /// Awaits a <paramref name="load"/> that has just counted itself in what <paramref name="loads"/> reads. A
    /// failure that comes once a later load has begun is logged as <see cref="LogUnshown"/> says and dropped,
    /// like any other answer the component has moved on from: thrown, it would reach the error boundary around
    /// what the component shows by then.
    /// </summary>
    public static async Task UnlessOvertaken(this Task load, Func<int> loads, ILogger logger)
    {
        int own = loads();
        try
        {
            await load;
        }
        catch (Exception ex) when (loads() != own)
        {
            logger.LogUnshown(ex, "A load failed after a later one had begun");
        }
    }
}
