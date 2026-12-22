using Microsoft.EntityFrameworkCore;
using Npgsql;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side write implementation for Comments. Inherits the read path via primary-constructor
/// chaining. Sanitizes all user HTML before persisting (layer2-services.md
/// §"User HTML Is Sanitized Once, On Save"). Edit is comment-author-only. Delete is
/// comment-author OR — chapter comments only — the story's author (WU-RecLifecycle author content
/// control; content-safety.md §"Author-Controlled Content Actions"). Moderator removal is the
/// separate ServerModerationWriteService soft-takedown/hard-delete path (WU34).
/// </summary>
public class ServerCommentWriteService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    ApplicationDbContext writeDb,
    IActiveUserContext activeUser,
    IHtmlSanitizationService sanitizer,
    IWriteRateLimitService rateLimit,
    INotificationProducer notifications,
    ILogger<ServerCommentWriteService> logger)
    : ServerCommentReadService(readDbFactory, activeUser), ICommentWriteService
{
    /// <summary>
    /// Kind (g) for comment likes, which are context-agnostic at the call site: resolves which of
    /// the four TPT contexts owns this comment and applies that context's guard. A hidden context, a
    /// taken-down comment and an absent one all answer false (non-disclosure).
    /// <para>
    /// Resolution runs on the <b>read</b> context, which also applies <c>BaseComment</c>'s
    /// <c>IsTakenDown</c> filter — so a moderator-removed comment resolves to no context and counts
    /// as hidden here. <c>writeDb</c> sees it and would have let the like through.
    /// </para>
    /// </summary>
    private async Task<bool> IsCommentContextVisibleAsync(long commentId)
    {
        await using ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync();

        if (await readDb.ChapterComments.Where(c => c.CommentId == commentId)
                .Select(c => (int?)c.ChapterId).FirstOrDefaultAsync() is int chapterId)
            return await StoryVisibilityGuard.IsChapterVisibleAsync(readDb, ActiveUser, chapterId);

        if (await readDb.BlogPostComments.Where(c => c.CommentId == commentId)
                .Select(c => (int?)c.BlogPostId).FirstOrDefaultAsync() is int blogPostId)
            return await BlogPostVisibilityGuard.IsBlogPostVisibleAsync(readDb, ActiveUser, blogPostId);

        if (await readDb.GroupComments.Where(c => c.CommentId == commentId)
                .Select(c => (int?)c.GroupId).FirstOrDefaultAsync() is int groupId)
            return await GroupVisibilityGuard.IsGroupVisibleAsync(readDb, ActiveUser, groupId);

        if (await readDb.UserProfileComments.Where(c => c.CommentId == commentId)
                .Select(c => (int?)c.ProfileUserId).FirstOrDefaultAsync() is int profileUserId)
            return await ProfileVisibilityGuard.IsProfileVisibleAsync(readDb, ActiveUser, profileUserId);

        // No context resolved: the comment is absent or taken down. Both are "not visible".
        return false;
    }

    /// <summary>
    /// Kind (g) enforcement for every comment write: you cannot comment on content you cannot see.
    /// <paramref name="isVisibleAsync"/> receives a read context, since <c>writeDb</c> carries none
    /// of the visibility filters and every existence check in this file therefore proves only that a
    /// row exists, never that the caller may see it.
    /// <para>
    /// Throws <see cref="KeyNotFoundException"/> with the caller's own not-found message so a hidden
    /// parent is indistinguishable from an absent one (non-disclosure rule).
    /// </para>
    /// </summary>
    private async Task RequireParentVisibleAsync(
        Func<ReadOnlyApplicationDbContext, Task<bool>> isVisibleAsync, string notFoundMessage)
    {
        await using ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync();
        if (!await isVisibleAsync(readDb))
            throw new KeyNotFoundException(notFoundMessage);
    }

    /// <summary>
    /// The profile owner's <c>AllowProfileComments</c> gate (WU-AccessGateSweep2 —
    /// <c>layer2-services.md</c> §"<c>AllowProfileComments</c> Gate"). Same enum and tiers as the
    /// <c>AllowPrivateMessages</c> gate in <c>ServerMessagingWriteService</c>; refusals are
    /// <see cref="CommentValidationException"/> (400 with user-facing detail), which the WASM client
    /// already reconstructs. Before this, the setting was honored only by the profile page hiding
    /// the wall — a direct POST bypassed it. Callers exempt the owner.
    /// </summary>
    private async Task EnforceProfileCommentPermissionAsync(int ownerId, int commenterId)
    {
        // jsonb complex property — a single-row projection, evaluated in C# below.
        SocialInteractionPermission? setting = await writeDb.Users
            .Where(u => u.Id == ownerId)
            .Select(u => (SocialInteractionPermission?)u.PrivacySettings.AllowProfileComments)
            .FirstOrDefaultAsync();
        if (setting is null)
            throw new KeyNotFoundException($"Profile user {ownerId} not found.");

        switch (setting.Value)
        {
            case SocialInteractionPermission.Public:
            case SocialInteractionPermission.UsersOnly:
                return; // posting already requires an authenticated caller

            case SocialInteractionPermission.Following:
                // The owner must follow the commenter (writeDb — constraint check, like messaging).
                bool ownerFollowsCommenter = await writeDb.FollowedUsers
                    .AnyAsync(f => f.UserId == ownerId && f.FollowedUserId == commenterId);
                if (!ownerFollowsCommenter)
                    throw new CommentValidationException(
                        ["This user only accepts profile comments from people they follow."]);
                return;

            case SocialInteractionPermission.Nobody:
            default: // unknown future tier — fail closed
                throw new CommentValidationException(["This user isn't accepting profile comments."]);
        }
    }

    /// <summary>The refusal for a reply to a reply (one-level threading).</summary>
    internal const string ReplyToReplyMessage = "Replies can only be made to top-level comments.";

    /// <summary>
    /// One-level threading, enforced here rather than only in the UI (WU-ParityAndRemaining,
    /// 2026-10-13 — layer2-services.md §"Group Comments — Per-Context Method Pattern"). A reply's parent must itself
    /// be top-level. <c>CommentSection</c> withholds Reply from replies, but a direct API call could
    /// create a depth-3 reply that no read path renders, and the owner-ruled reparent then promoted it to root
    /// when its parent was deleted. Each post method calls this after its own same-context parent
    /// check, so the parent is known to exist; the anonymous projection keeps "row missing" apart from
    /// "column null" (layer2-services.md §"Scalar projections").
    /// </summary>
    private async Task RequireTopLevelParentAsync(long parentCommentId)
    {
        var parent = await writeDb.BaseComments
            .Where(c => c.CommentId == parentCommentId)
            .Select(c => new { c.ParentCommentId })
            .FirstOrDefaultAsync();
        if (parent?.ParentCommentId is not null)
            throw new CommentValidationException([ReplyToReplyMessage]);
    }

    /// <summary>
    /// Resolves the parent comment's author for a reply, or null for a top-level comment or a
    /// SET-NULL'd (deleted) parent author. Used only by the best-effort notification blocks.
    /// </summary>
    private async Task<int?> GetParentAuthorIdAsync(long? parentCommentId)
    {
        if (parentCommentId is not long pid) return null;
        return await writeDb.BaseComments
            .Where(c => c.CommentId == pid)
            .Select(c => c.UserId)
            .FirstOrDefaultAsync();
    }

    private const string ParentCommentForeignKey = "fk_base_comments_base_comments_parent_comment_id";

    /// <summary>
    /// Saves a new comment. A context or parent comment deleted after the post's checks fails the insert's
    /// FK (23503), answered as the not-found those checks give after the delete.
    /// </summary>
    private async Task SaveNewCommentAsync(string contextForeignKey, string contextNotFound, string parentNotFound)
    {
        try
        {
            await writeDb.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, contextForeignKey))
        {
            throw new KeyNotFoundException(contextNotFound);
        }
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, ParentCommentForeignKey))
        {
            throw new KeyNotFoundException(parentNotFound);
        }
    }

    public async Task<long> PostChapterCommentAsync(PostChapterCommentDto dto)
    {
        if (ActiveUser.UserId is not int userId)
            throw new InvalidOperationException("Posting a comment requires an authenticated user.");
        rateLimit.EnsureAllowed(WriteActionKind.Comment, userId);

        List<string> errors = dto.CanSave();
        if (errors.Count > 0) throw new CommentValidationException(errors);

        // Verify the chapter exists AND that this user may see it — an existence check on the
        // unfiltered writeDb would happily accept a draft chapter of a Draft/Rejected/taken-down
        // story, persisting a comment and notifying its author that someone guessed the id.
        bool chapterExists = await writeDb.Chapters.AnyAsync(c => c.ChapterId == dto.ChapterId);
        if (!chapterExists)
            throw new KeyNotFoundException($"Chapter {dto.ChapterId} not found.");

        await RequireParentVisibleAsync(
            readDb => StoryVisibilityGuard.IsChapterVisibleAsync(readDb, ActiveUser, dto.ChapterId),
            $"Chapter {dto.ChapterId} not found.");

        // If replying, verify the parent belongs to the same chapter.
        if (dto.ParentCommentId.HasValue)
        {
            bool parentOnSameChapter = await writeDb.ChapterComments
                .AnyAsync(cc =>
                    cc.CommentId == dto.ParentCommentId.Value
                    && cc.ChapterId == dto.ChapterId);
            if (!parentOnSameChapter)
                throw new KeyNotFoundException(
                    $"Parent comment {dto.ParentCommentId} not found on chapter {dto.ChapterId}.");
            await RequireTopLevelParentAsync(dto.ParentCommentId.Value);
        }

        string sanitizedText = sanitizer.Sanitize(dto.CommentText);

        ChapterComment comment = new()
        {
            ChapterId        = dto.ChapterId,
            ParentCommentId  = dto.ParentCommentId,
            UserId           = userId,
            CommentText      = sanitizedText,
            IsSpoiler        = dto.IsSpoiler,
            DatePosted       = DateTime.UtcNow
        };

        writeDb.ChapterComments.Add(comment);
        await SaveNewCommentAsync("fk_chapter_comments_chapters_chapter_id", $"Chapter {dto.ChapterId} not found.",
            $"Parent comment {dto.ParentCommentId} not found on chapter {dto.ChapterId}.");

        // Increment CommentsWritten counter (layer2-services.md §"UserStats Updates").
        await writeDb.UserStats.Where(us => us.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.CommentsWritten, us => us.CommentsWritten + 1));

        // Best-effort post-commit notifications (WU-B2): story author (NewStoryComment) + parent
        // author on replies (CommentReply, relatedId = context chapterId — current behavior; the old
        // "RelatedEntityId is int" reason stopped being true at WU-InertFeatures' bigint widen).
        // Reply/container-suppress + null-skip rules:
        // layer2-services.md §"Comment & blog-post semantic methods".
        try
        {
            int? storyAuthorId = await writeDb.Chapters
                .Where(c => c.ChapterId == dto.ChapterId)
                .Select(c => c.Story.AuthorId)
                .FirstOrDefaultAsync();
            int? parentAuthorId = await GetParentAuthorIdAsync(dto.ParentCommentId);

            bool ownerIsParentAuthor = parentAuthorId is int pa && storyAuthorId == pa;
            if (storyAuthorId is int ownerId && !ownerIsParentAuthor)
                await notifications.NotifyNewStoryCommentAsync(ownerId, userId, dto.ChapterId);
            if (parentAuthorId is int parentId)
                await notifications.NotifyCommentReplyAsync(parentId, userId, dto.ChapterId);
        }
        catch (Exception ex)
        {
            // Notification failure must never roll back the primary action.
            logger.LogWarning(ex,
                "Chapter-comment notification failed for comment {CommentId} on chapter {ChapterId}",
                comment.CommentId, dto.ChapterId);
        }

        return comment.CommentId;
    }

    public async Task<long> PostBlogPostCommentAsync(PostBlogPostCommentDto dto)
    {
        if (ActiveUser.UserId is not int userId)
            throw new InvalidOperationException("Posting a comment requires an authenticated user.");
        rateLimit.EnsureAllowed(WriteActionKind.Comment, userId);

        List<string> errors = dto.CanSave();
        if (errors.Count > 0) throw new CommentValidationException(errors);

        // Verify the blog post exists AND is visible to this user (kind (g)) — otherwise anyone
        // holding a guessed id could comment on an unpublished draft.
        bool postExists = await writeDb.BlogPosts.AnyAsync(p => p.BlogPostId == dto.BlogPostId);
        if (!postExists)
            throw new KeyNotFoundException($"Blog post {dto.BlogPostId} not found.");

        await RequireParentVisibleAsync(
            readDb => BlogPostVisibilityGuard.IsBlogPostVisibleAsync(readDb, ActiveUser, dto.BlogPostId),
            $"Blog post {dto.BlogPostId} not found.");

        // If replying, verify the parent belongs to the same blog post.
        if (dto.ParentCommentId.HasValue)
        {
            bool parentOnSamePost = await writeDb.BlogPostComments
                .AnyAsync(bc =>
                    bc.CommentId == dto.ParentCommentId.Value
                    && bc.BlogPostId == dto.BlogPostId);
            if (!parentOnSamePost)
                throw new KeyNotFoundException(
                    $"Parent comment {dto.ParentCommentId} not found on blog post {dto.BlogPostId}.");
            await RequireTopLevelParentAsync(dto.ParentCommentId.Value);
        }

        string sanitizedText = sanitizer.Sanitize(dto.CommentText);

        // Note: BlogPostComment has no IsSpoiler property — spoiler lives on the post itself
        // (ProfileBlogPost.HasSpoilers). Only ChapterComment extends BaseComment with IsSpoiler.
        BlogPostComment comment = new()
        {
            BlogPostId      = dto.BlogPostId,
            ParentCommentId = dto.ParentCommentId,
            UserId          = userId,
            CommentText     = sanitizedText,
            DatePosted      = DateTime.UtcNow
        };

        writeDb.BlogPostComments.Add(comment);
        await SaveNewCommentAsync("fk_blog_post_comments_blog_posts_blog_post_id", $"Blog post {dto.BlogPostId} not found.",
            $"Parent comment {dto.ParentCommentId} not found on blog post {dto.BlogPostId}.");

        // Increment CommentsWritten counter (layer2-services.md §"UserStats Updates").
        await writeDb.UserStats.Where(us => us.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.CommentsWritten, us => us.CommentsWritten + 1));

        // Best-effort post-commit notifications (WU-B2): blog post author (NewCommentOnBlog — TPT
        // root, covers profile and group posts) + parent author on replies (CommentReply,
        // relatedId = context blogPostId). Rules: layer2-services.md §"Comment & blog-post
        // semantic methods".
        try
        {
            int? blogAuthorId = await writeDb.BlogPosts
                .Where(b => b.BlogPostId == dto.BlogPostId)
                .Select(b => b.AuthorId)
                .FirstOrDefaultAsync();
            int? parentAuthorId = await GetParentAuthorIdAsync(dto.ParentCommentId);

            bool ownerIsParentAuthor = parentAuthorId is int pa && blogAuthorId == pa;
            if (blogAuthorId is int ownerId && !ownerIsParentAuthor)
                await notifications.NotifyNewBlogCommentAsync(ownerId, userId, dto.BlogPostId);
            if (parentAuthorId is int parentId)
                await notifications.NotifyCommentReplyAsync(parentId, userId, dto.BlogPostId);
        }
        catch (Exception ex)
        {
            // Notification failure must never roll back the primary action.
            logger.LogWarning(ex,
                "Blog-comment notification failed for comment {CommentId} on blog post {BlogPostId}",
                comment.CommentId, dto.BlogPostId);
        }

        return comment.CommentId;
    }

    public async Task<long> PostGroupCommentAsync(PostGroupCommentDto dto)
    {
        if (ActiveUser.UserId is not int userId)
            throw new InvalidOperationException("Posting a comment requires an authenticated user.");
        rateLimit.EnsureAllowed(WriteActionKind.Comment, userId);

        List<string> errors = dto.CanSave();
        if (errors.Count > 0) throw new CommentValidationException(errors);

        // Verify the group exists AND is visible to this user (kind (g)). Without the guard the
        // read/write asymmetry was stark: GetGroupCommentsAsync now hides an M-audience group's wall
        // from a mature-off viewer, but that same viewer could still seed the wall they can't read.
        bool groupExists = await writeDb.Groups.AnyAsync(g => g.GroupId == dto.GroupId);
        if (!groupExists)
            throw new KeyNotFoundException($"Group {dto.GroupId} not found.");

        await RequireParentVisibleAsync(
            readDb => GroupVisibilityGuard.IsGroupVisibleAsync(readDb, ActiveUser, dto.GroupId),
            $"Group {dto.GroupId} not found.");

        // If replying, verify the parent belongs to the same group.
        if (dto.ParentCommentId.HasValue)
        {
            bool parentOnSameGroup = await writeDb.GroupComments
                .AnyAsync(gc =>
                    gc.CommentId == dto.ParentCommentId.Value
                    && gc.GroupId == dto.GroupId);
            if (!parentOnSameGroup)
                throw new KeyNotFoundException(
                    $"Parent comment {dto.ParentCommentId} not found on group {dto.GroupId}.");
            await RequireTopLevelParentAsync(dto.ParentCommentId.Value);
        }

        string sanitizedText = sanitizer.Sanitize(dto.CommentText);

        // No IsSpoiler on group comments — spoilers are a chapter-only concept.
        GroupComment comment = new()
        {
            GroupId         = dto.GroupId,
            ParentCommentId = dto.ParentCommentId,
            UserId          = userId,
            CommentText     = sanitizedText,
            DatePosted      = DateTime.UtcNow
        };

        writeDb.GroupComments.Add(comment);
        await SaveNewCommentAsync("fk_group_comments_groups_group_id", $"Group {dto.GroupId} not found.",
            $"Parent comment {dto.ParentCommentId} not found on group {dto.GroupId}.");

        // Increment CommentsWritten counter (layer2-services.md §"UserStats Updates").
        await writeDb.UserStats.Where(us => us.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.CommentsWritten, us => us.CommentsWritten + 1));

        // Best-effort post-commit notification (WU-B2): replies only — a group wall has no single
        // comment-owner and no NotifyForNewComment membership flag, so top-level group comments
        // generate nothing (settled 2026-07-25). Reply relatedId = context groupId.
        try
        {
            int? parentAuthorId = await GetParentAuthorIdAsync(dto.ParentCommentId);
            if (parentAuthorId is int parentId)
                await notifications.NotifyCommentReplyAsync(parentId, userId, dto.GroupId);
        }
        catch (Exception ex)
        {
            // Notification failure must never roll back the primary action.
            logger.LogWarning(ex,
                "Group-comment reply notification failed for comment {CommentId} in group {GroupId}",
                comment.CommentId, dto.GroupId);
        }

        return comment.CommentId;
    }

    public async Task<long> PostUserProfileCommentAsync(PostUserProfileCommentDto dto)
    {
        if (ActiveUser.UserId is not int userId)
            throw new InvalidOperationException("Posting a comment requires an authenticated user.");
        rateLimit.EnsureAllowed(WriteActionKind.Comment, userId);

        List<string> errors = dto.CanSave();
        if (errors.Count > 0) throw new CommentValidationException(errors);

        // Verify the profile user exists AND that their wall is visible to this user (kind (g)).
        // GetUserProfileCommentsAsync has called ProfileVisibilityGuard since WU-AccessGate; this
        // write never did, so a Private profile still received wall comments plus a notification.
        bool profileUserExists = await writeDb.Users.AnyAsync(u => u.Id == dto.ProfileUserId);
        if (!profileUserExists)
            throw new KeyNotFoundException($"Profile user {dto.ProfileUserId} not found.");

        await RequireParentVisibleAsync(
            readDb => ProfileVisibilityGuard.IsProfileVisibleAsync(readDb, ActiveUser, dto.ProfileUserId),
            $"Profile user {dto.ProfileUserId} not found.");

        // The owner's AllowProfileComments setting — AFTER the visibility guard, so a hidden profile
        // stays an indistinguishable not-found rather than a "not accepting comments" refusal.
        // The owner always posts on their own wall.
        if (userId != dto.ProfileUserId)
            await EnforceProfileCommentPermissionAsync(dto.ProfileUserId, userId);

        // If replying, verify the parent belongs to the same profile wall.
        if (dto.ParentCommentId.HasValue)
        {
            bool parentOnSameProfile = await writeDb.UserProfileComments
                .AnyAsync(uc =>
                    uc.CommentId == dto.ParentCommentId.Value
                    && uc.ProfileUserId == dto.ProfileUserId);
            if (!parentOnSameProfile)
                throw new KeyNotFoundException(
                    $"Parent comment {dto.ParentCommentId} not found on profile {dto.ProfileUserId}.");
            await RequireTopLevelParentAsync(dto.ParentCommentId.Value);
        }

        string sanitizedText = sanitizer.Sanitize(dto.CommentText);

        // No IsSpoiler on profile-wall comments — spoilers are a chapter-only concept.
        UserProfileComment comment = new()
        {
            ProfileUserId   = dto.ProfileUserId,
            ParentCommentId = dto.ParentCommentId,
            UserId          = userId,
            CommentText     = sanitizedText,
            DatePosted      = DateTime.UtcNow
        };

        writeDb.UserProfileComments.Add(comment);
        await SaveNewCommentAsync("fk_user_profile_comments_users_profile_user_id", $"Profile user {dto.ProfileUserId} not found.",
            $"Parent comment {dto.ParentCommentId} not found on profile {dto.ProfileUserId}.");

        // Increment CommentsWritten counter (layer2-services.md §"UserStats Updates").
        await writeDb.UserStats.Where(us => us.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.CommentsWritten, us => us.CommentsWritten + 1));

        // Best-effort post-commit notifications (WU-B2): profile owner (NewCommentOnYourProfile —
        // dto.ProfileUserId IS the owner, no lookup) + parent author on replies (CommentReply,
        // relatedId = context profileUserId). Rules: layer2-services.md §"Comment & blog-post
        // semantic methods".
        try
        {
            int? parentAuthorId = await GetParentAuthorIdAsync(dto.ParentCommentId);

            bool ownerIsParentAuthor = parentAuthorId is int pa && dto.ProfileUserId == pa;
            if (!ownerIsParentAuthor)
                await notifications.NotifyNewProfileCommentAsync(dto.ProfileUserId, userId);
            if (parentAuthorId is int parentId)
                await notifications.NotifyCommentReplyAsync(parentId, userId, dto.ProfileUserId);
        }
        catch (Exception ex)
        {
            // Notification failure must never roll back the primary action.
            logger.LogWarning(ex,
                "Profile-comment notification failed for comment {CommentId} on profile {ProfileUserId}",
                comment.CommentId, dto.ProfileUserId);
        }

        return comment.CommentId;
    }

    public async Task EditCommentAsync(UpdateCommentDto dto)
    {
        if (ActiveUser.UserId is not int userId)
            throw new InvalidOperationException("Editing a comment requires an authenticated user.");

        List<string> errors = dto.CanSave();
        if (errors.Count > 0) throw new CommentValidationException(errors);

        BaseComment? comment = await writeDb.BaseComments
            .FirstOrDefaultAsync(c => c.CommentId == dto.CommentId);
        if (comment is null)
            throw new KeyNotFoundException($"Comment {dto.CommentId} not found.");

        if (comment.UserId != userId)
            throw new UnauthorizedAccessException(
                "You can only edit your own comments.");

        // Spoilers are chapter-only. The base-set query materializes the TPT child, so the type test
        // is on the loaded row; null means "leave the flag alone" (WU-ParityAndRemaining).
        ChapterComment? chapterComment = comment as ChapterComment;
        if (dto.IsSpoiler is not null && chapterComment is null)
            throw new CommentValidationException([SpoilerNotChapterMessage]);

        string sanitizedText = sanitizer.Sanitize(dto.CommentText);
        bool textChanged = sanitizedText != comment.CommentText;
        bool spoilerChanged = dto.IsSpoiler is bool spoiler && chapterComment!.IsSpoiler != spoiler;

        // An identical re-save writes nothing: "(edited)" marks a real change only
        // (layer2-services.md §"Group Comments — Per-Context Method Pattern").
        if (!textChanged && !spoilerChanged) return;

        comment.CommentText = sanitizedText;
        if (spoilerChanged) chapterComment!.IsSpoiler = dto.IsSpoiler!.Value;
        comment.DateEdited = DateTime.UtcNow;
        await writeDb.SaveChangesAsync();
    }

    /// <summary>The refusal for a spoiler flag on a non-chapter comment.</summary>
    internal const string SpoilerNotChapterMessage = "Only chapter comments can be marked as spoilers.";

    public async Task DeleteCommentAsync(long commentId)
    {
        if (ActiveUser.UserId is not int userId)
            throw new InvalidOperationException("Deleting a comment requires an authenticated user.");

        BaseComment? comment = await writeDb.BaseComments
            .FirstOrDefaultAsync(c => c.CommentId == commentId);
        if (comment is null)
            throw new KeyNotFoundException($"Comment {commentId} not found.");

        // Authorization: comment-author OR (WU-RecLifecycle author-content-control) the author of
        // the story the comment's chapter belongs to. Only ChapterComment links to a story — the
        // other three comment types stay comment-author-only. Co-authors deliberately excluded
        // until the dormant CoAuthor feature is built. See content-safety.md
        // §"Author-Controlled Content Actions".
        if (comment.UserId != userId)
        {
            bool isStoryAuthorOfChapterComment = await writeDb.ChapterComments
                .AnyAsync(cc => cc.CommentId == commentId
                    && cc.Chapter.Story.AuthorId == userId);
            if (!isStoryAuthorOfChapterComment)
                throw new UnauthorizedAccessException(
                    "You can only delete your own comments, or comments on your own stories.");
        }

        // Hard delete, invisible by design — no tombstone, no placeholder (owner ruling; rule:
        // cross-cutting.md §"Delete Policy Summary"). DB FKs handle the rest:
        //  • ParentCommentId SET NULL  → replies become flat top-level comments.
        //  • CommentLike CASCADE       → likes removed.
        int? authorId = comment.UserId;
        writeDb.BaseComments.Remove(comment);
        await writeDb.SaveChangesAsync();

        // Decrement CommentsWritten counter for the comment's author (layer2-services.md §"UserStats Updates").
        if (authorId.HasValue)
        {
            await writeDb.UserStats.Where(us => us.UserId == authorId.Value)
                .ExecuteUpdateAsync(s => s.SetProperty(us => us.CommentsWritten, us => us.CommentsWritten - 1));
        }
    }

    public async Task<LikeResultDto> ToggleLikeAsync(long commentId)
    {
        if (ActiveUser.UserId is not int userId)
            throw new InvalidOperationException("Liking a comment requires an authenticated user.");

        // Load comment + its existing CommentLike row for this user in one round-trip.
        BaseComment? comment = await writeDb.BaseComments
            .Include(c => c.Likes.Where(l => l.UserId == userId))
            .FirstOrDefaultAsync(c => c.CommentId == commentId);
        if (comment is null)
            throw new KeyNotFoundException($"Comment {commentId} not found.");

        CommentLike? existingLike = comment.Likes.FirstOrDefault();

        // Kind (g), raise only: a new like must be refused when the content hosting the comment is
        // invisible — and, because writeDb bypasses BaseComment's IsTakenDown filter, when the
        // comment itself has been removed by a moderator. An existing like row makes this call an
        // unlike, a clear on the caller's own row, which is never guarded (owner ruling); there
        // the answer decides only what the response may carry (below).
        bool contextVisible = await IsCommentContextVisibleAsync(commentId);
        if (existingLike is null && !contextVisible)
            throw new KeyNotFoundException($"Comment {commentId} not found.");

        // Both halves resolve a concurrent double toggle in the statement: the loser's insert or delete
        // lands 0 rows instead of a 500, answers as the toggle would alone, and moves no counter.
        bool nowLiked = existingLike is null;
        int delta;
        try
        {
            delta = await WriteTransaction.RunAsync(writeDb, async () => nowLiked
                ? await writeDb.Database.ExecuteSqlAsync($"""
                    INSERT INTO comment_likes (comment_id, user_id) VALUES ({commentId}, {userId})
                    ON CONFLICT (comment_id, user_id) DO NOTHING
                    """)
                : -await writeDb.CommentLikes
                    .Where(l => l.CommentId == commentId && l.UserId == userId)
                    .ExecuteDeleteAsync());
        }
        // The comment was deleted after the load: the same answer as a missing one.
        catch (Exception ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_comment_likes_base_comments_comment_id"))
        {
            throw new KeyNotFoundException($"Comment {commentId} not found.");
        }
        // No notification generated — anti-addictive design (§6.11).

        // Atomic counter update — see layer2-services.md §"Counter mutation rule" for why
        // ExecuteUpdateAsync is used here instead of tracked read-modify-write.
        if (delta != 0)
            await writeDb.BaseComments
                .Where(c => c.CommentId == commentId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.LikeCount, c => c.LikeCount + delta));

        // A clear's response is a read and stays gated (identity-and-authorization.md §"Raises vs
        // clears"): the unlike on a now-hidden comment has landed, but its aggregate is not disclosed.
        if (!contextVisible)
            return new LikeResultDto(0, false);

        // Re-read the landed value (layer2-services.md §"Counter mutation rule"): "loaded value +
        // delta" was a pre-update read, wrong whenever another like landed in between — the same
        // fix the blog-post sibling already had. Unclamped: only drift can make it negative,
        // and the reconciler heals that (a floor would hide it — an owner ruling's reasoning).
        int landed = await writeDb.BaseComments
            .Where(c => c.CommentId == commentId)
            .Select(c => c.LikeCount)
            .FirstOrDefaultAsync();
        return new LikeResultDto(landed, nowLiked);
    }
}
