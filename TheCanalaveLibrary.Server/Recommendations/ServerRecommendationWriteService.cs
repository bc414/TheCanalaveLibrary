using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server.Data.Configurations;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side write implementation for Recommendations. Inherits the read path via primary-constructor
/// chaining. All user HTML is sanitized on save (IHtmlSanitizationService); min-length is validated on
/// the stripped plain text (RecommendationText.CountPlainTextLength — layer2-services.md §"Recommendation Write Conventions").
///
/// <para><b>Lifecycle (WU-RecLifecycle):</b> recommendations publish immediately (Approved on submit —
/// the pre-publication gate was rejected by design, not deferred). The story author holds two distinct
/// actions: <see cref="RequestRevisionAsync"/> (note + hide-until-edited, not sticky — the recommender's
/// edit auto-returns it to Approved) and <see cref="RemoveAsync"/> (silent, sticky Rejected; only
/// <see cref="UnblockAsync"/> reverses it). Self-recommendation is blocked. Flag invariant:
/// IsHiddenGem/IsHighlightedByAuthor only ever true on Approved recs. See layer2-services.md
/// §"Publish-immediately + the Recommendation Lifecycle".</para>
/// <para><b>One-per-user-per-story:</b> enforced by the DB unique index. Duplicate submissions are caught
/// as <see cref="RecommendationValidationException"/> (400) with a friendly message. A Rejected row keeps the slot
/// occupied — that persistence is what makes a removal sticky.</para>
/// <para><b>Hidden Gem limit:</b> reject-at-5 (count against writeDb before setting). No auto-evict.
/// On set, best-effort post-commit notification fires to the story author via INotificationProducer.</para>
/// <para><b>Like:</b> no notification — anti-addictive design (§6.11).</para>
/// </summary>
public class ServerRecommendationWriteService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    ApplicationDbContext writeDb,
    IActiveUserContext activeUser,
    IHtmlSanitizationService sanitizer,
    INotificationProducer notifications,
    IBadgeWriteService badges,
    IWriteRateLimitService rateLimit,
    ILogger<ServerRecommendationWriteService> logger)
    : ServerRecommendationReadService(readDbFactory, activeUser), IRecommendationWriteService
{
    private const short ApprovedStatusId = (short)RecommendationStatusEnum.Approved;
    private const short NeedsRevisionStatusId = (short)RecommendationStatusEnum.NeedsRevision;
    private const short RejectedStatusId = (short)RecommendationStatusEnum.Rejected;

    /// <summary>Length cap for the author's Request-Revision note (mirrors the entity's MaxLength).</summary>
    public const int MaxRevisionNoteLength = 500;

    // ── Helpers ───────────────────────────────────────────────────────────────────

    /// <summary>
    /// Kind (g): refuses a write whose parent story the caller cannot see. <c>writeDb</c> carries no
    /// visibility filters, so every "story loads" check in this file proves existence only — the guard
    /// needs a read context. Throws the same message a missing story produces (non-disclosure rule).
    /// <para>
    /// <paramref name="confidentialityOnly"/> keeps the viewer's rating ceiling out of the decision,
    /// for the one path where that permissiveness is a recorded WU29 decision rather than an
    /// oversight (see <see cref="SubmitAsync"/>).
    /// </para>
    /// </summary>
    private async Task RequireStoryVisibleAsync(int storyId, bool confidentialityOnly = false)
    {
        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();

        bool visible = confidentialityOnly
            ? await StoryVisibilityGuard.IsStoryPublishedAsync(readDb, ActiveUser, storyId)
            : await StoryVisibilityGuard.IsStoryVisibleAsync(readDb, ActiveUser, storyId);

        if (!visible) throw new KeyNotFoundException($"Story {storyId} not found.");
    }

    /// <summary>
    /// Loads a recommendation, locked to the end of the caller's <see cref="WriteTransaction"/>: whoever changes its
    /// status or flags decides on what is stored as it saves, so the second of two at once waits, then gets the
    /// answer it gets after the first.
    /// </summary>
    private async Task<Recommendation> LockRecommendationAsync(int recommendationId) =>
        (await writeDb.Recommendations
            .FromSql($"SELECT * FROM recommendations WHERE recommendation_id = {recommendationId} FOR NO KEY UPDATE")
            .ToListAsync()).SingleOrDefault()
        ?? throw new KeyNotFoundException($"Recommendation {recommendationId} not found.");

    /// <summary>
    /// <see cref="LockRecommendationAsync"/> for the author of its story, and nobody else. Co-authors
    /// deliberately excluded until the dormant CoAuthor feature is built.
    /// </summary>
    private async Task<Recommendation> LockAsStoryAuthorAsync(int recommendationId)
    {
        int userId = ActiveUser.RequireUserId();

        Recommendation rec = await LockRecommendationAsync(recommendationId);

        bool isStoryAuthor = await writeDb.Stories
            .AnyAsync(s => s.StoryId == rec.StoryId && s.AuthorId == userId);
        if (!isStoryAuthor)
            throw new UnauthorizedAccessException("Only the story author can manage recommendations on their story.");

        return rec;
    }

    /// <summary>Refuses what the story's author does to a recommendation, locked, whose recommender has changed its text
    /// since the author read it: an edit takes the same lock, so none comes in between.</summary>
    private async Task RequireBodyShownAsync(int recommendationId, string bodyShown)
    {
        string? body = await writeDb.RecommendationDetails
            .Where(d => d.RecommendationId == recommendationId)
            .Select(d => d.Text)
            .SingleOrDefaultAsync();
        if (body != bodyShown)
            throw new RecommendationValidationException(
                ["The recommender has changed this recommendation since you saw it, so nothing was done. Read it again before you decide."]);
    }

    /// <summary>Fires a best-effort post-commit notification; failures are logged and swallowed.</summary>
    private async Task NotifyBestEffortAsync(Func<Task> notify, string what, int recommendationId)
    {
        try
        {
            await notify();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "{What} notification failed for recommendation {Id} — swallowed.", what, recommendationId);
        }
    }

    // ── Submit ───────────────────────────────────────────────────────────────────

    private const string AlreadyRecommended = "You have already submitted a recommendation for this story.";

    public async Task<int> SubmitAsync(RecommendationSubmitDto dto)
    {
        int userId = ActiveUser.RequireUserId();

        // Write context is unfiltered — story loads regardless of ContentRating, so a reader with
        // mature content off can still recommend an M-rated story. Project to anonymous type so null
        // AuthorId (authorless story) is not confused with "row not found" — FirstOrDefault<int?>
        // cannot distinguish the two cases.
        var storyRow = await writeDb.Stories
            .Where(s => s.StoryId == dto.StoryId)
            .Select(s => new { s.AuthorId })
            .FirstOrDefaultAsync();
        if (storyRow is null)
            throw new KeyNotFoundException($"Story {dto.StoryId} not found.");

        // Kind (g), confidentiality axis only: "mature off can still recommend an M-rated story" is
        // the deliberate WU29 behavior documented immediately above and is preserved. What was never
        // intended is a rec on a Draft/PendingApproval/Rejected or taken-down story — it takes the
        // one-per-user slot permanently, bumps the author's RecommendationsReceived, and notifies
        // them that someone guessed an unpublished id.
        await RequireStoryVisibleAsync(dto.StoryId, confidentialityOnly: true);

        int? storyAuthorId = storyRow.AuthorId;

        // Self-recommendation blocked (WU-RecLifecycle): a recommendation is a peer endorsement
        // by definition — the story's author cannot recommend their own story.
        if (storyAuthorId == userId)
            throw new RecommendationValidationException(["You cannot recommend your own story."]);

        // The unique index refuses one stored meanwhile: here so that a second one is not charged.
        if (await writeDb.Recommendations.AnyAsync(r => r.StoryId == dto.StoryId && r.RecommenderId == userId))
            throw new RecommendationValidationException([AlreadyRecommended]);

        string sanitizedText = sanitizer.Sanitize(dto.Text);

        List<string> errors = dto.CanSave(sanitizedText);
        if (errors.Count > 0) throw new RecommendationValidationException(errors);

        rateLimit.EnsureAllowed(WriteActionKind.ContentCreate, userId);

        Recommendation rec = new()
        {
            StoryId     = dto.StoryId,
            RecommenderId = userId,
            StatusId    = ApprovedStatusId, // publish-immediately (WU-RecLifecycle — permanent design, no gate)
            DatePosted  = DateTime.UtcNow
        };
        rec.RecommendationDetail = new RecommendationDetail { Text = sanitizedText };

        writeDb.Recommendations.Add(rec);

        try
        {
            await writeDb.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.UniqueViolation,
                                               RecommendationConfiguration.OnePerRecommenderIndex))
        {
            throw new RecommendationValidationException([AlreadyRecommended]);
        }
        // The story was deleted after its check: the same answer as a missing one.
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_recommendations_stories_story_id"))
        {
            throw new KeyNotFoundException($"Story {dto.StoryId} not found.");
        }

        // Increment UserStats counters (layer2-services.md §"UserStats Updates").
        await PostCommitCounter.MoveAsync(logger, nameof(UserStat.RecommendationsWritten), userId, () => writeDb.UserStats
            .Where(us => us.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.RecommendationsWritten, us => us.RecommendationsWritten + 1)));
        // AuthorId is nullable (stories with no explicit author skip the author-stat update).
        if (storyAuthorId.HasValue)
            await PostCommitCounter.MoveAsync(logger, nameof(UserStat.RecommendationsReceived), storyAuthorId.Value, () => writeDb.UserStats
                .Where(us => us.UserId == storyAuthorId.Value)
                .ExecuteUpdateAsync(s => s.SetProperty(us => us.RecommendationsReceived, us => us.RecommendationsReceived + 1)));

        // Best-effort post-commit: tell the story author a new recommendation is live on their story.
        if (storyAuthorId is int authorId)
            await NotifyBestEffortAsync(
                () => notifications.NotifyNewRecommendationOnYourStoryAsync(authorId, userId, dto.StoryId),
                "NewRecommendationOnYourStory", rec.RecommendationId);

        return rec.RecommendationId;
    }

    // ── Edit ─────────────────────────────────────────────────────────────────────

    public async Task EditAsync(UpdateRecommendationDto dto)
    {
        int userId = ActiveUser.RequireUserId();

        Recommendation? revised = await WriteTransaction.RunAsync<Recommendation?>(writeDb, async () =>
        {
            Recommendation rec = await LockRecommendationAsync(dto.RecommendationId);
            if (rec.RecommenderId != userId)
                throw new UnauthorizedAccessException("You can only edit your own recommendations.");

            // Sticky removal (WU-RecLifecycle): a Rejected rec is out of the recommender's hands —
            // only the story author's Unblock can revive it.
            if (rec.StatusId == RejectedStatusId)
                throw new UnauthorizedAccessException(
                    "This recommendation was removed by the story author and can no longer be edited.");

            // The edit answers the request, and its note goes: only one its recommender has read. The request takes the same lock.
            bool wasNeedsRevision = rec.StatusId == NeedsRevisionStatusId;
            if (wasNeedsRevision && rec.RevisionRequestNote != dto.RevisionNoteShown)
                throw new RecommendationValidationException(
                    ["The story's author has asked for a revision of this recommendation since you saw it, so nothing was saved. Read what they ask, then save again."]);

            string sanitizedText = sanitizer.Sanitize(dto.Text);

            List<string> errors = dto.CanSave(sanitizedText);
            if (errors.Count > 0) throw new RecommendationValidationException(errors);

            await writeDb.Entry(rec).Reference(r => r.RecommendationDetail).LoadAsync();
            rec.RecommendationDetail.Text = sanitizedText;
            if (wasNeedsRevision)
            {
                // The edit IS the revision — auto-return to live, no author re-blessing step.
                rec.StatusId = ApprovedStatusId;
                rec.RevisionRequestNote = null;
            }
            await writeDb.SaveChangesAsync();
            return wasNeedsRevision ? rec : null;
        });

        // Best-effort post-commit: tell the story AUTHOR the flagged rec is live again (their
        // recourse is Remove). The recommender is not self-notified — their own edit caused it.
        if (revised is not null)
            await NotifyBestEffortAsync(async () =>
            {
                int? storyAuthorId = await writeDb.Stories
                    .Where(s => s.StoryId == revised.StoryId)
                    .Select(s => s.AuthorId)
                    .FirstOrDefaultAsync();
                if (storyAuthorId is int authorId)
                    await notifications.NotifyRecommendationRevisedAsync(authorId, userId, revised.StoryId);
            }, "RecommendationRevised", revised.RecommendationId);
    }

    // ── Delete ───────────────────────────────────────────────────────────────────

    public async Task DeleteAsync(int recommendationId)
    {
        int userId = ActiveUser.RequireUserId();

        Recommendation deleted = await WriteTransaction.RunAsync(writeDb, async () =>
        {
            Recommendation rec = await LockRecommendationAsync(recommendationId);
            if (rec.RecommenderId != userId)
                throw new UnauthorizedAccessException("You can only delete your own recommendations.");

            // Sticky removal (WU-RecLifecycle): deleting a Rejected rec would free the
            // one-per-user-per-story slot and let the recommender resubmit — the persisted Rejected
            // row IS the block record.
            if (rec.StatusId == RejectedStatusId)
                throw new UnauthorizedAccessException(
                    "This recommendation was removed by the story author and can no longer be deleted.");

            writeDb.Recommendations.Remove(rec);
            await writeDb.SaveChangesAsync();
            return rec;
        });

        await DeletedContentCounters.RecommendationAsync(logger, writeDb, deleted);
    }

    // ── Like ─────────────────────────────────────────────────────────────────────

    public async Task<LikeResultDto> SetLikeAsync(int recommendationId, bool isLiked)
    {
        int userId = ActiveUser.RequireUserId();

        // Kind (g), raise only: liking requires seeing. writeDb bypasses the Recommendation
        // IsTakenDown filter, so without this a removed rec stayed likeable. An unlike is a clear on
        // the caller's own row, which is never guarded (owner ruling); there the answer decides only
        // what the response may carry (below).
        bool visible;
        await using (ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync())
            visible = await RecommendationVisibilityGuard.IsRecommendationVisibleAsync(readDb, ActiveUser, recommendationId);
        if (isLiked && !visible)
            throw new KeyNotFoundException($"Recommendation {recommendationId} not found.");

        // Idempotent in the statement: one that is so already, or that loses to a concurrent one, lands
        // 0 rows instead of a 500 and moves no counter.
        int delta;
        try
        {
            delta = await WriteTransaction.RunAsync(writeDb, async () => isLiked
                ? await writeDb.Database.ExecuteSqlAsync($"""
                    INSERT INTO recommendation_likes (user_id, recommendation_id) VALUES ({userId}, {recommendationId})
                    ON CONFLICT (user_id, recommendation_id) DO NOTHING
                    """)
                : -await writeDb.RecommendationLikes
                    .Where(l => l.RecommendationId == recommendationId && l.UserId == userId)
                    .ExecuteDeleteAsync());
        }
        // The recommendation was deleted after its check: the same answer as a missing one.
        catch (Exception ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation,
                                       "fk_recommendation_likes_recommendations_recommendation_id"))
        {
            throw new KeyNotFoundException($"Recommendation {recommendationId} not found.");
        }
        // No notification — anti-addictive design (§6.11).

        // Atomic counter update — see layer2-services.md §"Counter mutation rule" for why
        // ExecuteUpdateAsync is used here instead of tracked read-modify-write.
        if (delta != 0)
            await PostCommitCounter.MoveAsync(logger, nameof(Recommendation.LikeCount), recommendationId, () => writeDb.Recommendations
                .Where(r => r.RecommendationId == recommendationId)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.LikeCount, r => r.LikeCount + delta)));

        // A clear's response is a read and stays gated (identity-and-authorization.md §"Raises vs
        // clears"): the unlike on a now-hidden rec has landed, but its aggregate is not disclosed.
        if (!visible)
            return new LikeResultDto(0, false);

        // Re-read the landed value (layer2-services.md §"Counter mutation rule"): "loaded value +
        // delta" was a pre-update read, wrong whenever another like landed in between — the same
        // fix the blog-post sibling already had. Unclamped: only drift can make it negative,
        // and the reconciler heals that (a floor would hide it — an owner ruling's reasoning).
        int? landed = await PostCommitCounter.ReadAsync(logger, nameof(Recommendation.LikeCount), recommendationId, () => writeDb.Recommendations
            .Where(r => r.RecommendationId == recommendationId)
            .Select(r => r.LikeCount)
            .FirstOrDefaultAsync());
        return new LikeResultDto(landed, isLiked);
    }

    // ── Hidden Gem ───────────────────────────────────────────────────────────────

    public async Task SetHiddenGemAsync(int recommendationId, bool isHiddenGem)
    {
        int userId = ActiveUser.RequireUserId();

        Recommendation? designated = await WriteTransaction.RunAsync<Recommendation?>(writeDb, async () =>
        {
            Recommendation rec = await LockRecommendationAsync(recommendationId);
            if (rec.RecommenderId != userId)
                throw new UnauthorizedAccessException("You can only manage your own Hidden Gem designations.");

            // Flag invariant (WU-RecLifecycle): curation flags only ever true on live (Approved) recs.
            if (isHiddenGem && rec.StatusId != ApprovedStatusId)
                throw new RecommendationValidationException(
                    ["Only a live recommendation can be designated a Hidden Gem."]);

            if (rec.IsHiddenGem == isHiddenGem) return null; // already in desired state

            if (isHiddenGem)
            {
                // Reject-at-limit: count active Hidden Gems for this user (writeDb for consistency).
                int currentCount = await writeDb.Recommendations
                    .CountAsync(r => r.RecommenderId == userId && r.IsHiddenGem);
                if (currentCount >= RecommendationConstants.MaxHiddenGemsPerUser)
                    throw new RecommendationValidationException(
                        [$"You already have {RecommendationConstants.MaxHiddenGemsPerUser} Hidden Gem designations. " +
                         "Remove one before adding another."]);
            }

            rec.IsHiddenGem = isHiddenGem;
            await writeDb.SaveChangesAsync();
            return isHiddenGem ? rec : null;
        });

        // Best-effort post-commit notification to story author.
        if (designated is not null)
            await NotifyBestEffortAsync(async () =>
            {
                // Anonymous-type projection so null AuthorId (authorless story) is not confused
                // with "row not found" — mirrors SubmitAsync's projection above.
                var storyRow = await writeDb.Stories
                    .Where(s => s.StoryId == designated.StoryId)
                    .Select(s => new { s.AuthorId })
                    .FirstOrDefaultAsync();
                if (storyRow is { AuthorId: int storyAuthorId })
                    await notifications.NotifyStoryHiddenGemAsync(storyAuthorId, userId);
            }, "Hidden Gem", recommendationId);
    }

    // ── Author spotlight ─────────────────────────────────────────────────────────

    public Task SetHighlightedByAuthorAsync(int recommendationId, bool isHighlighted) => WriteTransaction.RunAsync(writeDb, async () =>
    {
        Recommendation rec = await LockAsStoryAuthorAsync(recommendationId);

        // Flag invariant (WU-RecLifecycle): curation flags only ever true on live (Approved) recs.
        if (isHighlighted && rec.StatusId != ApprovedStatusId)
            throw new RecommendationValidationException(
                ["Only a live recommendation can be spotlighted."]);

        if (rec.IsHighlightedByAuthor == isHighlighted) return;

        if (isHighlighted)
        {
            int currentCount = await writeDb.Recommendations
                .CountAsync(r => r.StoryId == rec.StoryId && r.IsHighlightedByAuthor);
            if (currentCount >= RecommendationConstants.MaxHighlightedPerStory)
                throw new RecommendationValidationException(
                    [$"A story may have at most {RecommendationConstants.MaxHighlightedPerStory} spotlighted recommendations."]);
        }

        rec.IsHighlightedByAuthor = isHighlighted;
        await writeDb.SaveChangesAsync();
    });

    // ── Author lifecycle actions (WU-RecLifecycle) ───────────────────────────────

    public async Task RequestRevisionAsync(int recommendationId, string note, string bodyShown)
    {
        int userId = ActiveUser.RequireUserId();

        Recommendation flagged = await WriteTransaction.RunAsync(writeDb, async () =>
        {
            Recommendation rec = await LockAsStoryAuthorAsync(recommendationId);

            // "Correct" path — inapplicable to a removed rec (use Unblock first if reconsidering).
            if (rec.StatusId == RejectedStatusId)
                throw new UnauthorizedAccessException(
                    "This recommendation is removed. Unblock it before requesting a revision.");
            await RequireBodyShownAsync(recommendationId, bodyShown);

            string trimmedNote = note?.Trim() ?? string.Empty;
            if (PlainTextContent.IsBlank(trimmedNote))
                throw new RecommendationValidationException(
                    ["A revision request needs a note telling the recommender what to fix."]);
            if (trimmedNote.Length > MaxRevisionNoteLength)
                throw new RecommendationValidationException(
                    [$"The revision note must be {MaxRevisionNoteLength} characters or fewer."]);

            rec.StatusId = NeedsRevisionStatusId;
            rec.RevisionRequestNote = trimmedNote; // repeat requests overwrite the note
            // Flag invariant: leaving Live clears both curation flags (slots freed, not auto-restored).
            rec.IsHiddenGem = false;
            rec.IsHighlightedByAuthor = false;
            await writeDb.SaveChangesAsync();
            return rec;
        });

        if (flagged.RecommenderId is int recommenderId)
            await NotifyBestEffortAsync(
                () => notifications.NotifyRecommendationRevisionRequestedAsync(recommenderId, userId, flagged.StoryId),
                "RecommendationRevisionRequested", recommendationId);
    }

    // The load runs in the transaction too: the sweep below names each attribution it read, so one its reader dropped
    // meanwhile starts it over.
    public Task RemoveAsync(int recommendationId, string bodyShown) => WriteTransaction.RunAsync(writeDb, async () =>
    {
        Recommendation rec = await LockAsStoryAuthorAsync(recommendationId);

        if (rec.StatusId == RejectedStatusId) return; // already removed — idempotent
        await RequireBodyShownAsync(recommendationId, bodyShown);

        rec.StatusId = RejectedStatusId;
        rec.RevisionRequestNote = null;
        // Flag invariant: leaving Live clears both curation flags (slots freed, not auto-restored).
        rec.IsHiddenGem = false;
        rec.IsHighlightedByAuthor = false;
        // Removal trigger (owner ruling): a removed rec can't be displayed, so it can't be reminded or collect
        // credit — every reader's attribution naming it goes in this same save. UnblockAsync does not
        // restore them (accepted by owner ruling).
        await RecommendationAttribution.StageSweepAsync(writeDb, recommendationId);
        await writeDb.SaveChangesAsync();
        // Silent — no notification (matches the moderation model's silent-rejection stance).
    });

    public async Task UnblockAsync(int recommendationId)
    {
        int userId = ActiveUser.RequireUserId();

        Recommendation unblocked = await WriteTransaction.RunAsync(writeDb, async () =>
        {
            Recommendation rec = await LockAsStoryAuthorAsync(recommendationId);

            if (rec.StatusId != RejectedStatusId)
                throw new RecommendationValidationException(["Only a removed recommendation can be unblocked."]);

            rec.StatusId = ApprovedStatusId; // straight to live — the author already read it when removing
            await writeDb.SaveChangesAsync();
            return rec;
        });

        if (unblocked.RecommenderId is int recommenderId)
            await NotifyBestEffortAsync(
                () => notifications.NotifyRecommendationApprovedAsync(recommenderId, userId, unblocked.StoryId),
                "RecommendationApproved", recommendationId);
    }

    // ── Attribution (owner ruling — layer2-services.md §"Attribution") ─

    public async Task RecordSuccessAsync(int recommendationId)
    {
        int userId = ActiveUser.RequireUserId();

        Recommendation? rec = await writeDb.Recommendations
            .FirstOrDefaultAsync(r => r.RecommendationId == recommendationId);
        if (rec is null)
            throw new KeyNotFoundException($"Recommendation {recommendationId} not found.");

        // Kind (g): this method awards real site badges off a parent the caller might not be able to
        // see, so the visibility guard stays even though the attribution gate below is stricter. The
        // story's guard alone, not RecommendationVisibilityGuard: a Yes retried on a rec removed since is
        // answered below as already recorded, and the credit gate asks the rec's own state for a new one.
        await using (ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync())
            if (!await StoryVisibilityGuard.IsStoryVisibleAsync(readDb, ActiveUser, rec.StoryId))
                throw new KeyNotFoundException($"Recommendation {recommendationId} not found.");

        // Idempotent — composite PK prevents duplicates. A lingering attribution for this rec (a Yes
        // retried after its first save) is still consumed, so the prompt can never come back.
        Task<bool> AlreadyRecordedAsync() => writeDb.RecommendationSuccesses
            .AnyAsync(s => s.UserId == userId && s.RecommendationId == recommendationId);
        if (await AlreadyRecordedAsync())
        {
            await writeDb.UserStoryRecommendationSources
                .Where(s => s.UserId == userId && s.SourceRecommendationId == recommendationId)
                .ExecuteDeleteAsync();
            return;
        }

        // The credit gate (owner ruling): credit requires the caller's own
        // attribution for exactly this recommendation on its story — the row a card Read It Later or a
        // 90%-read direct link created — and a rec that is still displayable. Without it the success was
        // a faucet: any signed-in reader could credit any visible rec. Refused as not-found (kind (g)).
        if (rec.StatusId != ApprovedStatusId || rec.IsTakenDown)
            throw new KeyNotFoundException($"Recommendation {recommendationId} not found.");

        // Record + consume in one statement (owner ruling — the answered prompt never reappears). The
        // record exists only if this call consumed the attribution, so a concurrent Yes waits on the
        // row, finds it gone and records nothing; it then answers as it would after the winner.
        int recorded = await WriteTransaction.RunAsync(writeDb, () => writeDb.Database.ExecuteSqlAsync($"""
            WITH consumed AS (
                DELETE FROM user_story_recommendation_sources
                WHERE user_id = {userId} AND story_id = {rec.StoryId} AND source_recommendation_id = {recommendationId}
                RETURNING 1)
            INSERT INTO recommendation_successes (user_id, recommendation_id)
            SELECT {userId}, {recommendationId} WHERE EXISTS (SELECT 1 FROM consumed)
            ON CONFLICT (user_id, recommendation_id) DO NOTHING
            """));
        if (recorded == 0)
        {
            if (!await AlreadyRecordedAsync())
                throw new KeyNotFoundException($"Recommendation {recommendationId} not found.");
            return;
        }

        // Atomic delta after the insert commits (layer2-services.md counter rule — a tracked ++
        // is a read-modify-write that loses updates when concurrent readers trigger the same
        // recommendation). Gated on the insert's rows-affected, so a lost race never counts.
        await PostCommitCounter.MoveAsync(logger, nameof(Recommendation.SuccessfulRecCount), recommendationId, () => writeDb.Recommendations
            .Where(r => r.RecommendationId == recommendationId)
            .ExecuteUpdateAsync(s => s.SetProperty(
                r => r.SuccessfulRecCount, r => r.SuccessfulRecCount + 1)));

        // ── Tastemaker badge check (WU36; no-tiers model WU-StatBadgeProducers) ──────────────
        // Anti-self-farm: skip if the reader IS the recommender, or if the rec is anonymous.
        // Best-effort: badge failure must never propagate back to the calling UI.
        int? recommenderId = rec.RecommenderId;
        if (recommenderId.HasValue && recommenderId.Value != userId)
        {
            // Increment the per-recommender aggregate counter.
            await PostCommitCounter.MoveAsync(logger, nameof(UserStat.RecommendationSuccessesEarned), recommenderId.Value, () => writeDb.UserStats
                .Where(us => us.UserId == recommenderId.Value)
                .ExecuteUpdateAsync(s => s.SetProperty(
                    us => us.RecommendationSuccessesEarned,
                    us => us.RecommendationSuccessesEarned + 1)));

            try
            {
                // The success just stored earns it, not the counter, whose move may have failed.
                await badges.AwardAsync(recommenderId.Value, SiteBadges.Recommender, 1);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "Badge award failed for recommender {RecommenderId} after RecordSuccessAsync — swallowed.",
                    recommenderId.Value);
            }
        }
    }

    public async Task DismissHelpfulPromptAsync(int recommendationId)
    {
        int userId = ActiveUser.RequireUserId();

        // The X control: a clear of the caller's own row (owner ruling — never guarded), idempotent. Keyed by the
        // recommendation rather than the story so a stale prompt can't delete a newer attribution.
        await writeDb.UserStoryRecommendationSources
            .Where(s => s.UserId == userId && s.SourceRecommendationId == recommendationId)
            .ExecuteDeleteAsync();
    }
}
