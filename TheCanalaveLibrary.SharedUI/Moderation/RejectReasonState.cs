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

    /// <summary>Counts the openings, each of which has a box of its own: pressed again on its row, Reject opens the panel on what
    /// the row shows by then, which the reason typed so far may not be about.</summary>
    public int Openings { get; private set; }

    public string? Reason { get; set; }

    /// <summary>The open panel's, through which the host sends the reason.</summary>
    public KeptBox ReasonBox { get; set; } = null!;

    public string? Error { get; private set; }
    public bool ErrorIsSessionExpired { get; private set; }

    /// <summary>Opens the panel on <paramref name="id"/>, empty but for what the tab keeps for it.</summary>
    public void Open(int id)
    {
        Cancel();
        Openings++;
        RejectingId = id;
    }

    /// <summary><see cref="Cancel"/> where the moderator wants the reason no more, which the tab forgets too.</summary>
    public void GiveUp()
    {
        ReasonBox.Drop();
        Cancel();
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
