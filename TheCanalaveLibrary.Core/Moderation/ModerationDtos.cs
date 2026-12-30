namespace TheCanalaveLibrary.Core;

/// <summary>Submitted by a user to report a content item or another user.</summary>
public record SubmitReportRequest(
    ReportedEntityType EntityType,
    long EntityId,
    short ReasonId,
    string? Notes);

/// <summary>Body of <c>POST /api/moderation/groups/{groupId}/assign-admin</c> (owner ruling).</summary>
public record AssignGroupAdminRequest(int TargetUserId, string Notes);

/// <summary>Lookup row for populating the reason dropdown in <c>ReportDialog</c>.</summary>
public record ReportReasonDto(short ReasonId, string ReasonName, string? Description);

/// <summary>A single row in the moderator report queue.</summary>
public record ReportQueueItemDto(
    long ReportId,
    ReportedEntityType EntityType,
    long EntityId,
    /// <summary>Human-readable label resolved from the target entity (title, username, etc.).</summary>
    string TargetLabel,
    /// <summary>Deep-link to the reported entity; null when not navigable (e.g. a deleted item).</summary>
    string? TargetUrl,
    string ReasonName,
    string? Notes,
    ReportStatusEnum Status,
    /// <summary>Username of the reporter; null for anonymous reports.</summary>
    string? ReporterUserName,
    int? ModeratorUserId,
    string? ActionTaken,
    DateTime DateReported,
    DateTime? DateResolved,
    /// <summary>ActiveReportCount on the target entity — used for triage ordering.</summary>
    int TargetActiveReportCount,
    /// <summary>How the account an action on this report lands on stands now; null when there is none.</summary>
    AccountStatusDto? AccountStanding = null,
    /// <summary>That account is an administrator's and the viewer is none: of the account actions only a Ban that
    /// answers the report with a standing ban is open to them.</summary>
    bool AccountOnlyForAdmins = false,
    /// <summary><see cref="Report.ModeratorAction"/>.</summary>
    ModeratorActionType? ModeratorAction = null,
    /// <summary><see cref="Report.SuspendedUntilUtc"/>.</summary>
    DateTime? SuspendedUntilUtc = null);

/// <summary>
/// One user's moderation record for <c>/mod/users/{UserId}</c> — current account standing plus every
/// report this user was answerable for when it was filed.
/// <para><see cref="Reports"/> reads <c>Report.ReportedUserId</c> (owner ruling): reports
/// about the account itself <em>and</em> about content they wrote or messages they sent, every target
/// type, each row carrying its own <see cref="ReportQueueItemDto.EntityType"/>. Moderator-filed actions
/// (warn/suspend/ban, auto-approve, reinstate) appear too. A row whose target has since been deleted is
/// kept and labelled <c>[deleted {type}]</c>. (Until WU-ModerationIntegrity, 2026-09-30, this held only
/// user-targeted reports and the page carried a caveat saying so.)</para>
/// </summary>
public record UserModerationHistoryDto(
    int UserId,
    string Username,
    string? AvatarUrl,
    /// <summary>As it stands now: a suspension past its end is <c>Active</c> (<see cref="AccountStatusDto.Now"/>).</summary>
    AccountStatusEnum AccountStatus,
    /// <summary>Set only while <see cref="AccountStatus"/> is <c>Suspended</c>; UTC.</summary>
    DateTime? SuspendedUntilUtc,
    int ActiveReportCount,
    IReadOnlyList<ReportQueueItemDto> Reports,
    /// <summary>Story-approval trust (WU-StoryLifecycle, owner ruling): moderator approvals recorded for this
    /// author. Monotonic.</summary>
    int ApprovedStorySubmissions = 0,
    /// <summary>Whether the trust waiver is in force (a moderator may revoke/restore it).</summary>
    bool CanAutoApprove = true,
    /// <summary>The viewer's own account: every action of this page is refused on it.</summary>
    bool IsOwnAccount = false,
    /// <summary>The account is an administrator's and the viewer is none: Warn, Suspend and Ban are refused.</summary>
    bool OnlyForAdmins = false);

/// <summary>Pending-approval story row for the /mod/submissions queue.</summary>
public record StorySubmissionQueueItemDto(
    int StoryId,
    string Title,
    string AuthorUserName,
    Rating Rating,
    /// <summary>When the story last entered the queue (<c>Story.SubmittedDate</c>); null only for a
    /// row that predates the column and had no date to carry over.</summary>
    DateTime? SubmittedDate,
    /// <summary>The status the story will move to if approved (set by the author at submission time).</summary>
    StoryStatusEnum PostApprovalStatus,
    bool IsImportedWork);

/// <summary>What a moderator does that leaves a report as its record, stored there
/// (<see cref="Report.ModeratorAction"/>). The two account-action methods of <c>IModerationWriteService</c> take the
/// first three and refuse the others, each of which has a method of its own.</summary>
public enum ModeratorActionType : short
{
    WarnUser = 0,
    SuspendUser = 1,
    BanUser = 2,
    /// <summary>Returns a non-Active user to Active.</summary>
    ReinstateUser = 3,
    RemoveContent = 4,
    RevokeAutoApprove = 5,
    RestoreAutoApprove = 6,
    AssignGroupAdmin = 7,
}
