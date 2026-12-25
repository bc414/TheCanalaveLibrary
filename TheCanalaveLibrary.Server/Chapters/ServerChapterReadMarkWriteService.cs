using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Durable-direct implementation of manual read-marks (WU45). See the interface for the settled
/// semantics (both fields move together; buffer discard; MarkStarted on read). Deliberately NOT
/// part of the Feature-44 signal-buffer pipeline — manual marks are durable intent
/// (layer2-services.md §"Signal Buffering": buffers are for loss-tolerant signals only).
/// <para>
/// <b>Kind (g) applies to mark-read only (owner ruling, WU-AccessGateSweep2).</b> A read-mark is
/// durable intent about content the user actually read, so <i>raising</i> one is refused for a
/// chapter they cannot see: marking a guessed draft chapter wrote a <c>UserChapterInteraction</c>
/// row and cascaded into <c>MarkStartedAsync</c>/<c>MarkCompletedAsync</c> against the hidden
/// story, corrupting the caller's own <c>StoriesRead</c>/<c>StoriesInProgress</c> counters.
/// Mark-unread is a <i>clear</i> of the caller's own rows and is never visibility-guarded, on any
/// axis — nor existence-checked, since <c>writeDb</c> sees hidden rows and "hidden succeeds, absent
/// 404s" would be an oracle. Rule: <c>identity-and-authorization.md</c> §"Parent-visibility
/// guards" → "Raises vs clears".
/// </para>
/// </summary>
public class ServerChapterReadMarkWriteService(
    ApplicationDbContext writeDb,
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    IActiveUserContext activeUser,
    ReadingProgressBuffer progressBuffer,
    ILogger<ServerChapterReadMarkWriteService> logger) : IChapterReadMarkWriteService
{
    /// <summary>
    /// The raise guard for a single chapter. <c>writeDb</c> is unfiltered, so the guard needs a
    /// read context.
    /// </summary>
    private async Task RequireChapterVisibleAsync(int chapterId)
    {
        await using ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync();
        if (!await StoryVisibilityGuard.IsChapterVisibleAsync(readDb, activeUser, chapterId))
            throw new KeyNotFoundException($"Chapter {chapterId} not found.");
    }

    public async Task SetChapterReadAsync(int chapterId, bool isRead)
    {
        int userId = activeUser.RequireUserId();

        // Mark-unread is a clear: no guard, no chapter lookup (owner ruling).
        if (!isRead)
        {
            await ClearChapterAsync(userId, chapterId);
            return;
        }

        await RequireChapterVisibleAsync(chapterId);

        var chapter = await writeDb.Chapters
            .Where(c => c.ChapterId == chapterId)
            .Select(c => new
            {
                c.ChapterId,
                c.StoryId,
                // Is this chapter the story's last published chapter? (mirrors ChapterReadingDto's
                // NextChapterNumber-is-null check). Combined with StoryStatusId below to gate the
                // completion to Completed stories only.
                IsLastPublished = !c.Story.Chapters.Any(other => other.IsPublished && other.ChapterNumber > c.ChapterNumber),
                c.Story.StoryStatusId
            })
            .FirstOrDefaultAsync();
        if (chapter is null) throw new KeyNotFoundException($"Chapter {chapterId} not found.");

        // Drop any in-flight buffered ping BEFORE saving — its high-water merge on the next flush
        // would otherwise resurrect the overridden progress (the whole reason for this seam).
        progressBuffer.Discard(userId, chapterId);
        // Auto-complete on reaching the final chapter of a Completed story.
        // Gated to Completed stories only — an ongoing story's completion stays un-set (its
        // "caught up" state is the existing query-time computation, layer2-services.md).
        if (!await MarkReadAsync(userId, chapter.StoryId, [chapterId],
                completes: chapter.IsLastPublished && chapter.StoryStatusId == StoryStatusEnum.Completed))
            throw new KeyNotFoundException($"Chapter {chapterId} not found.");
    }

    public async Task SetAllChaptersReadAsync(int storyId, IReadOnlyList<int> listedChapterIds, bool isRead)
    {
        int userId = activeUser.RequireUserId();

        // Mark-all-unread is a clear: no story existence check, no guard (owner ruling).
        if (!isRead)
        {
            await ClearStoryAsync(userId, storyId, listedChapterIds);
            return;
        }

        // StoryStatusId gates the completion below (fetched alongside the existence check rather than a
        // second round-trip).
        var story = await writeDb.Stories
            .Where(s => s.StoryId == storyId)
            .Select(s => new { s.StoryStatusId })
            .FirstOrDefaultAsync();
        if (story is null) throw new KeyNotFoundException($"Story {storyId} not found.");

        // Kind (g). The IsPublished filter below already made an all-draft story a no-op, but a
        // published-chapter story that is itself Draft/PendingApproval/Rejected, taken down, or
        // M-rated-unrevealed was still fully markable.
        await using (ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync())
        {
            if (!await StoryVisibilityGuard.IsStoryVisibleAsync(readDb, activeUser, storyId))
                throw new KeyNotFoundException($"Story {storyId} not found.");
        }

        List<int> published = await GetPublishedChapterIdsAsync(storyId);
        List<int> chapterIds = [.. published.Intersect(listedChapterIds)];
        if (chapterIds.Count == 0) return;

        progressBuffer.Discard(userId, chapterIds);
        // Completed only where the final chapter was among them, and for Completed stories only, same as the
        // single-chapter path. Every chapter was deleted since its id was read: the same answer as finding none, or no story.
        if (!await MarkReadAsync(userId, storyId, chapterIds,
                completes: chapterIds[^1] == published[^1] && story.StoryStatusId == StoryStatusEnum.Completed)
            && !await writeDb.Stories.AnyAsync(s => s.StoryId == storyId))
            throw new KeyNotFoundException($"Story {storyId} not found.");
    }

    // ── Clears (owner ruling: never visibility-guarded, never existence-checked) ───────────────────────

    /// <summary>
    /// Flips the caller's own row for <paramref name="chapterId"/> to unread. Absent row ⇒ already
    /// unread (sparse) and nothing is written, so a nonexistent, hidden and visible chapter are
    /// indistinguishable. Never touches <c>HasStarted</c>/<c>IsCompleted</c> (permanent past event /
    /// never auto-cleared).
    /// </summary>
    private Task ClearChapterAsync(int userId, int chapterId) => ClearRowsAsync(userId, [chapterId]);

    /// <summary>
    /// Flips the caller's existing rows on the story's <b>published</b> chapters among the listed ones to unread
    /// (published-only, WU45 settled; absent rows stay absent — sparse semantics). An absent or
    /// chapterless story is a silent no-op, indistinguishable from a hidden one.
    /// </summary>
    private async Task ClearStoryAsync(int userId, int storyId, IReadOnlyList<int> listedChapterIds)
    {
        List<int> chapterIds = [.. (await GetPublishedChapterIdsAsync(storyId)).Intersect(listedChapterIds)];
        if (chapterIds.Count == 0) return;

        await ClearRowsAsync(userId, chapterIds);
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Flips the caller's rows there are on the chapters to unread, set-based, so a chapter deleted
    /// meanwhile takes its row out of it and the others are still cleared. The rows are locked first, in the order
    /// <see cref="MarkReadAsync"/> and the progress flush take them, so none of these deadlocks with another.
    /// </summary>
    private async Task ClearRowsAsync(int userId, List<int> chapterIds)
    {
        // Discard BEFORE saving — and even with no row: a buffered ping would otherwise land a
        // fresh row on the next flush and resurrect the overridden progress.
        progressBuffer.Discard(userId, chapterIds);

        await WriteTransaction.RunAsync(writeDb, async () =>
        {
            await writeDb.Database.ExecuteSqlAsync($"""
                SELECT 1 FROM user_chapter_interactions WHERE user_id = {userId} AND chapter_id = ANY({chapterIds.ToArray()})
                ORDER BY chapter_id FOR NO KEY UPDATE
                """);
            await writeDb.UserChapterInteractions
                .Where(i => i.UserId == userId && chapterIds.Contains(i.ChapterId))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(i => i.IsRead, false)
                    .SetProperty(i => i.ReadProgress, 0f)
                    .SetProperty(i => i.LastInteractionDate, DateTime.UtcNow));
        });
    }

    /// <summary>
    /// Marks the caller's rows read, creating the absent ones, in one upsert: a concurrent mark of
    /// the same chapter lands on the winner's row instead of a 500 on its key. The ids go in sorted, so
    /// two concurrent marks of one story lock its rows in one order and never deadlock. A chapter deleted
    /// since the caller read its id is left out: the select locks each chapter as the row's FK check does,
    /// so none can go before the commit. False, with nothing stored, where none is left.
    /// <para>The story is started with them ("read it elsewhere" implies reading began) and, where
    /// <paramref name="completes"/>, completed, all in one transaction, so that a refusal has stored none of it.</para>
    /// </summary>
    private async Task<bool> MarkReadAsync(int userId, int storyId, List<int> chapterIds, bool completes)
    {
        (bool marked, int storiesRead, int storiesInProgress) = await WriteTransaction.RunAsync(writeDb, async () =>
        {
            if (await writeDb.Database.ExecuteSqlAsync($"""
                INSERT INTO user_chapter_interactions (user_id, chapter_id, is_read, read_progress, last_interaction_date)
                SELECT {userId}, c.chapter_id, TRUE, 1, {DateTime.UtcNow}
                FROM chapters c WHERE c.chapter_id = ANY({chapterIds.ToArray()})
                ORDER BY c.chapter_id FOR KEY SHARE
                ON CONFLICT (user_id, chapter_id) DO UPDATE SET
                    is_read = TRUE, read_progress = 1, last_interaction_date = EXCLUDED.last_interaction_date
                """) == 0)
                return (false, 0, 0);

            int started = await ServerUserStoryInteractionWriteService.StoreStartAsync(writeDb, userId, storyId);
            (int read, int inProgress) = completes
                ? await ServerUserStoryInteractionWriteService.StoreCompletionAsync(writeDb, userId, storyId)
                : (0, 0);
            return (true, read, started + inProgress);
        });
        await ServerUserStoryInteractionWriteService.MoveReadingCountersAsync(writeDb, logger, userId, storiesRead, storiesInProgress);
        return marked;
    }

    /// <summary>Published chapters only, in reading order — drafts are invisible to readers and stay untouched.</summary>
    private Task<List<int>> GetPublishedChapterIdsAsync(int storyId) =>
        writeDb.Chapters
            .Where(c => c.StoryId == storyId && c.IsPublished)
            .OrderBy(c => c.ChapterNumber)
            .Select(c => c.ChapterId)
            .ToListAsync();
}
