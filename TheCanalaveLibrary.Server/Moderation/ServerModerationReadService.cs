using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side read implementation of <see cref="IModerationReadService"/> (plus the ungated
/// <see cref="GetReportReasonsAsync"/>, which the write class exposes as part of
/// <see cref="IReportSubmissionService"/>). Uses <see cref="ReadOnlyApplicationDbContext"/>
/// (no-tracking).
///
/// <para><b>Role gate (owner ruling).</b> Every moderator-only read opens with the shared
/// <c>ActiveUser.RequireModerator()</c> — anonymous → <see cref="InvalidOperationException"/> (401),
/// signed in without the role → <see cref="UnauthorizedAccessException"/> (403). It throws rather than
/// returning empty: a mis-registered surface must look broken, not empty. The page's
/// <c>[Authorize]</c> and the endpoint policy are affordance and the edge half; on the SSR circuit no
/// endpoint exists, so this check is the control.</para>
///
/// <para><b>Filter contract (settled 2026-07-18, supersedes 2026-06-26).</b> Review/entity loads
/// bypass <c>IsTakenDown</c> <em>and</em> ContentRating/GroupAudience — moderation review surfaces
/// are work surfaces, exempt from the personal comfort filter that gates ordinary browsing. A
/// moderator sees every open report and every pending submission regardless of their own
/// ShowMatureContent setting; the action path (<see cref="ServerModerationWriteService"/>) was
/// already unfiltered ground truth, so scoping only the read side produced an incoherent middle
/// state rather than a real access boundary. See <c>content-safety.md</c> §"Moderator review
/// surfaces are work surfaces".</para>
///
/// <para><b>Polymorphic target resolution</b> in <see cref="GetReportQueueAsync"/> follows the
/// same two-pass batch-enrichment pattern as <c>GetNotificationsAsync</c> (WU33): one query per
/// distinct <c>ReportedEntityType</c> present on the page, never N+1.</para>
/// </summary>
public class ServerModerationReadService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    IActiveUserContext activeUser) : IModerationReadService
{
    // ── Expose the shared deps for the derived write service ──────────────────────
    // Contexts are created per method (`await using`) — see layer2-services.md
    // §"Read-context concurrency: factory per method". ActiveUser is a property, not the parameter,
    // so the derived class never captures `activeUser` itself (CS9107 — layer2-services.md).

    protected IDbContextFactory<ReadOnlyApplicationDbContext> ReadDbFactory { get; } = readDbFactory;

    protected IActiveUserContext ActiveUser { get; } = activeUser;

    // ── Report reasons (ungated — IReportSubmissionService, via the write class) ───

    public async Task<ReportReasonDto[]> GetReportReasonsAsync()
    {
        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();
        return await readDb.ReportReasons
            .OrderBy(r => r.ReportReasonId)
            .Select(r => new ReportReasonDto(r.ReportReasonId, r.ReasonName, r.Description))
            .ToArrayAsync();
    }

    // ── Report queue ─────────────────────────────────────────────────────────────

    public async Task<ReportQueueItemDto[]> GetReportQueueAsync(bool includeResolved = false)
    {
        ActiveUser.RequireModerator();

        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();

        // Step 1: materialize all matching reports with reason name + reporter username.
        // Note: Report table has no named filters; no IgnoreQueryFilters needed here.
        var rows = await ProjectReportRows(readDb, readDb.Reports
            .Where(r => includeResolved ||
                        r.ReportStatusId == ReportStatusEnum.Open ||
                        r.ReportStatusId == ReportStatusEnum.UnderReview))
            .ToListAsync();

        // Step 2: batch-load target labels, URLs, and ActiveReportCount per entity type present.
        // ContentRating/GroupAudience are bypassed here (see BatchLoadTargetsAsync) — the report
        // queue is a work surface, not scoped by the moderator's personal rating preference.
        var labelMap = await BatchLoadTargetsAsync(readDb, rows);

        // Step 3: stitch — drop report rows whose target no longer materializes (e.g. hard-deleted
        // between report submission and queue load). Not a rating-based drop — see Step 2. Such a row
        // has no decision left in it: removal closes a target's siblings (owner ruling) and account deletion
        // closes the reports on what it destroys (ReportLedger), so an *open* dropped row is a zombie
        // from a path that does not close. The per-user history keeps these rows.
        return [..rows
            .Where(r =>
                labelMap.TryGetValue(r.ReportedEntityType, out var dict) &&
                dict.ContainsKey(r.ReportedEntityId))
            .Select(r => ToItem(r, labelMap[r.ReportedEntityType][r.ReportedEntityId]))
            // Most-reported first; ties broken by oldest report first (triage urgency).
            .OrderByDescending(r => r.TargetActiveReportCount)
            .ThenBy(r => r.DateReported)];
    }

    // ── Pending submissions ───────────────────────────────────────────────────────

    public async Task<StorySubmissionQueueItemDto[]> GetPendingSubmissionsAsync()
    {
        ActiveUser.RequireModerator();

        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();
        return await (
            from s in readDb.Stories
                // elevated read: pending submissions are a work surface, not scoped by the
                // moderator's personal ContentRating/ShowMatureContent preference. "IsTakenDown"
                // deliberately stays ON: a taken-down story's status is frozen and approve/reject
                // refuse it (layer2-services.md §"Story Lifecycle"), so listing it would offer two
                // dead buttons. It reappears here if the takedown is reversed.
                .IgnoreQueryFilters(["ContentRating", "StoryStatus"])
                .Where(s => s.StoryStatusId == StoryStatusEnum.PendingApproval)
            join sl in readDb.StoryListings on s.StoryId equals sl.StoryId
            join sd in readDb.StoryDetails on s.StoryId equals sd.StoryId
            join author in readDb.Users on s.AuthorId equals author.Id into authors
            from a in authors.DefaultIfEmpty()
            // Oldest submission first. SubmittedDate, not PublishedDate: PublishedDate is NULL for a
            // story that has never been published (owner ruling, WU-StoryLifecycle), and a resubmission after an
            // unpublish (an author whose auto-approve was revoked) keeps its original date.
            orderby s.SubmittedDate, s.StoryId
            select new StorySubmissionQueueItemDto(
                s.StoryId,
                sl.StoryTitle,
                a.UserName ?? "[deleted]",
                s.Rating,
                s.SubmittedDate,
                sd.PostApprovalStatus,
                // WU38d remodel: "is an import" ⇒ the story lists at least one external source link.
                readDb.StoryExternalLinks.Any(sel => sel.StoryId == s.StoryId))
        ).ToArrayAsync();
    }

    // ── Per-user moderation history (WU-UserModeration) ───────────────────────────

    public async Task<UserModerationHistoryDto?> GetUserModerationHistoryAsync(int userId)
    {
        int viewerId = ActiveUser.RequireModerator();

        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();

        // ProfileVisibility is deliberately not applied — same rationale as
        // IUserProfileReadService.SearchUsersByNameAsync, and this is a moderator work surface besides.
        var user = await readDb.Users
            .Where(u => u.Id == userId)
            .Select(u => new
            {
                u.Id,
                u.UserName,
                u.ProfilePictureRelativeUrl,
                u.AccountStatus,
                u.SuspendedUntilUtc,
                u.ActiveReportCount,
                u.ApprovedStorySubmissions,
                u.CanAutoApprove,
                IsAdmin = readDb.UserRoles.Any(ur => ur.UserId == u.Id && ur.RoleId == (int)SiteRoles.Admin),
            })
            .SingleOrDefaultAsync();

        if (user is null) return null;

        string label = user.UserName ?? $"User#{user.Id}";

        // One predicate across every target type (owner ruling): ReportedUserId is the
        // account answerable for the artifact when the report was filed — the user for a User report,
        // the author or sender otherwise, and the target of every moderator-filed row. It replaced a
        // User-only predicate whose page had to warn that reports on the person's content were missing.
        var rows = await ProjectReportRows(readDb, readDb.Reports.Where(r => r.ReportedUserId == userId))
            .OrderByDescending(r => r.DateReported)
            .ThenByDescending(r => r.ReportId)
            .ToListAsync();

        var labelMap = await BatchLoadTargetsAsync(readDb, rows);

        // Unlike the queue, rows are never dropped here: the Report row is the ledger and outlives its
        // target (owner ruling), so a target that no longer materializes keeps its row, labelled as deleted.
        List<ReportQueueItemDto> reports = [..rows.Select(r => ToItem(r,
            labelMap.TryGetValue(r.ReportedEntityType, out var dict) && dict.TryGetValue(r.ReportedEntityId, out var hit)
                ? hit
                : ($"[deleted {r.ReportedEntityType}]", null, 0)))];

        AccountStatusDto standing = AccountStatusDto.Now(user.AccountStatus, user.SuspendedUntilUtc);
        return new UserModerationHistoryDto(
            user.Id,
            label,
            user.ProfilePictureRelativeUrl,
            standing.Status,
            standing.SuspendedUntilUtc,
            user.ActiveReportCount,
            reports,
            user.ApprovedStorySubmissions,
            user.CanAutoApprove,
            IsOwnAccount: user.Id == viewerId,
            OnlyForAdmins: user.IsAdmin && !ActiveUser.IsAdmin);
    }

    // ── Private: the report row both lists build from ─────────────────────────────

    // Init properties, not a positional record, so a caller can order on its members in SQL.
    private sealed class ReportRow
    {
        public long ReportId { get; init; }
        public ReportedEntityType ReportedEntityType { get; init; }
        public long ReportedEntityId { get; init; }
        public ReportStatusEnum ReportStatusId { get; init; }
        public string? Notes { get; init; }
        public int? ModeratorUserId { get; init; }
        public ModeratorActionType? ModeratorAction { get; init; }
        public DateTime? ActionSuspendedUntilUtc { get; init; }
        public string? ActionTaken { get; init; }
        public DateTime DateReported { get; init; }
        public DateTime? DateResolved { get; init; }
        public required string ReasonName { get; init; }
        public string? ReporterUserName { get; init; }
        public AccountStatusEnum? AccountStatus { get; init; } // of ReportedUserId
        public DateTime? SuspendedUntilUtc { get; init; }
        public bool AccountIsAdmin { get; init; }
    }

    private static IQueryable<ReportRow> ProjectReportRows(ReadOnlyApplicationDbContext readDb, IQueryable<Report> reports) =>
        from r in reports
        join rr in readDb.ReportReasons on r.ReportReasonId equals rr.ReportReasonId
        join reporter in readDb.Users on r.ReporterUserId equals reporter.Id into reporters
        from rep in reporters.DefaultIfEmpty()
        join answerable in readDb.Users on r.ReportedUserId equals answerable.Id into answerables
        from ans in answerables.DefaultIfEmpty()
        select new ReportRow
        {
            ReportId = r.ReportId,
            ReportedEntityType = r.ReportedEntityType,
            ReportedEntityId = r.ReportedEntityId,
            ReportStatusId = r.ReportStatusId,
            Notes = r.Notes,
            ModeratorUserId = r.ModeratorUserId,
            ModeratorAction = r.ModeratorAction,
            ActionSuspendedUntilUtc = r.SuspendedUntilUtc,
            ActionTaken = r.ActionTaken,
            DateReported = r.DateReported,
            DateResolved = r.DateResolved,
            ReasonName = rr.ReasonName,
            ReporterUserName = (string?)rep.UserName,
            AccountStatus = (AccountStatusEnum?)ans.AccountStatus,
            SuspendedUntilUtc = ans.SuspendedUntilUtc,
            AccountIsAdmin = readDb.UserRoles.Any(ur => ur.UserId == r.ReportedUserId && ur.RoleId == (int)SiteRoles.Admin),
        };

    private ReportQueueItemDto ToItem(ReportRow r, (string Label, string? Url, int Count) target) =>
        new(r.ReportId,
            r.ReportedEntityType,
            r.ReportedEntityId,
            target.Label,
            target.Url,
            r.ReasonName,
            r.Notes,
            r.ReportStatusId,
            r.ReporterUserName,
            r.ModeratorUserId,
            r.ActionTaken,
            r.DateReported,
            r.DateResolved,
            target.Count,
            r.AccountStatus is { } status ? AccountStatusDto.Now(status, r.SuspendedUntilUtc) : null,
            r.AccountIsAdmin && !ActiveUser.IsAdmin,
            r.ModeratorAction,
            r.ActionSuspendedUntilUtc);

    // ── Private: two-pass batch target resolution ─────────────────────────────────

    /// <summary>
    /// Returns one dictionary per <see cref="ReportedEntityType"/> present in
    /// <paramref name="rows"/>, each mapping <c>entityId → (label, url, activeReportCount)</c>.
    /// <c>IsTakenDown</c> and, for <see cref="ReportedEntityType.Story"/>, <c>ContentRating</c> are
    /// bypassed — the report queue is a moderator work surface, not scoped by the reviewer's personal
    /// rating preference (settled 2026-07-18; see <c>content-safety.md</c> §"Moderator review
    /// surfaces are work surfaces"). Every other target type here already carries no rating filter
    /// (Recommendation/BlogPost/Comment/User/Message), so this keeps all six content arms consistent. The
    /// ledger-only <see cref="ReportedEntityType.Group"/> arm (owner ruling) lifts <c>GroupAudience</c> for
    /// the same reason.
    /// </summary>
    private static async Task<Dictionary<ReportedEntityType, Dictionary<long, (string Label, string? Url, int Count)>>>
        BatchLoadTargetsAsync(
            ReadOnlyApplicationDbContext readDb,
            List<ReportRow> rows)
    {
        var result = new Dictionary<ReportedEntityType, Dictionary<long, (string, string?, int)>>();

        foreach (var group in rows.GroupBy(r => r.ReportedEntityType))
        {
            var type = group.Key;
            var ids = group.Select(r => r.ReportedEntityId).Distinct().ToList();
            var intIds = ids.Select(PolymorphicId.ToIntKey).OfType<int>().ToList();

            switch (type)
            {
                case ReportedEntityType.Story:
                {
                    var data = await (
                        from s in readDb.Stories
                            // elevated read: mod queue is a work surface — sees taken-down content
                            // and is not scoped by the moderator's personal ContentRating preference.
                            .IgnoreQueryFilters(["IsTakenDown", "ContentRating", "StoryStatus"])
                            .Where(s => intIds.Contains(s.StoryId))
                        join sl in readDb.StoryListings on s.StoryId equals sl.StoryId
                        join sd in readDb.StoryDetails on s.StoryId equals sd.StoryId
                        select new { s.StoryId, sl.StoryTitle, sd.Slug, s.ActiveReportCount }
                    ).ToListAsync();

                    result[type] = data.ToDictionary(
                        x => (long)x.StoryId,
                        x => (x.StoryTitle, (string?)$"/story/{x.StoryId}/{x.Slug}", x.ActiveReportCount));
                    break;
                }
                case ReportedEntityType.User:
                {
                    var data = await readDb.Users
                        .Where(u => intIds.Contains(u.Id))
                        .Select(u => new { u.Id, u.UserName, u.ActiveReportCount })
                        .ToListAsync();

                    result[type] = data.ToDictionary(
                        x => (long)x.Id,
                        // The profile route is /user/{UserId:int}: a username never matches it.
                        x => (x.UserName ?? $"User#{x.Id}", (string?)$"/user/{x.Id}", x.ActiveReportCount));
                    break;
                }
                case ReportedEntityType.Comment:
                {
                    var longIds = ids;
                    var data = await readDb.BaseComments
                        .IgnoreQueryFilters(["IsTakenDown"]) // elevated read: mod queue sees taken-down content
                        .Where(c => longIds.Contains(c.CommentId))
                        .Select(c => new
                        {
                            c.CommentId,
                            Preview = c.CommentText.Length > 80 ? c.CommentText.Substring(0, 80) + "…" : c.CommentText,
                            c.ActiveReportCount
                        })
                        .ToListAsync();

                    result[type] = data.ToDictionary(
                        x => x.CommentId,
                        x => ($"Comment: \"{x.Preview}\"", (string?)null, x.ActiveReportCount));
                    break;
                }
                case ReportedEntityType.BlogPost:
                {
                    var data = await readDb.BlogPosts
                        .IgnoreQueryFilters(["IsTakenDown"]) // elevated read: mod queue sees taken-down content
                        .Where(b => intIds.Contains(b.BlogPostId))
                        .Select(b => new { b.BlogPostId, b.Title, b.ActiveReportCount })
                        .ToListAsync();

                    result[type] = data.ToDictionary(
                        x => (long)x.BlogPostId,
                        x => (x.Title, (string?)null, x.ActiveReportCount));
                    break;
                }
                case ReportedEntityType.Recommendation:
                {
                    var data = await readDb.Recommendations
                        .IgnoreQueryFilters(["IsTakenDown"]) // elevated read: mod queue sees taken-down content
                        .Where(r => intIds.Contains(r.RecommendationId))
                        .Select(r => new { r.RecommendationId, r.StoryId, r.ActiveReportCount })
                        .ToListAsync();

                    result[type] = data.ToDictionary(
                        x => (long)x.RecommendationId,
                        x => ($"Recommendation on Story#{x.StoryId}", (string?)$"/story/{x.StoryId}", x.ActiveReportCount));
                    break;
                }
                case ReportedEntityType.Message:
                    // No navigable URL; messages are reviewed in-panel by moderators.
                    var msgIds = ids;
                    var msgs = await readDb.PrivateMessages
                        .Where(m => msgIds.Contains(m.MessageId))
                        .Select(m => m.MessageId)
                        .ToListAsync();
                    result[type] = msgs.ToDictionary(
                        id => id,
                        id => ($"Private Message #{id}", (string?)null, 0));
                    break;
                case ReportedEntityType.Group:
                {
                    // Ledger-only rows (the assign-admin action, owner ruling): born resolved, so they
                    // appear under "Show resolved" and in the per-user history. Without this arm Step 3
                    // would drop them silently. Groups have no ActiveReportCount (0).
                    var groups = await readDb.Groups
                        // elevated read: mod queue is a work surface — not scoped by the moderator's
                        // personal mature setting.
                        .IgnoreQueryFilters(["GroupAudience"])
                        .Where(g => intIds.Contains(g.GroupId))
                        .Select(g => new { g.GroupId, g.GroupName })
                        .ToListAsync();
                    result[type] = groups.ToDictionary(
                        x => (long)x.GroupId,
                        x => ($"Group: {x.GroupName}", (string?)$"/group/{x.GroupId}", 0));
                    break;
                }
            }
        }

        return result;
    }
}
