using Microsoft.EntityFrameworkCore;
using Npgsql;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side write implementation for Polls (owner ruling, requirements settled 2026-07-12).
/// <para>
/// <b>Security model:</b> site polls are gated on the shared <c>ActiveUser.RequireModerator()</c>
/// (Moderator or Admin — Admin does not inherit Moderator); blog-post polls on
/// <c>ownerId == ActiveUser.UserId</c>. UI affordances are convenience only; these service gates
/// are the control.
/// </para>
/// <para>
/// <b>Config lock:</b> once any vote exists, <c>AllowMultiple</c>/<c>ResultsVisibility</c>/
/// <c>AnonymityMode</c>/<c>DateOpened</c> are frozen (<see cref="PollValidationException"/> on
/// mismatch) — prevents retroactive anonymity exposure and multi→single vote invalidation. The
/// <c>AllowMultiple</c> half is also held by the data (an owner ruling's <c>ConfigLocked</c> rider,
/// WU-PollVoteIntegrity 2026-10-13): each vote row's FK <c>(poll_id, allow_multiple)</c> →
/// <c>base_polls</c> has no ON UPDATE action, so no write can change the mode under a vote. The other
/// three fields are the service check only.
/// </para>
/// <para>
/// <b>Of two writes at once, the second is decided on what the first stored:</b> an edit, a close, a delete and
/// a vote lock the poll before they read it, and a vote the voter's account before that. So a vote never
/// meets the schema's own guards, which hold for any other writer: the FK above and, for the single
/// choice (owner ruling), the generated <c>single_choice_poll_id</c>, unique with <c>user_id</c>
/// (<c>layer2-services.md</c> §"Check-then-act posture").
/// </para>
/// <para>
/// <b>Edit notification:</b> a material edit (name/description/option change) to a voted-on poll
/// stamps <c>LastEditedAt</c>; <c>PollEditNotificationSweeper</c> notifies voters after the
/// 30-minute quiet period. No inline notification here — edits burst.
/// </para>
/// </summary>
public class ServerPollWriteService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    ApplicationDbContext writeDb,
    IActiveUserContext activeUser,
    IWriteRateLimitService rateLimit)
    : ServerPollReadService(readDbFactory, activeUser), IPollWriteService
{
    /// <summary>The config-lock error for a vote-mode change.</summary>
    public const string VoteModeLockedMessage = "Vote mode is locked once votes exist.";

    private const string BlogPostForeignKey = "fk_blog_post_polls_base_blog_posts_blog_post_id";

    public async Task<int> CreateSitePollAsync(PollEditDto dto)
    {
        int userId = ActiveUser.RequireModerator();
        rateLimit.EnsureAllowed(WriteActionKind.ContentCreate, userId);

        ValidateOrThrow(dto);
        DateTime now = DateTime.UtcNow;
        EnsureClosesAfterOpen(dto.DateClosed, dto.DateOpened ?? now);

        SitePoll poll = new() { IsArchived = false };
        ApplyCreate(poll, dto, userId, now);

        writeDb.Polls.Add(poll);
        await writeDb.SaveChangesAsync();
        return poll.PollId;
    }

    public async Task<int> CreateBlogPostPollAsync(int blogPostId, PollEditDto dto)
    {
        if (ActiveUser.UserId is not int userId)
            throw new InvalidOperationException("Creating a poll requires an authenticated user.");
        rateLimit.EnsureAllowed(WriteActionKind.ContentCreate, userId);

        // Write context is unfiltered; anonymous-type projection distinguishes "post missing"
        // from "authorless post" (layer2-services.md scalar-projection rule).
        var post = await writeDb.BlogPosts
            .Where(b => b.BlogPostId == blogPostId)
            .Select(b => new { b.AuthorId })
            .FirstOrDefaultAsync();
        if (post is null)
            throw new KeyNotFoundException($"Blog post {blogPostId} not found.");
        if (post.AuthorId != userId)
            throw new UnauthorizedAccessException("You can only add polls to your own blog posts.");

        ValidateOrThrow(dto);
        DateTime now = DateTime.UtcNow;
        EnsureClosesAfterOpen(dto.DateClosed, dto.DateOpened ?? now);

        BlogPostPoll poll = new() { BlogPostId = blogPostId };
        ApplyCreate(poll, dto, userId, now);

        writeDb.Polls.Add(poll);
        try
        {
            await writeDb.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, BlogPostForeignKey))
        {
            // The post was deleted after the check: the same answer as a missing post.
            throw new KeyNotFoundException($"Blog post {blogPostId} not found.");
        }
        return poll.PollId;
    }

    // The load and every check run in the retried transaction too: they decide what the edit writes, so a
    // retry decides again from the database's rows.
    public Task UpdatePollAsync(int pollId, PollEditDto dto) =>
        WriteTransaction.RunAsync(writeDb, () => ApplyEditAsync(pollId, dto));

    /// <summary><see cref="UpdatePollAsync"/>'s work, inside its transaction.</summary>
    private async Task ApplyEditAsync(int pollId, PollEditDto dto)
    {
        // Locked until the commit, before it is read: a second edit waits, then finds the options the first added, and
        // a poll deleted meanwhile answers as a missing one.
        await writeDb.Database.ExecuteSqlAsync($"SELECT 1 FROM base_polls WHERE poll_id = {pollId} FOR NO KEY UPDATE");
        BasePoll poll = await LoadAuthorizedPollWithOptionsAsync(pollId);

        DateTime now = DateTime.UtcNow;
        if (PollRules.StatusFor(poll.DateOpened, poll.DateClosed, now) == PollStatus.Closed)
            throw new PollValidationException("Closed polls cannot be edited.");

        ValidateOrThrow(dto);
        // dto.DateOpened == null keeps the stored open date, which CanSave cannot see.
        EnsureClosesAfterOpen(dto.DateClosed, dto.DateOpened ?? poll.DateOpened);

        int[] existingOptionIds = poll.PollOptions.Select(o => o.PollOptionId).ToArray();
        bool hasVotes = existingOptionIds.Length > 0 && await writeDb.PollVotes
            .AnyAsync(v => existingOptionIds.Contains(v.PollOptionId));

        // Retained option ids must belong to this poll (a foreign id would silently steal votes).
        List<int> retainedIds = dto.Options
            .Where(o => o.PollOptionId is not null)
            .Select(o => o.PollOptionId!.Value)
            .ToList();
        if (retainedIds.Except(existingOptionIds).Any())
            throw new PollValidationException("An option in the update does not belong to this poll.");

        if (hasVotes)
        {
            // Config lock (settled 2026-07-12): the three config fields + DateOpened freeze once
            // any vote exists. dto.DateOpened == null means "keep as-is".
            List<string> lockErrors = [];
            if (dto.AllowMultiple != poll.AllowMultiple)
                lockErrors.Add(VoteModeLockedMessage);
            if (dto.ResultsVisibility != poll.ResultsVisibility)
                lockErrors.Add("Results visibility is locked once votes exist.");
            if (dto.AnonymityMode != poll.AnonymityMode)
                lockErrors.Add("Anonymity is locked once votes exist.");
            if (dto.DateOpened is DateTime opened && opened != poll.DateOpened)
                lockErrors.Add("The open date is locked once votes exist.");
            if (lockErrors.Count > 0) throw new PollValidationException(lockErrors);
        }

        // An option the edit neither lists nor removes, one added since the editor was opened, stays with its votes.
        List<PollOption> unretained = poll.PollOptions.Where(o => !retainedIds.Contains(o.PollOptionId)).ToList();
        List<PollOption> removed = unretained.Where(o => dto.RemovedOptionVotes.ContainsKey(o.PollOptionId)).ToList();
        List<PollOption> unlisted = unretained.Except(removed).OrderBy(o => o.SortOrder).ToList();
        if (unlisted.Find(u => dto.Options.Any(o => o.Text.Trim() == u.Text)) is PollOption taken)
            throw new PollValidationException(
                $"The option \"{taken.Text}\" was added to this poll after you opened it. Rename or remove yours.");
        List<PollOptionEditDto> options =
            [.. dto.Options, .. unlisted.Select(o => new PollOptionEditDto(o.PollOptionId, o.Text))];

        // Material-change detection BEFORE mutating (name/description/option set — reorder alone
        // is not material; it doesn't change what anyone voted for).
        Dictionary<int, PollOption> byId = poll.PollOptions.ToDictionary(o => o.PollOptionId);
        bool materialChange =
            poll.PollName != dto.PollName.Trim()
            || (poll.Description ?? "") != (dto.Description?.Trim() ?? "")
            || removed.Count > 0                                                 // deletions
            || dto.Options.Any(o => o.PollOptionId is null)                      // additions
            || dto.Options.Any(o => o.PollOptionId is int id
                                    && byId[id].Text != o.Text.Trim());          // renames

        poll.PollName = dto.PollName.Trim();
        poll.Description = string.IsNullOrWhiteSpace(dto.Description) ? null : dto.Description.Trim();
        if (dto.DateOpened is DateTime newOpened) poll.DateOpened = newOpened;
        poll.DateClosed = dto.DateClosed;
        if (!hasVotes)
        {
            poll.ResultsVisibility = dto.ResultsVisibility;
            poll.AnonymityMode = dto.AnonymityMode;
        }

        // AllowMultiple is half of base_polls' alternate key (the vote rows' mode-FK target), and EF holds
        // a key property read-only once saved, so a pre-vote mode change is written set-based
        // (layer1-data-model.md §"Column Conventions").
        if (!hasVotes && dto.AllowMultiple != poll.AllowMultiple)
            await writeDb.Polls
                .Where(p => p.PollId == poll.PollId)
                .ExecuteUpdateAsync(set => set.SetProperty(p => p.AllowMultiple, dto.AllowMultiple));

        if (materialChange && hasVotes)
            poll.LastEditedAt = now;   // sweep picks this up after the 30-min quiet period

        // Options reconcile. The (PollId, SortOrder) and (PollId, Text) unique indexes are
        // non-deferred, so reorders/renames go through a staged sequence inside the transaction:
        // 1) delete removed options; 2) retained options give up their text and sort order for
        // temporary ones nothing collides with: a negative sort order (finals are >= 0) and a text
        // led by a space (finals are trimmed); 3) inserts + final texts and sort orders. Without the
        // temporary text, two options trading texts is a cycle that EF refuses to save.
        if (removed.Count > 0)
        {
            int[] removedIds = [.. removed.Select(o => o.PollOptionId)];
            var voted = await writeDb.PollOptions
                .Where(o => removedIds.Contains(o.PollOptionId))
                .OrderBy(o => o.SortOrder)
                .Select(o => new { o.PollOptionId, o.Text, Votes = o.Votes.Count() })
                .ToListAsync();
            List<string> notAgreedTo = [.. voted
                .Where(o => o.Votes > dto.RemovedOptionVotes[o.PollOptionId])
                .Select(o => $"The option \"{o.Text}\" has {o.Votes} {(o.Votes == 1 ? "vote" : "votes")} by now, which would be "
                    + "deleted with it. Save again to remove it all the same.")];
            if (notAgreedTo.Count > 0) throw new PollValidationException(notAgreedTo);

            writeDb.PollOptions.RemoveRange(removed);   // votes cascade
            await writeDb.SaveChangesAsync();
        }

        for (int i = 0; i < options.Count; i++)
        {
            if (options[i].PollOptionId is int id)
            {
                PollOption existing = byId[id];
                existing.Text = $" {id}";
                existing.SortOrder = -(i + 1);
            }
        }
        await writeDb.SaveChangesAsync();

        for (int i = 0; i < options.Count; i++)
        {
            if (options[i].PollOptionId is int id)
            {
                byId[id].Text = options[i].Text.Trim();
                byId[id].SortOrder = i;
            }
            else
                writeDb.PollOptions.Add(new PollOption
                {
                    PollId = poll.PollId,
                    Text = options[i].Text.Trim(),
                    SortOrder = i,
                });
        }
        await writeDb.SaveChangesAsync();
    }

    public Task ClosePollAsync(int pollId) => WriteTransaction.RunAsync(writeDb, async () =>
    {
        // Locked as an edit locks it, before it is read: a close or an edit of its dates at that moment comes first.
        await writeDb.Database.ExecuteSqlAsync($"SELECT 1 FROM base_polls WHERE poll_id = {pollId} FOR NO KEY UPDATE");
        BasePoll poll = await LoadAuthorizedPollWithOptionsAsync(pollId);

        DateTime now = DateTime.UtcNow;
        if (PollRules.StatusFor(poll.DateOpened, poll.DateClosed, now) != PollStatus.Open)
            throw new PollValidationException("Only an open poll can be closed.");

        poll.DateClosed = now;
        await writeDb.SaveChangesAsync();
    });

    public async Task SetSitePollArchivedAsync(int pollId, bool archived)
    {
        ActiveUser.RequireModerator();

        SitePoll? poll = await writeDb.Polls.OfType<SitePoll>()
            .FirstOrDefaultAsync(p => p.PollId == pollId);
        if (poll is null)
            throw new KeyNotFoundException($"Site poll {pollId} not found.");

        poll.IsArchived = archived;
        await writeDb.SaveChangesAsync();
    }

    public Task DeletePollAsync(int pollId) => WriteTransaction.RunAsync(writeDb, async () =>
    {
        // Locked as an edit locks it, before it is read: the delete names each option it read, and takes them before
        // the poll, so an edit under way would otherwise remove one of them or deadlock with it.
        await writeDb.Database.ExecuteSqlAsync($"SELECT 1 FROM base_polls WHERE poll_id = {pollId} FOR NO KEY UPDATE");
        BasePoll poll = await LoadAuthorizedPollWithOptionsAsync(pollId);

        // Tracked TPT delete: EF issues child-then-base DELETE in one transaction; options and
        // votes cascade (ExecuteDeleteAsync is unsupported on TPT base-type sets — WU31.5).
        writeDb.Polls.Remove(poll);
        await writeDb.SaveChangesAsync();
    });

    public async Task<PollDto?> VoteAsync(int pollId, int[] optionIds, bool voteAnonymously, PollAnonymityMode anonymityShown)
    {
        if (ActiveUser.UserId is not int userId)
            throw new InvalidOperationException("Voting requires an authenticated user.");
        // Owner ruling: every call spends one token — a vote, a change and a retraction are this
        // one method. Before any DB work, so a vote on a missing or hidden poll spends one too.
        rateLimit.EnsureAllowed(WriteActionKind.Vote, userId);

        bool isWithdrawal = await WriteTransaction.RunAsync(writeDb, () =>
            StoreVoteAsync(pollId, userId, [.. optionIds.Distinct()], voteAnonymously, anonymityShown));

        // The response is a read and applies the same kind-(g) guard. After a withdrawal from a poll
        // the caller can no longer see it is null: the clear landed, and the hidden poll's content
        // and tallies are not disclosed. After a raise it can only come back null if the parent post
        // was hidden between the check and here (author unpublished it, or a mod took it down
        // mid-vote) — report that as the poll being gone rather than returning null.
        PollDto? refreshed = await GetPollAsync(pollId);
        if (refreshed is null && !isWithdrawal)
            throw new KeyNotFoundException($"Poll {pollId} not found.");
        return refreshed;
    }

    /// <summary><see cref="VoteAsync"/>'s work, inside its transaction. Returns whether it only took back votes
    /// of the caller's own.</summary>
    private async Task<bool> StoreVoteAsync(
        int pollId, int userId, int[] picked, bool voteAnonymously, PollAnonymityMode anonymityShown)
    {
        // Both locked until the commit, before anything is read. The voter's account, since one who has not voted here
        // has no other row to lock: a second vote of theirs waits, then replaces what the first stored. And the poll,
        // in a lock its voters share: an edit or a delete waits for the vote, or the vote waits and finds what it left.
        await writeDb.Database.ExecuteSqlAsync($"""
            SELECT 1 FROM "AspNetUsers" WHERE id = {userId} FOR NO KEY UPDATE;
            SELECT 1 FROM base_polls WHERE poll_id = {pollId} FOR SHARE
            """);

        var poll = await writeDb.Polls
            .Where(p => p.PollId == pollId)
            .Select(p => new
            {
                p.AllowMultiple, p.AnonymityMode, p.DateOpened, p.DateClosed,
                BlogPostId = p is BlogPostPoll ? (int?)((BlogPostPoll)p).BlogPostId : null,
                OptionIds = p.PollOptions.Select(o => o.PollOptionId).ToArray(),
            })
            .FirstOrDefaultAsync();
        if (poll is null)
            throw new KeyNotFoundException($"Poll {pollId} not found.");

        // IsAnonymous is only meaningful under VoterChoice; forced false otherwise so a later
        // display never has stray flags to honor.
        bool isAnonymous = poll.AnonymityMode == PollAnonymityMode.VoterChoice && voteAnonymously;

        // Load first, diff, then decide (owner ruling — identity-and-authorization.md §"Raises
        // vs clears"). Replace semantics: the new set fully supersedes the viewer's votes on this
        // poll (empty = retract all). Kept rows also refresh IsAnonymous — re-voting is how a
        // VoterChoice voter flips their own visibility.
        List<PollVote> existing = await writeDb.PollVotes
            .Where(v => v.PollId == pollId && v.UserId == userId)
            .ToListAsync();

        // A pure withdrawal — the caller holds votes here, and the payload only drops some or all of
        // them without flipping a kept row's anonymity — is a clear of the caller's own rows. With
        // no existing vote there is nothing to withdraw, so the guard runs and a hidden poll answers
        // exactly like a missing one.
        bool isWithdrawal = existing.Count > 0
            && picked.All(id => existing.Any(v => v.PollOptionId == id))
            && existing.Where(v => picked.Contains(v.PollOptionId)).All(v => v.IsAnonymous == isAnonymous);

        // Kind (g), raise only: you cannot vote on a poll hanging off a post you cannot see. This is
        // the write half and the more damaging one — a vote on someone's draft sets
        // ConfigLocked, which freezes AllowMultiple/ResultsVisibility/AnonymityMode before the
        // author ever publishes. writeDb is unfiltered, so the existence check above proves nothing
        // about visibility; the guard needs the read context. Same message as a missing poll
        // (non-disclosure). Any raise in the payload guards the whole call, before any mutation.
        if (poll.BlogPostId is int parentId && !isWithdrawal)
        {
            await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();
            if (!await BlogPostVisibilityGuard.IsBlogPostVisibleAsync(readDb, ActiveUser, parentId))
                throw new KeyNotFoundException($"Poll {pollId} not found.");
        }

        // Not a visibility guard: the Open window is the poll's own rule and binds withdrawals too.
        if (PollRules.StatusFor(poll.DateOpened, poll.DateClosed, DateTime.UtcNow) != PollStatus.Open)
            throw new PollValidationException("This poll is not open for voting.");

        // Before the options are checked: that refusal would have the page read the poll again without a word on this.
        if (poll.AnonymityMode != anonymityShown && picked.Length > 0 && !isWithdrawal)
            throw new PollValidationException(poll.AnonymityMode switch
            {
                PollAnonymityMode.Public => "This poll now shows the name of everyone who votes.",
                PollAnonymityMode.VoterChoice => "This poll now shows the name of everyone who votes, unless they choose to hide it.",
                _ => "This poll no longer shows the names of those who vote.",
            } + " That was changed after you opened it, so your vote was not saved. Vote again if you still want to.");

        if (picked.Except(poll.OptionIds).Any())
            throw new PollValidationException("One of the selected options does not belong to this poll.");
        if (!poll.AllowMultiple && picked.Length > 1)
            throw new PollValidationException("This poll allows a single choice.");

        foreach (PollVote vote in existing.Where(v => !picked.Contains(v.PollOptionId)))
            writeDb.PollVotes.Remove(vote);
        foreach (PollVote vote in existing.Where(v => picked.Contains(v.PollOptionId)))
            vote.IsAnonymous = isAnonymous;
        writeDb.PollVotes.AddRange(picked.Except(existing.Select(v => v.PollOptionId))
            .Select(optionId => new PollVote
            {
                PollId = pollId, PollOptionId = optionId, UserId = userId,
                AllowMultiple = poll.AllowMultiple, IsAnonymous = isAnonymous,
            }));

        await writeDb.SaveChangesAsync();
        return isWithdrawal;
    }

    // ── Private helpers ──────────────────────────────────────────────────────────

    /// <summary>Cleans the texts first, as the context would only at the save: the options must differ as they are
    /// stored, and an edit compares each text with the stored one to tell whether its voters are told.</summary>
    private static void ValidateOrThrow(PollEditDto dto)
    {
        dto.PollName = PlainText.Clean(dto.PollName);
        dto.Description = PlainText.Stored(dto.Description, "Description"); // CanSave takes a blank one, stored as none
        dto.Options = [.. dto.Options.Select(o => o with { Text = PlainText.Clean(o.Text) })];

        List<string> errors = dto.CanSave();
        if (errors.Count > 0) throw new PollValidationException(errors);
    }

    /// <summary>
    /// The close date must follow the <b>effective</b> open date. <see cref="PollEditDto.CanSave"/>
    /// compares only when both dates are sent, so a create that leaves the open date to "now" with a
    /// close date already past, or an update that keeps the stored open date and moves the close date
    /// before it, used to persist <c>date_closed &lt; date_opened</c>. Since WU-SchemaHardening
    /// <c>ck_base_polls_dates</c> refuses that row, so this check is what turns it into a 400 instead
    /// of the constraint's 500. Same message and the same strict <c>&lt;=</c> as <c>CanSave</c>.
    /// </summary>
    private static void EnsureClosesAfterOpen(DateTime? dateClosed, DateTime effectiveOpened)
    {
        if (dateClosed is DateTime closed && closed <= effectiveOpened)
            throw new PollValidationException(PollEditDto.CloseBeforeOpenMessage);
    }

    private void ApplyCreate(BasePoll poll, PollEditDto dto, int ownerId, DateTime now)
    {
        poll.OwnerId = ownerId;
        poll.PollName = dto.PollName.Trim();
        poll.Description = string.IsNullOrWhiteSpace(dto.Description) ? null : dto.Description.Trim();
        poll.DateOpened = dto.DateOpened ?? now;
        poll.DateClosed = dto.DateClosed;
        poll.AllowMultiple = dto.AllowMultiple;
        poll.ResultsVisibility = dto.ResultsVisibility;
        poll.AnonymityMode = dto.AnonymityMode;
        for (int i = 0; i < dto.Options.Count; i++)
            poll.PollOptions.Add(new PollOption { Text = dto.Options[i].Text.Trim(), SortOrder = i });
    }

    /// <summary>
    /// Loads the poll (tracked, with options) and enforces the manage gate: site polls →
    /// moderator/admin; blog-post polls → owner. Throws KeyNotFound / UnauthorizedAccess.
    /// An ownerless blog-post poll (owner deleted, owner ruling) is manageable by no one.
    /// </summary>
    private async Task<BasePoll> LoadAuthorizedPollWithOptionsAsync(int pollId)
    {
        BasePoll? poll = await writeDb.Polls
            .Include(p => p.PollOptions)
            .FirstOrDefaultAsync(p => p.PollId == pollId);
        if (poll is null)
            throw new KeyNotFoundException($"Poll {pollId} not found.");

        if (poll is SitePoll)
        {
            ActiveUser.RequireModerator();
        }
        else
        {
            // Pattern, never `UserId != OwnerId`: null != null is false in C#, so an anonymous caller
            // would pass this gate on an ownerless poll (owner ruling — NULL owner = nobody).
            if (poll.OwnerId is not int ownerId || ActiveUser.UserId != ownerId)
                throw new UnauthorizedAccessException("You can only manage your own polls.");
        }

        return poll;
    }
}
