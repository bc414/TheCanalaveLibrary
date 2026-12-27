namespace TheCanalaveLibrary.Core;

/// <summary>
/// Write side of Polls. Per-context creation methods (site vs blog post) follow the
/// per-context method pattern (<c>layer2-services.md</c> "Group Comments — Per-Context Method
/// Pattern") — the two contexts differ in their authorization check.
///
/// <para><b>Permissions:</b> site polls — moderators/admins only. Blog-post polls — the post's
/// author. Voting — any authenticated user. All gates are service-enforced; UI affordances are
/// convenience only.</para>
///
/// <para><b>Config lock:</b> once any vote exists, <c>AllowMultiple</c>/<c>ResultsVisibility</c>/
/// <c>AnonymityMode</c>/<c>DateOpened</c> are frozen — <see cref="UpdatePollAsync"/> throws
/// <see cref="PollValidationException"/> if they differ. Name/description/options stay editable
/// while open; material edits to a voted-on poll stamp <c>LastEditedAt</c> for the 30-minute
/// quiet-period notification sweep (<c>PollEditNotificationSweeper</c>).</para>
/// </summary>
public interface IPollWriteService : IPollReadService
{
    /// <summary>Creates a site poll. Moderator/admin only.</summary>
    Task<int> CreateSitePollAsync(PollEditDto dto);

    /// <summary>Creates a poll attached to a blog post. Post author only.</summary>
    Task<int> CreateBlogPostPollAsync(int blogPostId, PollEditDto dto);

    /// <summary>
    /// Updates name/description/dates/options (and config fields while unvoted). Closed polls are
    /// not editable. Options are reconciled by id: null-id = new, <see cref="PollEditDto.RemovedOptionVotes"/> =
    /// deleted with no more votes than it names (<see cref="PollValidationException"/> where there are more), and a
    /// stored option the edit names in neither stays, after those listed.
    /// </summary>
    Task UpdatePollAsync(int pollId, PollEditDto dto);

    /// <summary>Manually closes an open poll now (stamps <c>DateClosed = UtcNow</c>).</summary>
    Task ClosePollAsync(int pollId);

    /// <summary>Archives/unarchives a site poll (display-only; orthogonal to closed). Moderator/admin only.</summary>
    Task SetSitePollArchivedAsync(int pollId, bool archived);

    /// <summary>Deletes a poll and (cascade) its options and votes.</summary>
    Task DeletePollAsync(int pollId);

    /// <summary>
    /// Replaces the caller's votes on <paramref name="pollId"/> with <paramref name="optionIds"/>
    /// (empty = retract all). Single-choice polls accept at most one id. Only while Open.
    /// <paramref name="voteAnonymously"/> is honored only when the poll's anonymity mode is
    /// <c>VoterChoice</c>. Of two calls of one caller at once, the later is stored whole. Returns the refreshed
    /// viewer-relative poll.
    /// <para>
    /// <paramref name="anonymityShown"/> is the anonymity mode the caller's page showed: a vote is refused where the
    /// poll has another by now, so that no name is shown that the page said would not be. Taking votes back is not.
    /// </para>
    /// <para>
    /// Kind (g), raise only (owner ruling): adding a vote, or flipping the anonymity of a kept
    /// one, requires the parent blog post to be visible to the caller. A <b>pure withdrawal</b> —
    /// dropping some or all of the caller's existing votes, nothing else — is a clear and succeeds
    /// even when the post is now hidden; the response is a read and stays gated, so it is
    /// <c>null</c> when the caller can no longer see the poll. With no existing vote there is nothing
    /// to withdraw: a hidden poll answers like a missing one. The Open window binds withdrawals too.
    /// </para>
    /// </summary>
    /// <returns>The refreshed poll, or <c>null</c> where the change is stored and the poll is not in the answer: the caller
    /// can no longer see it, or it could not be read. Reading it tells which.</returns>
    /// <exception cref="KeyNotFoundException">Poll not found, or (anything but a withdrawal) its parent post is not visible to the caller.</exception>
    /// <exception cref="PollValidationException">Poll not open; anonymity mode not the one shown; option not on this
    /// poll; several options on a single-choice poll.</exception>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    /// <exception cref="WriteRateLimitExceededException">The caller's <see cref="WriteActionKind.Vote"/>
    /// bucket is empty (owner ruling). Every call spends a token, a retraction included, before
    /// any other check.</exception>
    Task<PollDto?> VoteAsync(int pollId, int[] optionIds, bool voteAnonymously, PollAnonymityMode anonymityShown);
}
