using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Deletes an account: a <b>hard delete of the <c>User</c> row</b>, producing the survival set an owner
/// ruling ratified as the site's erasure policy (<c>cross-cutting.md</c> §"Delete Policy Summary" →
/// "Account deletion"). Authored content survives anonymized through the database's <c>SET NULL</c>
/// edges, personal data goes through its <c>CASCADE</c> edges, and this service does the rest, in one
/// transaction:
/// <list type="number">
/// <item><b>Before the delete</b>, with the user row locked so nothing new lands on them, it resolves the User-rooted <c>RESTRICT</c> edges (see
/// IdentityConfigurations.cs and FollowingConfigurations.cs): the comments on the user's profile go
/// through their base rows, notifications they caused lose their source, and follows and vouches they
/// received are deleted.</item>
/// <item><b>Reports on what this destroys are closed here</b> (an owner ruling's sub-edge, picked by
/// WU-ModerationIntegrity 2026-09-30 — at the source, not by a reconciler): the open reports about the
/// user themselves and about the comments on their profile, via
/// <see cref="ReportLedger.CloseForDestroyedTargetsAsync"/>. Reports the user <em>filed</em> or was
/// answerable for survive with those FKs nulled (SET NULL — the report row is the audit ledger).</item>
/// <item><b>After the save</b>, it deletes the conversations the deletion left with no participant
/// (owner ruling), first closing open reports on their messages. A conversation where the other person
/// remains survives intact: she keeps the thread, and the user's messages lose their sender. The
/// user's conversation rows are locked before the delete, so two participants deleting at once are
/// serialized and the second one's emptiness check sees the first one's delete.</item>
/// <item><b>After the commit</b>, outside the execution strategy, it takes the comments on the user's profile,
/// the follows of and by them and their favorites off the other members' counts, and their likes and their word that a
/// recommendation helped them off the counts shown on what they gave them to, and deletes the user's avatar blob
/// (owner ruling): the path is captured inside the transaction, since the row that names it goes
/// with the user, and the delete is best-effort, with the daily orphan sweep as the backstop. The covers
/// of the user's stories stay: the stories survive anonymized.</item>
/// </list>
/// <para>Server-only (the static-SSR <c>DeletePersonalData</c> page and the dev endpoint resolve it by
/// type); it has no Core interface.</para>
/// </summary>
public class UserDeletionService(
    ApplicationDbContext writeDb,
    IImageStorageService imageStorage,
    ILogger<UserDeletionService> logger)
{
    /// <summary>
    /// Deletes a user and all their associated data, correctly handling
    /// complex foreign key constraints before the delete operation.
    /// </summary>
    /// <param name="userId">The ID of the user to delete.</param>
    /// <returns>True if the user was deleted, false if not found.</returns>
    public async Task<bool> DeleteUserAsync(int userId)
    {
        // The avatar path the committed attempt saw (owner ruling). Declared out here so the blob
        // delete can run after the strategy returns: a retried delegate must not re-delete, and a blob
        // delete cannot roll back with a failed commit.
        string? avatarPath = null;

        // Whose and what content's counts the rows that go with the account stood in, as the committed attempt saw them.
        List<int?> wallCommentWriters = [], favoritedAuthors = [];
        List<int> followers = [], followed = [];
        List<long> likedComments = [];
        List<int> likedBlogPosts = [], likedRecommendations = [], helpfulRecommendations = [];

        bool deleted = await WriteTransaction.RunAsync(writeDb, async () =>
        {
            // Reset per attempt, so only the attempt that commits decides what is deleted.
            avatarPath = null;

            // --- 0. LOCK THE USER ROW, to the end of the transaction ---
            // Every row that names this user through a foreign key checks it with FOR KEY SHARE, which
            // FOR UPDATE blocks. A wall comment, follow, vouch or notification posted mid-deletion would
            // otherwise land after steps 1–4 cleared its RESTRICT edge and fail the user delete (23001);
            // now it waits, then finds the user gone: a notification leaves them out, the others fail
            // their own FK check.
            await writeDb.Database.ExecuteSqlAsync(
                $"""SELECT 1 FROM "AspNetUsers" WHERE id = {userId} FOR UPDATE""");

            var user = await writeDb.Users.FirstOrDefaultAsync(u => u.Id == userId);

            if (user == null)
            {
                return false; // User not found
            }

            // --- 1. HANDLE 'UserProfileComment' CONFLICT ---
            // Rule: UserProfileComment.ProfileUserId is set to 'Restrict' (the in-schema precedent for
            // an owner ruling's content-parent posture).
            // Action: delete all comments left on this user's profile through their base rows
            // (TptDelete — the one shape every content-parent delete uses; never materialized). Only
            // their ids are read first: step 1b closes the reports against them.
            List<long> commentIdsOnProfile = await writeDb.UserProfileComments
                .Where(c => c.ProfileUserId == userId)
                .Select(c => c.CommentId)
                .ToListAsync();
            wallCommentWriters = await TptDelete.ProfileWallCommentsAsync(writeDb, userId);

            // --- 1b. CLOSE THE REPORTS ON WHAT THIS DESTROYS (an owner ruling's sub-edge) ---
            // Reports have no FK to their target, so they would survive as Open rows the queue can never
            // show or resolve. Closed silently as ResolvedNoAction with no moderator (ReportLedger's doc
            // says why). The user's authored stories, posts and recommendations survive (SET NULL), so
            // reports on them stay open — those targets still exist and can still be acted on.
            await ReportLedger.CloseForDestroyedTargetsAsync(writeDb, ReportedEntityType.Comment,
                commentIdsOnProfile,
                // Not "its owner's": the comment's author is the commenter, whose account survives — and
                // whose per-user history (ReportedUserId) is where a moderator reads this note.
                "Closed automatically: the reported comment was on a profile whose account was deleted.");
            await ReportLedger.CloseForDestroyedTargetsAsync(writeDb, ReportedEntityType.User,
                [userId],
                "Closed automatically: the reported account was deleted.");

            // --- 2. HANDLE 'Notification' CONFLICT ---
            // Rule: Notification.SourceUserId is set to 'Restrict'.
            // Action: Manually set SourceUserId to NULL for all notifications sent by this user.
            await writeDb.Notifications
                .Where(n => n.SourceUserId == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.SourceUserId, (int?)null));

            // --- 3. HANDLE 'FollowedUser' CONFLICT ---
            // Rule: FollowedUser.FollowedUserId is set to 'Restrict'.
            // Action: Manually delete all 'Follow' entries where this user *is the one being followed*.
            var followsOnUser = await writeDb.FollowedUsers
                .Where(f => f.FollowedUserId == userId)
                .ToListAsync();
            writeDb.FollowedUsers.RemoveRange(followsOnUser);
            followers = [.. followsOnUser.Select(f => f.UserId)];
            // The user's own follows, favorites and likes, and their word that a recommendation helped them, would
            // cascade. Deleted here instead, so that each count loses exactly what this took: a follow, a favorite or
            // a like taken back at this moment has moved its count itself.
            followed = await writeDb.Database.SqlQuery<int>(
                $"""DELETE FROM followed_users WHERE user_id = {userId} RETURNING followed_user_id AS "Value" """).ToListAsync();
            favoritedAuthors = await writeDb.Database.SqlQuery<int?>(
                $"""
                DELETE FROM user_story_interactions i USING stories s
                WHERE i.user_id = {userId} AND i.is_favorite AND s.story_id = i.story_id
                RETURNING s.author_id AS "Value"
                """).ToListAsync();
            likedComments = await writeDb.Database.SqlQuery<long>(
                $"""DELETE FROM comment_likes WHERE user_id = {userId} RETURNING comment_id AS "Value" """).ToListAsync();
            likedBlogPosts = await writeDb.Database.SqlQuery<int>(
                $"""DELETE FROM blog_post_likes WHERE user_id = {userId} RETURNING blog_post_id AS "Value" """).ToListAsync();
            likedRecommendations = await writeDb.Database.SqlQuery<int>(
                $"""DELETE FROM recommendation_likes WHERE user_id = {userId} RETURNING recommendation_id AS "Value" """).ToListAsync();
            helpfulRecommendations = await writeDb.Database.SqlQuery<int>(
                $"""DELETE FROM recommendation_successes WHERE user_id = {userId} RETURNING recommendation_id AS "Value" """).ToListAsync();

            // --- 4. HANDLE 'Vouch' CONFLICT ---
            // Rule: Vouch.VouchedUserId is set to 'Restrict' (VouchingUserId side is Cascade).
            // Action: Manually delete vouches received by this user.
            var vouchesReceived = writeDb.Vouches
                .Where(v => v.VouchedUserId == userId);
            writeDb.Vouches.RemoveRange(vouchesReceived);

            // --- 5. CAPTURE AND LOCK THE USER'S CONVERSATIONS (for step 8) ---
            // Read before the delete: the participant rows cascade away with the user, after which
            // nothing links these conversations to this account. Index-backed (the participant FK index
            // on user_id).
            // Locked, because step 8 is a check-then-act under READ COMMITTED: if the other participant
            // is being deleted at the same time, each transaction's NOT EXISTS still sees the other's
            // uncommitted participant row, neither deletes the conversation, and both commit an empty
            // one that nothing reaches later. With the row lock the second deletion waits here, and its
            // step 8 then sees the first one's committed delete. NO KEY UPDATE is the weakest lock two
            // deleters conflict on, and the id order keeps two deleters who share several conversations from
            // deadlocking on them (cross-cutting.md §"Account deletion"). A message being sent takes it too, and
            // its sender's account first, as here, or the two would deadlock.
            List<int> conversationIds = await writeDb.Database
                .SqlQuery<int>($"""
                    SELECT c.conversation_id AS "Value"
                    FROM conversations c
                    WHERE c.conversation_id IN (
                        SELECT p.conversation_id FROM conversation_participants p WHERE p.user_id = {userId})
                    ORDER BY c.conversation_id
                    FOR NO KEY UPDATE OF c
                    """)
                .ToListAsync();

            // --- 6. DELETE THE USER ---
            // A HARD delete, and that is load-bearing (an owner ruling's GDPR posture): severing every
            // FK is what makes the surviving content anonymous data rather than personal data. Never
            // soften this into an anonymize-in-place, and never keep a deleted_user → old_user_id
            // mapping for support or any other purpose — either turns anonymization into
            // pseudonymization (cross-cutting.md §"Account deletion").
            // The database now handles every remaining 'Cascade'/'SetNull' rule, including the
            // UserStat 1-to-1 Cascade and the poll votes' SET NULL (owner ruling: votes survive anonymized).
            // The avatar's path goes with this row, so it is captured first (owner ruling). The row was loaded
            // above, so this costs no query.
            avatarPath = user.ProfilePictureRelativeUrl;
            writeDb.Users.Remove(user);

            // --- 7. SAVE ---
            await writeDb.SaveChangesAsync();

            // --- 8. DELETE THE CONVERSATIONS THIS LEFT EMPTY (owner ruling) ---
            // After the save, because the participant rows vanish only with the user row — so this is
            // set-based SQL, not a tracked delete. Scoped to the conversations captured in step 5: an
            // implementation refinement of the owner's "remove conversations with no remaining
            // participants" that keeps the statement O(this user's conversations) instead of an
            // anti-join over the whole table. Account deletion is the only designed producer of an
            // empty conversation, and step 5's lock serializes two deletions of one conversation's
            // participants, so cleaning up at the source is exhaustive; no sweeper exists.
            if (conversationIds.Count > 0)
            {
                IQueryable<Conversation> emptied = writeDb.Conversations
                    .Where(c => conversationIds.Contains(c.ConversationId) && !c.ConversationParticipants.Any());

                // Open reports on the messages about to go (the owner ruling's class step 1b closes): only the
                // reported message ids are read, never the whole thread.
                List<long> reportedMessageIds = await writeDb.Reports
                    .Where(r => r.ReportedEntityType == ReportedEntityType.Message
                                && (r.ReportStatusId == ReportStatusEnum.Open
                                    || r.ReportStatusId == ReportStatusEnum.UnderReview)
                                && writeDb.PrivateMessages.Any(m => m.MessageId == r.ReportedEntityId
                                    && emptied.Any(c => c.ConversationId == m.ConversationId)))
                    .Select(r => r.ReportedEntityId)
                    .Distinct()
                    .ToListAsync();
                await ReportLedger.CloseForDestroyedTargetsAsync(writeDb, ReportedEntityType.Message,
                    reportedMessageIds,
                    "Closed automatically: both participants in the reported message's conversation deleted their accounts.");

                // Messages cascade with their conversation (private_messages.conversation_id CASCADE).
                await emptied.ExecuteDeleteAsync();
            }

            return true;
        });

        // --- 9. MOVE THE COUNTERS OF THE MEMBERS AND THE CONTENT THAT STAY ---
        if (deleted)
        {
            await DeletedContentCounters.CommentsAsync(logger, writeDb, userId, wallCommentWriters);
            await DeletedContentCounters.FavoritesAsync(logger, writeDb, userId, favoritedAuthors);
            await PostCommitCounter.MoveAsync(logger, nameof(UserStat.AuthorsFollowed), userId, () => writeDb.UserStats
                .Where(us => followers.Contains(us.UserId))
                .ExecuteUpdateAsync(s => s.SetProperty(us => us.AuthorsFollowed, us => us.AuthorsFollowed - 1)));
            await PostCommitCounter.MoveAsync(logger, nameof(UserStat.FollowerCount), userId, () => writeDb.UserStats
                .Where(us => followed.Contains(us.UserId))
                .ExecuteUpdateAsync(s => s.SetProperty(us => us.FollowerCount, us => us.FollowerCount - 1)));
            await PostCommitCounter.MoveAsync(logger, nameof(BaseComment.LikeCount), userId, () => writeDb.BaseComments
                .Where(c => likedComments.Contains(c.CommentId))
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.LikeCount, c => c.LikeCount - 1)));
            await PostCommitCounter.MoveAsync(logger, nameof(BaseBlogPost.LikeCount), userId, () => writeDb.BlogPosts
                .Where(b => likedBlogPosts.Contains(b.BlogPostId))
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.LikeCount, b => b.LikeCount - 1)));
            await PostCommitCounter.MoveAsync(logger, nameof(Recommendation.LikeCount), userId, () => writeDb.Recommendations
                .Where(r => likedRecommendations.Contains(r.RecommendationId))
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.LikeCount, r => r.LikeCount - 1)));
            await PostCommitCounter.MoveAsync(logger, nameof(Recommendation.SuccessfulRecCount), userId, () => writeDb.Recommendations
                .Where(r => helpfulRecommendations.Contains(r.RecommendationId))
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.SuccessfulRecCount, r => r.SuccessfulRecCount - 1)));
        }

        // --- 10. DELETE THE AVATAR BLOB (owner ruling) ---
        // After the commit, outside the retry. Best-effort: the account is already gone, so a failed
        // delete leaves an orphan for the daily sweep (ImageOrphanSweeper) and must not fail the
        // deletion. The user's story covers are NOT deleted: those stories survive anonymized (owner ruling),
        // so their rows still name the covers.
        if (deleted && avatarPath is not null)
        {
            try
            {
                await imageStorage.DeleteAsync(avatarPath);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "Best-effort delete of deleted user {UserId}'s avatar {ImagePath} failed — blob orphaned; the orphan sweep collects it",
                    userId, avatarPath);
            }
        }

        return deleted;
    }
}
