using System.Diagnostics;

namespace TheCanalaveLibrary.Core;

/// <summary>
/// The single exception → user-facing-message mapper (error-handling.md
/// §"Exception-message discipline"). Only typed user-facing exceptions surface their
/// own message; the whole per-feature validation family is matched via its shared
/// <see cref="CanalaveValidationException"/> base rather than one arm per type;
/// BCL exception messages are developer text and are never shown. Everything
/// unexpected maps to <see cref="GenericMessage"/> suffixed with the current trace id, so what
/// the user sees can be joined to what the server logged (logging.md §"Unhandled exceptions").
///
/// A component's catch site logs through SharedUI's <c>CatchSiteLogging</c>, never with its own
/// <see cref="IsUserFacing"/> gate: typed user-facing exceptions are "translate, don't log"
/// (expected traffic), a <see cref="ServerFaultException"/> was logged by the server, and anything
/// else logs at Error — the outermost catcher owns the log, per the no-double-log rule.
/// </summary>
public static class ExceptionPresenter
{
    public const string GenericMessage = "Something went wrong on our end. Please try again.";
    public const string PermissionMessage = "You don't have permission to do that.";
    public const string NotFoundMessage = "That content couldn't be found — it may have been removed.";

    /// <summary>
    /// True when <see cref="GetUserMessages"/> returns a message that fully explains the failure
    /// to the user (typed domain exceptions + the two fixed-text BCL translations). False means
    /// "unexpected": the generic message. <see cref="ServerFaultException"/> is deliberately
    /// excluded even though it carries a server-produced trace id: it IS the generic-message path.
    /// The server already logged it at Error when it produced the envelope, so
    /// <c>CatchSiteLogging.LogUnexpected</c> does not log it again.
    /// </summary>
    public static bool IsUserFacing(Exception ex) => ex
        is CanalaveValidationException
        or VouchLimitException
        or ContentRatingExceededException
        or MessagingPermissionException
        or WriteRateLimitExceededException
        or SessionExpiredException
        or UnansweredCreateException
        or UnauthorizedAccessException
        or KeyNotFoundException;

    /// <summary>User-facing message list for inline display (e.g. a form's InlineAlert).</summary>
    public static IReadOnlyList<string> GetUserMessages(Exception ex) => ex switch
    {
        // The validation family — one base, each instance carries its own
        // user-written error list.
        CanalaveValidationException e => e.Errors,

        // Single-message typed exceptions whose Message is deliberately user-ready.
        VouchLimitException or ContentRatingExceededException
            or MessagingPermissionException or WriteRateLimitExceededException
            or SessionExpiredException or UnansweredCreateException => [ex.Message],

        // BCL types the write services use by documented convention — fixed friendly text;
        // their actual Message may be framework-generated developer text.
        UnauthorizedAccessException => [PermissionMessage],
        KeyNotFoundException => [NotFoundMessage],

        // The server already logged this at Error when it produced the envelope — present with
        // ITS trace id (correct under both InteractiveServer and the WASM hop), never re-log.
        ServerFaultException e => [WithErrorId(GenericMessage, e.TraceId)],

        _ => [WithErrorId(GenericMessage)],
    };

    /// <summary>Single-string convenience for surfaces holding one error field.</summary>
    public static string GetUserMessage(Exception ex) => string.Join(" ", GetUserMessages(ex));

    /// <summary>
    /// What is said of a create before its failure's message: that it was not <paramref name="done"/> ("sent", "saved"),
    /// or that it may have been, where no answer to it came back.
    /// </summary>
    public static string WasNot(Exception ex, string done) =>
        ex is UnansweredCreateException ? $"may have been {done}" : $"was not {done}";

    /// <summary>
    /// Appends a trace id so a user-reported generic error can be found in the logs. Prefers
    /// <paramref name="explicitId"/> — the server-produced id off a <see cref="ServerFaultException"/>
    /// envelope, correct under the WASM hop where there is no ambient <see cref="Activity"/> — and
    /// falls back to <see cref="Activity.Current"/> (correct for the InteractiveServer in-process
    /// path, where the exception was never carried across HTTP). Neither present (unit tests,
    /// unsampled) → the plain message.
    /// </summary>
    public static string WithErrorId(string message, string? explicitId = null)
    {
        string? traceId = explicitId ?? Activity.Current?.TraceId.ToString();
        return traceId is null ? message : $"{message} (Error ID: {traceId})";
    }
}
