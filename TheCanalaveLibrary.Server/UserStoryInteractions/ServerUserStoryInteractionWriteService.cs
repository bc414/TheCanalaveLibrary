using Microsoft.EntityFrameworkCore;
using Npgsql;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side write implementation. Inherits the read path via primary-constructor chaining.
/// Applies the panel-managed bits a save sends, and no other, in a single upsert: load→decide (the raise
/// guard, owner ruling)→ensure the row→apply→stamp dates→save→sparse cleanup. HasStarted is never touched
/// — it belongs to the reading path (WU26).
/// <para><b>Create-create (owner ruling).</b> Every write here that finds no row creates it
/// through <see cref="EnsureRowAsync"/> — an <c>INSERT … ON CONFLICT DO NOTHING</c>, then a tracked
/// re-read — and creates a missing date partition through <see cref="EnsureDatePartitionAsync"/>, so
/// a double-submit never 500s on the primary key. The ensure step is a mutation, so it always runs
/// after the raise guard. A write that loses any other race on its pair to the same user's
/// concurrent write starts over through <see cref="RetryLostRaceAsync"/>, or through
/// <see cref="WriteTransaction"/> where it is a part of a caller's. Doctrine:
/// <c>layer2-services.md</c> §"Check-then-act posture".</para>
/// <para><b>Recommendation attribution (owner ruling, WU-InertFeatures).</b> The attribution row
/// hangs off the interaction row and describes how its <c>IsReadItLater</c> bit was set. Two producers
/// live here — <see cref="SetReadItLaterFromRecommendationAsync"/> (the rec card) and
/// <see cref="MarkStartedAsync"/>'s direct-link parameter. Each writes the bit and the attribution in
/// one <see cref="WriteTransaction"/>, which holds the recommendation's lock and first creates a missing
/// parent (<see cref="EnsureRowAsync"/>), so the attribution never precedes it. The panel upsert deletes
/// the attribution when the bit goes true→false. Shared rules:
/// <see cref="RecommendationAttribution"/>; doctrine: <c>layer2-services.md</c> §"Attribution".</para>
/// </summary>
public class ServerUserStoryInteractionWriteService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    ApplicationDbContext writeDb,
    IActiveUserContext activeUser,
    ILogger<ServerUserStoryInteractionWriteService> logger)
    : ServerUserStoryInteractionReadService(readDbFactory, activeUser), IUserStoryInteractionWriteService
{
    /// <summary>
    /// Kind (g) — applied to <b>raises</b> only (owner ruling, WU-AccessGateSweep2). A raise needs
    /// the guard because these writes once had no parent check of any kind — not even existence,
    /// since the FK was the only guard: marking a guessed draft/M-unrevealed/taken-down story as a
    /// favorite increments the <b>story author's</b> <c>UserStats.FavoritesOnStories</c> (a non-owner
    /// write to another user's public counter) and silently enrolls the actor in that story's
    /// notification fan-out sets, self-subscribing them to content they were never allowed to see.
    /// <para>
    /// A clear does neither — it withdraws the caller's own row, lowers a counter and leaves a set —
    /// so clears on an existing row are never guarded, on any axis (rating, status, takedown). The
    /// read plane already tells the caller which hidden stories it holds rows on
    /// (<c>GetStatesByStoryIdsAsync</c> is a bare-FK read), so refusing the clear protected nothing
    /// and cost the user their own data. <see cref="MarkStartedAsync"/>/<see cref="MarkCompletedAsync"/>
    /// only ever set bits, so they are raises by construction and keep the unconditional guard.
    /// Rule: <c>identity-and-authorization.md</c> §"Parent-visibility guards" → "Raises vs clears".
    /// </para>
    /// </summary>
    private async Task RequireStoryVisibleAsync(int storyId)
    {
        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();
        if (!await StoryVisibilityGuard.IsStoryVisibleAsync(readDb, ActiveUser, storyId))
            throw new KeyNotFoundException($"Story {storyId} not found.");
    }

    public async Task SetUserStoryInteractionStateAsync(int storyId, UserStoryInteractionStateUpdate update)
    {
        if (CurrentUserId is not int userId)
            throw new InvalidOperationException("This operation requires an authenticated user.");

        // Empty extension point — spec §4's zero-coupling model forbids no combination today.
        ValidateCombination(update);

        await RetryLostRaceAsync(() => SetStateOnceAsync(userId, storyId, update));
    }

    private async Task SetStateOnceAsync(int userId, int storyId, UserStoryInteractionStateUpdate update)
    {
        // ── 1. Load first (owner ruling: load, diff, then decide) ──────────────────────────────
        // The tracked row + its date partition + its attribution (the removal trigger below); null when the
        // caller has never touched this story.
        UserStoryInteraction? row = await writeDb.UserStoryInteractions
            .Include(i => i.InteractionDatePartition)
            .Include(i => i.RecommendationSource)
            .FirstOrDefaultAsync(i => i.UserId == userId && i.StoryId == storyId);

        // No row + no true bit: nothing to clear and nothing to raise. Returns BEFORE any guard, so
        // a hidden, an absent and a nonexistent story are indistinguishable (no existence oracle).
        if (row is null && !AnyBitTrue(update))
            return;

        // ── 2. Decide: any raise anywhere guards the whole call ──────────────────────
        // No per-bit partial application — the guard runs before the first property is assigned,
        // so a refused mixed payload leaves the row exactly as it was. Pure clears (including one
        // that empties the row, cleaned up below) never reach the guard.
        if (IsRaise(row, update))
            await RequireStoryVisibleAsync(storyId);

        // ── 3. Mutate — every write below this line is authorized ────────────────────
        // The ensure-row upsert is a mutation, so it sits after the guard. A concurrent create
        // lands as 0 rows here and the re-read returns the winner's row (owner ruling).
        row ??= await EnsureRowAsync(writeDb, userId, storyId,
            q => q.Include(i => i.InteractionDatePartition).Include(i => i.RecommendationSource));

        // Capture derived state BEFORE applying the update, from the (re-)read row (transition-delta
        // rule — layer2-services.md §"Transition-delta rule for UserStoryInteraction-derived counters").
        bool wasFavorite    = row.IsFavorite;
        bool wasCompleted   = row.IsCompleted;
        bool wasIgnored     = row.IsIgnored;
        bool hadStarted     = row.HasStarted;
        bool wasInProgress  = hadStarted && !wasCompleted;
        bool wasReadItLater = row.IsReadItLater;

        // Apply the bits the caller sent — HasStarted is intentionally untouched.
        DateTime now = DateTime.UtcNow;
        if (AnyBitTrue(update))
            await EnsureDatePartitionAsync(writeDb, row);

        row.IsFavorite = update.IsFavorite ?? row.IsFavorite;
        row.IsHiddenFavorite = update.IsHiddenFavorite ?? row.IsHiddenFavorite;
        row.IsFollowed = update.IsFollowed ?? row.IsFollowed;
        row.IsCompleted = update.IsCompleted ?? row.IsCompleted;
        row.IsReadItLater = update.IsReadItLater ?? row.IsReadItLater;
        row.IsIgnored = update.IsIgnored ?? row.IsIgnored;

        // Stamp / clear the sent bits' dates on the date partition.
        if (row.InteractionDatePartition is { } d)
        {
            DateTime? Stamp(bool? sent, DateTime? stored) =>
                sent switch { true => stored ?? now, false => null, null => stored };

            d.FavoriteDate = Stamp(update.IsFavorite, d.FavoriteDate);
            d.HiddenFavoriteDate = Stamp(update.IsHiddenFavorite, d.HiddenFavoriteDate);
            d.FollowedDate = Stamp(update.IsFollowed, d.FollowedDate);
            d.CompletedDate = Stamp(update.IsCompleted, d.CompletedDate);
            d.ReadItLaterDate = Stamp(update.IsReadItLater, d.ReadItLaterDate);
            d.IgnoredDate = Stamp(update.IsIgnored, d.IgnoredDate);
        }

        // Removal trigger (owner ruling): the attribution is metadata on the IsReadItLater bit, so un-saving the
        // story deletes it in the same unit of work. A clear — never guarded (owner ruling). An attribution that
        // exists while the bit was never set (a direct-link reader) is untouched by unrelated toggles.
        if (wasReadItLater && !row.IsReadItLater && row.RecommendationSource is { } attribution)
        {
            writeDb.UserStoryRecommendationSources.Remove(attribution);
        }

        await writeDb.SaveChangesAsync();

        // Sparse cleanup: a row whose bits (including the read-only HasStarted) are all false goes, its
        // attribution, if any, with it (FK cascade, owner ruling). The stored bits decide, not this copy's:
        // one set elsewhere since the load keeps the row. Best-effort: the bits are stored, and the row it
        // would leave behind is the harmless one EnsureRowAsync describes.
        if (!AnyBitTrue(update))
        {
            try
            {
                await writeDb.UserStoryInteractions
                    .Where(i => i.UserId == userId && i.StoryId == storyId && !i.HasStarted
                                && !i.IsFavorite && !i.IsHiddenFavorite && !i.IsFollowed
                                && !i.IsCompleted && !i.IsReadItLater && !i.IsIgnored)
                    .ExecuteDeleteAsync();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Cleanup of the emptied interaction row of user {UserId} on story {StoryId} failed — the row stays",
                    userId, storyId);
            }
        }

        // ── Transition-delta UserStats updates ───────────────────────────────────
        // Counter moves only when the effective derived state *flips* (layer2-services.md
        // §"Transition-delta rule for UserStoryInteraction-derived counters"). A clear on a hidden
        // story moves counters like any other clear — the favorite is genuinely withdrawn (the owner
        // ruling's accepted counter consequence).

        // FavoritesOnStories → story author's stat
        bool willBeFavorite = row.IsFavorite;
        if (willBeFavorite != wasFavorite)
        {
            await PostCommitCounter.MoveAsync(logger, nameof(UserStat.FavoritesOnStories), storyId, async () =>
            {
                // Anonymous-type projection so a null AuthorId (authorless story) is not confused with
                // "row not found" (layer2-services.md §"Scalar projections on nullable FK columns").
                var storyRow = await writeDb.Stories
                    .Where(s => s.StoryId == storyId)
                    .Select(s => new { s.AuthorId })
                    .FirstOrDefaultAsync();
                if (storyRow is { AuthorId: int storyAuthorId })
                {
                    int delta = willBeFavorite ? 1 : -1;
                    await writeDb.UserStats.Where(us => us.UserId == storyAuthorId)
                        .ExecuteUpdateAsync(s => s.SetProperty(us => us.FavoritesOnStories, us => us.FavoritesOnStories + delta));
                }
            });
        }

        // StoriesRead / StoriesInProgress / StoriesIgnored → acting user's stat.
        // HasStarted is unchanged by this method; use captured hadStarted.
        bool willBeCompleted  = row.IsCompleted;
        bool willBeIgnored    = row.IsIgnored;
        bool willBeInProgress = hadStarted && !willBeCompleted;

        if (willBeCompleted != wasCompleted)
        {
            int delta = willBeCompleted ? 1 : -1;
            await PostCommitCounter.MoveAsync(logger, nameof(UserStat.StoriesRead), userId, () => writeDb.UserStats
                .Where(us => us.UserId == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(us => us.StoriesRead, us => us.StoriesRead + delta)));
        }
        if (willBeInProgress != wasInProgress)
        {
            int delta = willBeInProgress ? 1 : -1;
            await PostCommitCounter.MoveAsync(logger, nameof(UserStat.StoriesInProgress), userId, () => writeDb.UserStats
                .Where(us => us.UserId == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(us => us.StoriesInProgress, us => us.StoriesInProgress + delta)));
        }
        if (willBeIgnored != wasIgnored)
        {
            int delta = willBeIgnored ? 1 : -1;
            await PostCommitCounter.MoveAsync(logger, nameof(UserStat.StoriesIgnored), userId, () => writeDb.UserStats
                .Where(us => us.UserId == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(us => us.StoriesIgnored, us => us.StoriesIgnored + delta)));
        }
    }

    // ── helpers ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Runs <paramref name="write"/> again when the same user's concurrent write on the pair beat it
    /// (a visible 500 is never a posture): the row it loaded was deleted before its save (a 0-row
    /// update or delete, a re-read or partition that found nothing, or a partition or attribution
    /// insert refused by its parent's foreign key). Each attempt starts from the database's state, so the write that finishes last
    /// wins, on a re-created row if need be, and moves only the counters its own flips earn: every
    /// counter moves after the save, so a failed attempt moved none. Bounded, so a pair under a flood of
    /// writes still fails. An attribution that the winner stored first starts the write over in the loser's own
    /// <see cref="WriteTransaction"/>.
    /// <para>Before a retry the tracker is emptied: a tracked query would otherwise hand the next attempt the
    /// stale instances.</para>
    /// </summary>
    private async Task RetryLostRaceAsync(Func<Task> write)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await write();
                return;
            }
            catch (Exception ex) when (attempt < 3 && (ex is RowDeletedException
                || DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_user_story_interaction_dates_user_story_interactions_user_i")
                || DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_user_story_recommendation_sources_user_story_interactions_u")))
            {
                writeDb.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>
    /// The create half of every write here (owner ruling, layer2-services.md §"Check-then-act
    /// posture"). Inserts an all-false row with <c>ON CONFLICT (user_id, story_id) DO NOTHING</c>, then
    /// re-reads it tracked through <paramref name="include"/>. Two concurrent first writes used to both
    /// see "no row", both <c>Add</c>, and the loser 500'd on <c>pk_user_story_interactions</c>; now the
    /// loser's insert lands 0 rows and the re-read hands it the winner's committed row, so its
    /// transition-delta captures are taken against real state.
    /// <para>Outside a transaction the insert commits on its own, so until the caller's
    /// <c>SaveChangesAsync</c> the row is all-false. If the request dies there, or that save fails, the
    /// all-false row stays. No read notices it, because every bookshelf query filters on a flag. Only a panel
    /// write on the pair that sends no true bit removes it.</para>
    /// <para>The re-read can find nothing: such a write by the same user can sparse-delete the row
    /// between the insert and the read. That is a lost race, answered by starting the write over (the class
    /// summary says by what). Never <c>FirstAsync</c>
    /// here: its <c>InvalidOperationException</c> maps to a 401 at the endpoint (<c>EndpointHelpers</c>'
    /// auth safety net).</para>
    /// </summary>
    private static async Task<UserStoryInteraction> EnsureRowAsync(
        ApplicationDbContext writeDb, int userId, int storyId,
        Func<IQueryable<UserStoryInteraction>, IQueryable<UserStoryInteraction>> include)
    {
        // Values from a C#-built entity, so its initializers stay the single source of defaults. The
        // flag columns have no DB default, so every one is listed — a new NOT NULL column without a
        // default fails loudly (23502) instead of silently.
        UserStoryInteraction fresh = new() { UserId = userId, StoryId = storyId };
        try
        {
            await WriteTransaction.CommitOnceAsync(writeDb, ct => writeDb.Database.ExecuteSqlAsync($"""
                INSERT INTO user_story_interactions (user_id, story_id, has_started, is_completed, is_favorite,
                    is_hidden_favorite, is_followed, is_read_it_later, is_ignored)
                VALUES ({fresh.UserId}, {fresh.StoryId}, {fresh.HasStarted}, {fresh.IsCompleted}, {fresh.IsFavorite},
                    {fresh.IsHiddenFavorite}, {fresh.IsFollowed}, {fresh.IsReadItLater}, {fresh.IsIgnored})
                ON CONFLICT (user_id, story_id) DO NOTHING
                """, ct), CancellationToken.None);
        }
        // The story was deleted after the raise guard: the guard's own answer to a missing one.
        catch (Exception ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_user_story_interactions_stories_story_id"))
        {
            throw new KeyNotFoundException($"Story {storyId} not found.");
        }

        return await include(writeDb.UserStoryInteractions)
                   .FirstOrDefaultAsync(i => i.UserId == userId && i.StoryId == storyId)
               ?? throw new RowDeletedException(
                   $"The interaction row for user {userId} on story {storyId} was deleted concurrently.");
    }

    /// <summary>
    /// The date partition has the same create-create race as its parent: two writers that both find
    /// it missing both <c>Add</c> it. Same ON-CONFLICT shape, then the partition is read with a tracked
    /// query and set on the row. Every date column is nullable, so only the key is written.
    /// </summary>
    private static async Task EnsureDatePartitionAsync(ApplicationDbContext writeDb, UserStoryInteraction row)
    {
        if (row.InteractionDatePartition is not null) return;

        await WriteTransaction.CommitOnceAsync(writeDb, ct => writeDb.Database.ExecuteSqlAsync($"""
            INSERT INTO user_story_interaction_dates (user_id, story_id)
            VALUES ({row.UserId}, {row.StoryId})
            ON CONFLICT (user_id, story_id) DO NOTHING
            """, ct), CancellationToken.None);
        // A tracked query rather than Reference(...).LoadAsync(): the row's Include already marked the
        // (then null) navigation as loaded, and LoadAsync is a no-op on a loaded navigation. Tracking
        // fixes the result up onto the row.
        row.InteractionDatePartition = await writeDb.UserStoryInteractionDates
            .FirstOrDefaultAsync(d => d.UserId == row.UserId && d.StoryId == row.StoryId)
            // A partition only disappears with its parent (FK cascade; nothing deletes it alone), so a
            // miss here means a concurrent sparse cleanup (or story/account deletion) removed the row
            // this write is updating: re-creating the partition alone would only move the failure to
            // SaveChangesAsync. The update-vs-delete case, which starts the write over.
            ?? throw new RowDeletedException(
                $"The interaction row for user {row.UserId} on story {row.StoryId} was deleted concurrently.");
    }

    private static bool AnyBitTrue(UserStoryInteractionStateUpdate update) =>
        update.IsFavorite == true || update.IsHiddenFavorite == true || update.IsFollowed == true
        || update.IsCompleted == true || update.IsReadItLater == true || update.IsIgnored == true;

    /// <summary>
    /// Owner ruling: a raise is any panel bit going false→true. With no row every bit starts false, so every
    /// true bit is a raise — the guessed-id enumeration kind (g) exists to stop stays blocked.
    /// </summary>
    private static bool IsRaise(UserStoryInteraction? row, UserStoryInteractionStateUpdate update) =>
        (update.IsFavorite == true          && row?.IsFavorite != true)
        || (update.IsHiddenFavorite == true && row?.IsHiddenFavorite != true)
        || (update.IsFollowed == true       && row?.IsFollowed != true)
        || (update.IsCompleted == true      && row?.IsCompleted != true)
        || (update.IsReadItLater == true    && row?.IsReadItLater != true)
        || (update.IsIgnored == true        && row?.IsIgnored != true);

    public async Task SetReadItLaterFromRecommendationAsync(int recommendationId)
    {
        if (CurrentUserId is not int userId)
            throw new InvalidOperationException("This operation requires an authenticated user.");

        // The rec must be one a reader can see on a card: exists, Approved, not taken down. A missing
        // and a hidden rec are indistinguishable (non-disclosure).
        var rec = await writeDb.Recommendations
            .Where(r => r.RecommendationId == recommendationId)
            .Select(r => new { r.StoryId, r.StatusId, r.IsTakenDown })
            .FirstOrDefaultAsync();
        if (rec is null || rec.StatusId != (short)RecommendationStatusEnum.Approved || rec.IsTakenDown)
            throw new KeyNotFoundException($"Recommendation {recommendationId} not found.");

        // A raise (owner ruling): the full story-visibility guard, before any write.
        await RequireStoryVisibleAsync(rec.StoryId);

        await RetryLostRaceAsync(() => WriteTransaction.RunAsync(writeDb,
            () => SetReadItLaterOnceAsync(userId, rec.StoryId, recommendationId)));
    }

    private async Task SetReadItLaterOnceAsync(int userId, int storyId, int recommendationId)
    {
        UserStoryInteraction row = await writeDb.UserStoryInteractions
            .Include(i => i.InteractionDatePartition)
            .Include(i => i.RecommendationSource)
            .FirstOrDefaultAsync(i => i.UserId == userId && i.StoryId == storyId)
            ?? await EnsureRowAsync(writeDb, userId, storyId,
                q => q.Include(i => i.InteractionDatePartition).Include(i => i.RecommendationSource));

        // The owner ruling's defining sentence: the attribution records how the IsReadItLater bit came to be set.
        // A bit already set (say, on the story page) was not set from this card — no attribution.
        // Read from the (re-)read row, so a concurrent winner's set bit counts as already set.
        bool flipsTheBit = !row.IsReadItLater;

        DateTime now = DateTime.UtcNow;
        row.IsReadItLater = true; // every other bit untouched — no counter moves on this bit
        await EnsureDatePartitionAsync(writeDb, row);
        row.InteractionDatePartition!.ReadItLaterDate ??= now;

        // First attribution wins within one attribution's life; the story's author and the recommendation's writer
        // never get one.
        if (flipsTheBit && row.RecommendationSource is null
            && await RecommendationAttribution.IsAttributableAsync(writeDb, userId, storyId, recommendationId))
        {
            row.RecommendationSource = new UserStoryRecommendationSource
            {
                UserId = userId,
                StoryId = storyId,
                SourceRecommendationId = recommendationId,
            };
        }

        // The bit and the attribution row commit together, and a missing parent with them: EnsureRowAsync's upsert came
        // first in this transaction, so the FK-ordering hazard the old on-load write hit (sources row before any
        // USI row) stays unreachable.
        await writeDb.SaveChangesAsync();
    }

    public async Task MarkStartedAsync(int storyId, int? attributedRecommendationId = null)
    {
        if (CurrentUserId is not int userId) return;  // anonymous: no-op

        await RequireStoryVisibleAsync(storyId);

        await RetryLostRaceAsync(async () =>
        {
            int storiesInProgress = await WriteTransaction.RunAsync(writeDb,
                () => StoreStartAsync(writeDb, userId, storyId, attributedRecommendationId));
            await MoveReadingCountersAsync(writeDb, logger, userId, storiesRead: 0, storiesInProgress);
        });
    }

    /// <summary>
    /// Stores the start and returns what it adds to <c>StoriesInProgress</c>, for <see cref="MoveReadingCountersAsync"/>
    /// once it has committed. Its caller runs it in its <see cref="WriteTransaction"/>, and has checked that the story
    /// is visible.
    /// </summary>
    internal static async Task<int> StoreStartAsync(
        ApplicationDbContext writeDb, int userId, int storyId, int? attributedRecommendationId = null)
    {
        UserStoryInteraction row = await writeDb.UserStoryInteractions
            .Include(i => i.RecommendationSource)
            .FirstOrDefaultAsync(i => i.UserId == userId && i.StoryId == storyId)
            ?? await EnsureRowAsync(writeDb, userId, storyId, q => q.Include(i => i.RecommendationSource));

        // Capture BEFORE applying the write, from the (re-)read row (transition-delta rule) —
        // StoriesInProgress mirrors the recompute formula (HasStarted && !IsCompleted)
        // and must move here too: this reading-path
        // call, not the panel, is the only producer of a HasStarted false→true flip. Without it,
        // MarkCompletedAsync's symmetric decrement would underflow the counter below zero for the
        // common case of a user who never touched the panel (2026-07-24 — found via
        // CompletionProducerTests).
        bool alreadyStarted = row.HasStarted;
        bool wasCompleted = row.IsCompleted;

        row.HasStarted = true;

        // Direct-link entry point (owner ruling): the ?rec= the reader arrived with becomes the attribution here, at
        // the 90%-of-Chapter-1 moment, in the same save as the HasStarted bit — never on page load. The URL is
        // untrusted and this is the primary write, so an unattributable value is silently ignored.
        if (attributedRecommendationId is int recId && row.RecommendationSource is null
            && await RecommendationAttribution.IsAttributableAsync(writeDb, userId, storyId, recId))
        {
            row.RecommendationSource = new UserStoryRecommendationSource
            {
                UserId = userId,
                StoryId = storyId,
                SourceRecommendationId = recId,
            };
        }

        await writeDb.SaveChangesAsync();

        return !alreadyStarted && !wasCompleted ? 1 : 0;
    }

    public async Task<bool> MarkCompletedAsync(int storyId, int chapterId)
    {
        if (CurrentUserId is not int userId) return false;  // anonymous: no-op

        await RequireStoryVisibleAsync(storyId);

        bool completed = false;
        await RetryLostRaceAsync(async () =>
        {
            (completed, int storiesRead, int storiesInProgress) = await StoreCompletionAsync(writeDb, userId, storyId, [chapterId]);
            await MoveReadingCountersAsync(writeDb, logger, userId, storiesRead, storiesInProgress);
        });
        // Completed before this, in another tab say, it stays so whatever has been published since.
        return completed || await writeDb.UserStoryInteractions.AnyAsync(i => i.UserId == userId && i.StoryId == storyId && i.IsCompleted);
    }

    /// <summary>
    /// <see cref="StoreStartAsync"/> for the completion, where reading these chapters completes the story: it is a
    /// Completed one and its last published chapter is among them. Asked here, at the write, since a chapter may have
    /// been published after the reader's page was read; elsewhere nothing is stored. In a caller's transaction it
    /// follows the start, whose bit keeps the row from being cleaned up under it.
    /// </summary>
    internal static async Task<(bool Completed, int StoriesRead, int StoriesInProgress)> StoreCompletionAsync(
        ApplicationDbContext writeDb, int userId, int storyId, List<int> readChapterIds)
    {
        if (!await writeDb.Chapters.AnyAsync(c => c.StoryId == storyId && readChapterIds.Contains(c.ChapterId) && c.IsPublished
                && c.Story.StoryStatusId == StoryStatusEnum.Completed
                && !c.Story.Chapters.Any(later => later.IsPublished && later.ChapterNumber > c.ChapterNumber)))
            return (false, 0, 0);

        UserStoryInteraction row = await writeDb.UserStoryInteractions
            .Include(i => i.InteractionDatePartition)
            .FirstOrDefaultAsync(i => i.UserId == userId && i.StoryId == storyId)
            ?? await EnsureRowAsync(writeDb, userId, storyId, q => q.Include(i => i.InteractionDatePartition));

        // Idempotent: already complete → no-op (guards against a double StoriesRead increment on a
        // re-visit/re-scroll of the final chapter — "re-visit behavior" is fire-once per completion).
        // Evaluated on the (re-)read row, so the loser of a concurrent first completion returns here.
        if (row.IsCompleted) return (true, 0, 0);

        // Capture derived state BEFORE applying the write (transition-delta rule — layer2-services.md
        // §"Transition-delta rule for UserStoryInteraction-derived counters"). wasCompleted is always
        // false here (guarded above); StoriesInProgress only moves if the user had already started.
        bool wasInProgress = row.HasStarted;

        DateTime now = DateTime.UtcNow;
        row.IsCompleted = true;
        await EnsureDatePartitionAsync(writeDb, row);
        row.InteractionDatePartition!.CompletedDate = now;

        await writeDb.SaveChangesAsync();

        // StoriesRead +1 (wasCompleted was false); StoriesInProgress −1 only when the user had
        // started (mirrors SetUserStoryInteractionStateAsync's transition-delta handling).
        return (true, 1, wasInProgress ? -1 : 0);
    }

    /// <summary>Moves the reader's counters by what <see cref="StoreStartAsync"/> and <see cref="StoreCompletionAsync"/>
    /// returned, once they have committed.</summary>
    internal static async Task MoveReadingCountersAsync(
        ApplicationDbContext writeDb, ILogger logger, int userId, int storiesRead, int storiesInProgress)
    {
        if (storiesRead != 0)
            await PostCommitCounter.MoveAsync(logger, nameof(UserStat.StoriesRead), userId, () => writeDb.UserStats
                .Where(us => us.UserId == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(us => us.StoriesRead, us => us.StoriesRead + storiesRead)));
        if (storiesInProgress != 0)
            await PostCommitCounter.MoveAsync(logger, nameof(UserStat.StoriesInProgress), userId, () => writeDb.UserStats
                .Where(us => us.UserId == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(us => us.StoriesInProgress, us => us.StoriesInProgress + storiesInProgress)));
    }

    private static void ValidateCombination(UserStoryInteractionStateUpdate update)
    {
        // Per spec §4: all 8 (HasStarted × IsCompleted × IsIgnored) combos are valid —
        // including (HasStarted=0, IsCompleted=1), which is the panel's "read elsewhere" use case.
        // No panel-writable combination is currently forbidden; the call site is kept so future
        // restrictions slot in without restructuring.
    }
}
