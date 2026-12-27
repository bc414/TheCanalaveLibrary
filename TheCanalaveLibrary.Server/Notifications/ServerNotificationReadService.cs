using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side read implementation of <see cref="INotificationReadService"/>. Uses
/// <see cref="ReadOnlyApplicationDbContext"/> (no-tracking) and projects straight to DTOs.
///
/// <para>All methods are self-scoped: they operate on the currently authenticated user via
/// <c>IActiveUserContext</c>. Anonymous callers receive safe zero/empty responses.</para>
///
/// <para><see cref="GetNotificationsAsync"/> uses two-pass batch enrichment (WU33): the
/// first pass materializes the page with <c>SourceUserName</c> (LEFT JOIN to <c>Users</c>
/// on <c>SourceUserId</c>); the second pass delegates to <see cref="NotificationEnricher"/>,
/// which classifies each row by entity kind and batch-loads each distinct kind present on the page
/// (one query per kind, none if the kind is absent). See <c>layer2-services.md</c>
/// §"Polymorphic RelatedEntityId — Two-Pass Batch Enrichment." That second pass used to live here
/// as private members; it moved out at WU-NotifEmail (2026-07-31) so the notification-email flusher
/// could produce the same titles and links without going through this user-scoped read path.</para>
///
/// <para><see cref="GetSettingsAsync"/> LEFT-JOINs settings onto types and resolves each field on its
/// own: a missing row or a NULL column means "use that field's default" (sparse-override model,
/// per field since an owner ruling).</para>
/// </summary>
public class ServerNotificationReadService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    IActiveUserContext activeUser) : INotificationReadService
{
    // ── Protected surface for the derived write service ────────────────────────────

    /// <summary>
    /// Exposed so the derived write service can create read contexts without re-capturing
    /// the <c>readDbFactory</c> primary constructor parameter (avoids CS9107 double-capture warning
    /// — see <c>layer2-services.md</c> §"CS9107/CS9124: shared constructor parameters").
    /// Every method creates its own short-lived context (`await using`) — see
    /// <c>layer2-services.md</c> §"Read-context concurrency: factory per method".
    /// </summary>
    protected IDbContextFactory<ReadOnlyApplicationDbContext> ReadDbFactory { get; } = readDbFactory;

    /// <summary>
    /// Exposed so the derived write service can use the active user (the shared
    /// <c>RequireUserId()</c> guard) without re-capturing the <c>activeUser</c> primary constructor
    /// parameter (avoids CS9107).
    /// </summary>
    protected IActiveUserContext ActiveUser => activeUser;

    // ── Interface implementation ───────────────────────────────────────────────────

    public async Task<int> GetUnreadCountAsync()
    {
        int? userId = activeUser.UserId;
        if (userId is null) return 0;

        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();
        return await readDb.Notifications
            .CountAsync(n => n.RecipientUserId == userId && !n.IsRead);
    }

    public async Task<NotificationFeedDto> GetFeedAsync(int page, int pageSize, NotificationFeedOrder order)
    {
        // The feed is still open after a log-out in another tab, and an empty one would say that the member has none.
        if (activeUser.SessionEnded) throw new SessionExpiredException();
        int? userId = activeUser.UserId;
        if (userId is null) return new NotificationFeedDto([], 0, 0);

        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();
        // Before the page: one that comes in between the two is shown and not counted as seen, never the reverse.
        var all = await readDb.Notifications
            .Where(n => n.RecipientUserId == userId)
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), NewestId = g.Max(n => n.NotificationId) })
            .SingleOrDefaultAsync();
        return new NotificationFeedDto(await GetNotificationsAsync(page, pageSize, order), all?.Count ?? 0, all?.NewestId ?? 0);
    }

    public async Task<NotificationDto[]> GetNotificationsAsync(
        int page,
        int pageSize,
        NotificationFeedOrder order = NotificationFeedOrder.NewestFirst)
    {
        int? userId = activeUser.UserId;
        if (userId is null) return [];

        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();

        // ── First pass: materialize the page ──────────────────────────────────────
        // LEFT JOINs:
        //   • UserNotificationSettings (sparse per field, owner ruling) → effective Collapsed per type: the
        //     row's Collapsed when the row exists AND that column is non-NULL, else the type default.
        //   • Users on SourceUserId (int?) → SourceUserName; null when source deleted
        //     (SET NULL policy) or type has no actor field.
        var q =
            from n in readDb.Notifications
            where n.RecipientUserId == userId
            join nt in readDb.NotificationTypes
                on n.NotificationTypeId equals nt.NotificationTypeId
            join uns in readDb.UserNotificationSettings.Where(s => s.UserId == userId)
                on n.NotificationTypeId equals uns.NotificationTypeId into settings
            from s in settings.DefaultIfEmpty()
            join u in readDb.Users
                on n.SourceUserId equals u.Id into sources
            from src in sources.DefaultIfEmpty()
            select new
            {
                n.NotificationId,
                n.NotificationTypeId,
                CategoryId = nt.NotificationCategory,
                n.SourceUserId,
                SourceUserName = src.UserName,
                n.RelatedEntityId,
                n.IsRead,
                n.DateCreated,
                Collapsed = s != null && s.Collapsed != null ? s.Collapsed.Value : nt.DefaultCollapsed
            };

        // Ordering — Page ends both in the unique NotificationId, because fan-out rows share
        // timestamps (one create-core batch stamps every row within microseconds).
        // NewestFirst (default) — most recently created first; tie-break by id desc, ahead of
        //                         Page's key.
        // OldestUnreadFirst     — unread (IsRead=false → 0 in SQL) before read (1),
        //                         then chronological ascending within each group; tie-break by id.
        //                         ix_notifications_recipient_read_date still serves the presorted
        //                         prefix; the id key rides an Incremental Sort (layer6-indexes.md).
        var orderedQ = order switch
        {
            NotificationFeedOrder.OldestUnreadFirst =>
                q.OrderBy(x => x.IsRead).ThenBy(x => x.DateCreated),
            _ =>
                q.OrderByDescending(x => x.DateCreated).ThenByDescending(x => x.NotificationId)
        };

        var rows = await orderedQ.Page(x => x.NotificationId, page, pageSize).ToListAsync();
        if (rows.Count == 0) return [];

        // ── Second pass: batch-load RelatedEntity data per kind ───────────────────
        // One query per entity kind present on this page; kinds absent produce no query.
        // Reuses this method's context (sequential within the method — no concurrency).
        var targets = await NotificationEnricher.ResolveTargetsAsync(
            readDb,
            rows.Select(r => (r.NotificationTypeId, r.RelatedEntityId)).ToList());

        // ── Stitch: merge enriched fields into DTOs ────────────────────────────────
        return [..rows.Select(r =>
        {
            NotificationTarget target =
                targets.TryGetValue((r.NotificationTypeId, r.RelatedEntityId), out NotificationTarget found)
                    ? found
                    : default;

            return new NotificationDto(
                r.NotificationId,
                r.NotificationTypeId,
                r.CategoryId,
                r.SourceUserId,
                r.SourceUserName,
                target.Title,
                target.Url,
                target.Title is null ? 0 : r.RelatedEntityId, // what cannot be named is not named by its id either
                r.IsRead,
                r.DateCreated,
                r.Collapsed,
                target.ContextTitle);
        })];
    }

    public async Task<NotificationSettingDto[]> GetSettingsAsync()
    {
        int? userId = activeUser.UserId;

        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();

        if (userId is null)
        {
            // Anonymous: return defaults for all types (both fields follow the default — no rows).
            return await readDb.NotificationTypes
                .OrderBy(nt => nt.NotificationCategory).ThenBy(nt => nt.NotificationTypeId)
                .Select(nt => new NotificationSettingDto(
                    nt.NotificationTypeId,
                    nt.NotificationCategory,
                    nt.DisplayName,
                    nt.Description,
                    nt.DefaultEmailEnabled,
                    nt.DefaultCollapsed))
                .ToArrayAsync();
        }

        // LEFT JOIN UserNotificationSettings onto NotificationTypes, resolved per field (owner ruling): a
        // missing row OR a NULL column → that field follows the type default; a non-NULL column is
        // the user's override for that field alone.
        return await (
            from nt in readDb.NotificationTypes
            join uns in readDb.UserNotificationSettings.Where(s => s.UserId == userId)
                on nt.NotificationTypeId equals uns.NotificationTypeId into settings
            from s in settings.DefaultIfEmpty()
            orderby nt.NotificationCategory, nt.NotificationTypeId
            select new NotificationSettingDto(
                nt.NotificationTypeId,
                nt.NotificationCategory,
                nt.DisplayName,
                nt.Description,
                s != null && s.EmailEnabled != null ? s.EmailEnabled.Value : nt.DefaultEmailEnabled,
                s != null && s.Collapsed != null ? s.Collapsed.Value : nt.DefaultCollapsed
            )
        ).ToArrayAsync();
    }

}
