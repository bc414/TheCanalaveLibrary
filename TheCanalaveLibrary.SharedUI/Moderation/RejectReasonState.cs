using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// One <see cref="ModSubmissionsPage"/> queue's inline reject panel (<see cref="RejectReasonPanel"/>):
/// the row it is open on, the typed reason, and the panel's error. The error and its session flag
/// change together, through <see cref="SetError"/>, so the panel never offers Sign in beside a
/// message the session did not cause. The host makes the service call.
/// </summary>
public sealed class RejectReasonState
{
    public int? RejectingId { get; private set; }
    public string? Reason { get; set; }
    public string? Error { get; private set; }
    public bool ErrorIsSessionExpired { get; private set; }

    /// <summary>Opens the panel on <paramref name="id"/>, empty.</summary>
    public void Open(int id)
    {
        Cancel();
        RejectingId = id;
    }

    /// <summary>Closes the panel and forgets its reason and error.</summary>
    public void Cancel()
    {
        RejectingId = null;
        Reason = null;
        SetError(null);
    }

    public void SetError(string? message, Exception? cause = null)
    {
        Error = message;
        ErrorIsSessionExpired = cause is SessionExpiredException;
    }

    /// <summary>The required-reason guard: false, with its message shown, when the reason is blank.</summary>
    public bool HasReason()
    {
        if (!string.IsNullOrWhiteSpace(Reason)) return true;
        SetError("A rejection reason is required.");
        return false;
    }
}
