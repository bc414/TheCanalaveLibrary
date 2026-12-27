namespace TheCanalaveLibrary.Core;

/// <summary>
/// Write side of the Recommendations service contract. Inherits the read interface so callers
/// that need both read and write inject only the narrowest applicable interface.
/// </summary>
public interface IRecommendationWriteService : IRecommendationReadService
{
    /// <summary>
    /// Submits a new recommendation. Sanitizes and validates the body (min
    /// <see cref="RecommendationConstants.MinLength"/> plain-text characters). Publishes
    /// immediately (<c>Approved</c> — WU-RecLifecycle: no pre-publication gate, by design) and
    /// best-effort notifies the story author. Self-recommendation (caller is the story's author)
    /// is rejected. One-per-user-per-story enforced by the DB unique index — duplicate submissions
    /// translate to a friendly validation error.
    /// </summary>
    /// <returns>The new <c>RecommendationId</c>.</returns>
    /// <exception cref="RecommendationValidationException">Body too short, self-recommendation, or a recommendation already exists for this user+story.</exception>
    /// <exception cref="KeyNotFoundException">Story not found.</exception>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    Task<int> SubmitAsync(RecommendationSubmitDto dto);

    /// <summary>
    /// Edits the body of an existing recommendation. Author-only. Re-sanitizes and re-validates.
    /// Editing a <c>NeedsRevision</c> recommendation automatically returns it to <c>Approved</c>
    /// (revision note cleared; story author best-effort notified), where its note is
    /// <see cref="UpdateRecommendationDto.RevisionNoteShown"/>: a request the caller has not seen is left as it is, and
    /// so is the text. Refused on <c>Rejected</c> recommendations — a removal is sticky until the story author unblocks it.
    /// </summary>
    /// <exception cref="RecommendationValidationException">Body too short, or a revision has been requested with a note other than the one shown.</exception>
    /// <exception cref="KeyNotFoundException">Recommendation not found.</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not the recommendation's author, or the recommendation is Rejected.</exception>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    Task EditAsync(UpdateRecommendationDto dto);

    /// <summary>
    /// Hard-deletes a recommendation. Author-only. Cascade deletes all
    /// <c>RecommendationLike</c> and <c>RecommendationDetail</c> rows. Refused on <c>Rejected</c>
    /// recommendations — the persisted Rejected row is the block record that keeps the
    /// one-per-user-per-story slot occupied (WU-RecLifecycle stickiness).
    /// </summary>
    /// <exception cref="KeyNotFoundException">Recommendation not found.</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not the recommendation's author, or the recommendation is Rejected.</exception>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    Task DeleteAsync(int recommendationId);

    /// <summary>
    /// Story-author action (WU-RecLifecycle "Correct" path): sends a recommendation back for
    /// revision with a required note. From <c>Approved</c> or <c>NeedsRevision</c> (repeat request
    /// overwrites the note). Sets <c>NeedsRevision</c> (publicly hidden), clears
    /// <c>IsHiddenGem</c>/<c>IsHighlightedByAuthor</c> (flag invariant — slots freed, not
    /// auto-restored), and best-effort notifies the recommender
    /// (<c>RecommendationRevisionRequested</c>). Not sticky — the recommender's edit auto-returns
    /// the recommendation to <c>Approved</c>.
    /// <para>
    /// <paramref name="bodyShown"/> is the recommendation's text as the caller's page showed it, here and in
    /// <see cref="RemoveAsync"/>: one whose recommender has changed it since is left as it is, and nobody is notified.
    /// </para>
    /// </summary>
    /// <exception cref="RecommendationValidationException">Note empty or too long, or the text is no longer the one shown.</exception>
    /// <exception cref="KeyNotFoundException">Recommendation not found.</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not the story's author, or the recommendation is Rejected.</exception>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    Task RequestRevisionAsync(int recommendationId, string note, string bodyShown);

    /// <summary>
    /// Story-author action (WU-RecLifecycle "Remove" path): removes a recommendation from the
    /// story. From <c>Approved</c> or <c>NeedsRevision</c> → <c>Rejected</c>. Silent (no
    /// notification), publicly hidden, and sticky: the recommender cannot edit, delete, or
    /// resubmit — only <see cref="UnblockAsync"/> reverses it. Clears the revision note and both
    /// curation flags, and deletes every reader's attribution naming it in the same save (owner
    /// ruling — a recommendation that can't be displayed can't be reminded or credited;
    /// unblocking does not restore them).
    /// </summary>
    /// <exception cref="RecommendationValidationException">The text is no longer the one shown.</exception>
    /// <exception cref="KeyNotFoundException">Recommendation not found.</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not the story's author.</exception>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    Task RemoveAsync(int recommendationId, string bodyShown);

    /// <summary>
    /// Story-author action: reverses a mistaken/reconsidered <see cref="RemoveAsync"/>. From
    /// <c>Rejected</c> only → straight to <c>Approved</c> (live). Best-effort notifies the
    /// recommender (<c>RecommendationApproved</c> — its only trigger). Curation flags are NOT
    /// restored (re-designate manually).
    /// </summary>
    /// <exception cref="RecommendationValidationException">Recommendation is not Rejected.</exception>
    /// <exception cref="KeyNotFoundException">Recommendation not found.</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not the story's author.</exception>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    Task UnblockAsync(int recommendationId);

    /// <summary>
    /// Likes a recommendation or takes the like back, as <paramref name="isLiked"/> says, whatever is stored
    /// by then; what is so already stays. Returns the stored denormalized count and the caller's like state.
    /// No notification — anti-addictive design (§6.11).
    /// A like requires the recommendation to be visible to the caller; an unlike is a clear and always
    /// succeeds, even when it or its story is now hidden (owner ruling). The response is a read and stays
    /// gated: an unlike of a hidden one, as of a missing one, returns <c>(LikeCount: 0, IsLiked: false)</c>.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Liking only: recommendation not found or not visible to the caller.</exception>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    Task<LikeResultDto> SetLikeAsync(int recommendationId, bool isLiked);

    /// <summary>
    /// Sets or clears the Hidden Gem designation on a recommendation. Recommender-only.
    /// Setting to <c>true</c> rejects when the caller already has
    /// <see cref="RecommendationConstants.MaxHiddenGemsPerUser"/> active Hidden Gems (reject-at-limit,
    /// no auto-evict). On successful set, fires a best-effort
    /// <c>INotificationProducer.NotifyStoryHiddenGemAsync</c> to the story author.
    /// </summary>
    /// <exception cref="RecommendationValidationException">Caller already holds the maximum Hidden Gems.</exception>
    /// <exception cref="KeyNotFoundException">Recommendation not found.</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not the recommendation's author.</exception>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    Task SetHiddenGemAsync(int recommendationId, bool isHiddenGem);

    /// <summary>
    /// Sets or clears the story author's spotlight on a recommendation. Story-author-only.
    /// Setting to <c>true</c> rejects when the story already has
    /// <see cref="RecommendationConstants.MaxHighlightedPerStory"/> spotlighted recommendations.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Recommendation not found.</exception>
    /// <exception cref="RecommendationValidationException">Story already has the maximum spotlighted count.</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not the story's author.</exception>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    Task SetHighlightedByAuthorAsync(int recommendationId, bool isHighlighted);

    /// <summary>
    /// The helpful prompt's <b>Yes</b> (spec §5.6, owner ruling): records that the recommendation
    /// helped the caller find the story — <c>SuccessfulRecCount</c> +1 and the recommender's badge
    /// credit — and consumes the caller's attribution in the same save, so the prompt never returns.
    /// <b>Requires the caller's attribution for this recommendation</b> (the
    /// credit-faucet fix): without one, or when the recommendation is not <c>Approved</c> or is taken
    /// down, it throws <see cref="KeyNotFoundException"/> and nothing changes. An already-recorded
    /// success is an idempotent no-op that still clears a lingering attribution row.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Recommendation not found or not visible, or the caller
    /// holds no attribution for it — indistinguishable on purpose.</exception>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    Task RecordSuccessAsync(int recommendationId);

    /// <summary>
    /// The helpful prompt's <b>X</b> — the decline (owner ruling): deletes the caller's attribution
    /// naming <paramref name="recommendationId"/> so the prompt never returns. A clear of the caller's
    /// own row, so no visibility guard runs (owner ruling); a no-op when no such row exists.
    /// </summary>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    Task DismissHelpfulPromptAsync(int recommendationId);
}
