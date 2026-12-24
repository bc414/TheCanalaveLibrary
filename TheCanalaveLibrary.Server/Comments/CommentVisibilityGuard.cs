using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Shared comment-visibility predicate, for the writes that name a comment by its id alone (a like, a
/// report) — conditionality kind (g) (<c>identity-and-authorization.md</c> §"Parent-visibility guards").
/// Resolves which of the four TPT contexts owns the comment and applies that context's guard. A hidden
/// context, a taken-down comment, a reply to one and an absent one all answer false (non-disclosure).
/// </summary>
public static class CommentVisibilityGuard
{
    /// <param name="liftTakedown">The report submission's alone, on the comment and on what it stands on.</param>
    public static async Task<bool> IsCommentVisibleAsync(
        ReadOnlyApplicationDbContext readDb, IActiveUserContext viewer, long commentId, bool liftTakedown = false)
    {
        string[] lifted = liftTakedown ? ["IsTakenDown"] : []; // elevated read: only when asked for

        // The thread reads show replies under their parent alone, so one whose parent the filter hides is in no thread.
        if (await readDb.BaseComments.IgnoreQueryFilters(lifted)
                .AnyAsync(c => c.CommentId == commentId && c.ParentCommentId != null && c.ParentComment == null))
            return false;

        if (await readDb.ChapterComments.IgnoreQueryFilters(lifted).Where(c => c.CommentId == commentId)
                .Select(c => (int?)c.ChapterId).FirstOrDefaultAsync() is int chapterId)
            return await StoryVisibilityGuard.IsChapterVisibleAsync(readDb, viewer, chapterId, liftTakedown);

        if (await readDb.BlogPostComments.IgnoreQueryFilters(lifted).Where(c => c.CommentId == commentId)
                .Select(c => (int?)c.BlogPostId).FirstOrDefaultAsync() is int blogPostId)
            return await BlogPostVisibilityGuard.IsBlogPostVisibleAsync(readDb, viewer, blogPostId, liftTakedown);

        if (await readDb.GroupComments.IgnoreQueryFilters(lifted).Where(c => c.CommentId == commentId)
                .Select(c => (int?)c.GroupId).FirstOrDefaultAsync() is int groupId)
            return await GroupVisibilityGuard.IsGroupVisibleAsync(readDb, viewer, groupId);

        if (await readDb.UserProfileComments.IgnoreQueryFilters(lifted).Where(c => c.CommentId == commentId)
                .Select(c => (int?)c.ProfileUserId).FirstOrDefaultAsync() is int profileUserId)
            return await ProfileVisibilityGuard.IsCommentWallVisibleAsync(readDb, viewer, profileUserId);

        return false;
    }
}
