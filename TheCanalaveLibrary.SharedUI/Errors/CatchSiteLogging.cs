using Microsoft.Extensions.Logging;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>The catch-site half of the exception-message discipline, shared by components.</summary>
public static class CatchSiteLogging
{
    /// <summary>
    /// The message to show for a caught <paramref name="ex"/>. A typed user-facing exception
    /// translates without a log (expected traffic); anything else logs at Error with
    /// <paramref name="unexpectedTemplate"/> before the generic message. Raw <c>ex.Message</c>
    /// never reaches the UI.
    /// </summary>
    public static string UserMessageFor(this ILogger logger, Exception ex, string unexpectedTemplate, params object?[] args)
    {
        if (!ExceptionPresenter.IsUserFacing(ex))
        {
#pragma warning disable CA2254 // every caller passes a literal template
            logger.LogError(ex, unexpectedTemplate, args);
#pragma warning restore CA2254
        }
        return ExceptionPresenter.GetUserMessage(ex);
    }
}
