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
    /// Logs a caught <paramref name="ex"/> at Error with <paramref name="unexpectedTemplate"/>,
    /// unless it is a typed user-facing exception (expected traffic, translated without a log) or a
    /// <see cref="ServerFaultException"/> (the server logged it at Error when it produced the
    /// envelope; the catch site only shows its trace id).
    /// </summary>
    public static void LogUnexpected(this ILogger logger, Exception ex, string unexpectedTemplate, params object?[] args)
    {
        if (ExceptionPresenter.IsUserFacing(ex) || ex is ServerFaultException) return;
#pragma warning disable CA2254 // every caller passes a literal template, or forwards its caller's literal
        logger.LogError(ex, unexpectedTemplate, args);
#pragma warning restore CA2254
    }
}
