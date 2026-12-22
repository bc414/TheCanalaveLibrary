namespace TheCanalaveLibrary.Core;

/// <summary>
/// The lengths of the columns that hold a report's and a moderator's text: the entities and the writes'
/// checks read them here.
/// </summary>
public static class ModerationConstants
{
    /// <summary><see cref="Report.Notes"/>.</summary>
    public const int MaxReportNotesLength = 2048;

    /// <summary><see cref="Report.ActionTaken"/> and every <see cref="IModeratableContent.TakedownReason"/>:
    /// a removal stores its one reason in both.</summary>
    public const int MaxReasonLength = 1024;
}
