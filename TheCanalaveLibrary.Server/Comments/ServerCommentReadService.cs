using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side read implementation for Comments. Every wall (chapter, group, profile, blog post)
/// uses the same two-step load: <see cref="PageRootIdsAsync"/> paginates root ids in golden-index
/// order (each wall's composite <c>(context id, date_posted)</c> index, e.g.
/// <c>ix_chapter_comments_chapter_id_date_posted</c>), then one EF query fetches roots + their
/// direct replies, and <see cref="ThreadOrder"/> restores roots newest-first and replies oldest-first.
/// Queries go through the typed TPT DbSet (<c>ChapterComments</c>, <c>BlogPostComments</c>, …) so
/// EF Core uses the TPT join automatically and all inherited <c>BaseComment</c> columns are
/// accessible without navigating through the shadow one-to-one FK on <c>base_comments</c>.
/// </summary>
public class ServerCommentReadService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    IActiveUserContext activeUser) : ICommentReadService
{
    /// <summary>
    /// Exposed as a protected property so the derived write service can access the user context
    /// without double-capturing the constructor parameter (eliminates CS9107/CS9124 warnings).
    /// </summary>
    protected IActiveUserContext ActiveUser { get; } = activeUser;

    public async Task<CommentPageDto> GetChapterCommentsAsync(int chapterId, int page, int pageSize)
    {
        await using ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync();

        // Kind (g): comments are exactly as visible as the chapter hosting them. Every query below
        // filters on the bare ChapterId FK and never reaches Chapter → Story, so neither
        // ContentRating nor StoryStatus nor IsTakenDown applied. Empty page = a chapter with no
        // comments, which is what a non-existent chapter also returns (non-disclosure).
        if (!await StoryVisibilityGuard.IsChapterVisibleAsync(readDb, ActiveUser, chapterId))
            return new CommentPageDto([], 0);

        (int totalRootCount, List<long> rootIds) = await PageRootIdsAsync(
            readDb.ChapterComments.Where(c => c.ChapterId == chapterId), c => c.DatePosted, page, pageSize);

        if (rootIds.Count == 0)
            return new CommentPageDto([], totalRootCount);

        // Step 2: fetch roots-on-page plus their direct replies in a single query.
        // Query through ChapterComments so EF Core's TPT join gives us base + child columns
        // together (avoids the shadow one-to-one FK on base_comments that makes
        // BaseComments.Where(c.ChapterComment != null) unreliable on freshly-inserted rows).
        int? currentUserId = ActiveUser.UserId;  // property, not constructor param (avoids CS9107)

        List<CommentDto> comments = await readDb.ChapterComments
            .Where(c => rootIds.Contains(c.CommentId)
                        || (c.ParentCommentId != null && rootIds.Contains(c.ParentCommentId.Value)))
            .Select(c => new CommentDto(
                c.CommentId,
                c.ParentCommentId,
                c.UserId,
                c.Author != null ? c.Author.UserName : null,
                c.Author != null ? c.Author.ProfilePictureRelativeUrl : null,
                c.CommentText,
                c.DatePosted,
                c.LikeCount,
                c.IsSpoiler,
                // EXISTS subquery for per-viewer like state. Always false for anonymous — EF won't
                // emit a join when currentUserId is null because the outer && short-circuits.
                currentUserId != null && c.Likes.Any(l => l.UserId == currentUserId),
                c.DateEdited))
            .ToListAsync();

        return new CommentPageDto(ThreadOrder(rootIds, comments), totalRootCount);
    }

    public async Task<CommentPageDto> GetGroupCommentsAsync(int groupId, int page, int pageSize)
    {
        await using ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync();

        // Kind (g): the GroupAudience filter is declared on Group alone, and reasons that "child
        // entities are unreachable once their parent group is filtered" — true only for queries that
        // traverse the Group navigation. These filter on the bare GroupId FK, so EF emitted no join
        // and an M-audience group's whole comment wall was readable with mature off.
        if (!await GroupVisibilityGuard.IsGroupVisibleAsync(readDb, ActiveUser, groupId))
            return new CommentPageDto([], 0);

        (int totalRootCount, List<long> rootIds) = await PageRootIdsAsync(
            readDb.GroupComments.Where(c => c.GroupId == groupId), c => c.DatePosted, page, pageSize);

        if (rootIds.Count == 0)
            return new CommentPageDto([], totalRootCount);

        int? currentUserId = ActiveUser.UserId;

        List<CommentDto> comments = await readDb.GroupComments
            .Where(c => rootIds.Contains(c.CommentId)
                        || (c.ParentCommentId != null && rootIds.Contains(c.ParentCommentId.Value)))
            .Select(c => new CommentDto(
                c.CommentId,
                c.ParentCommentId,
                c.UserId,
                c.Author != null ? c.Author.UserName : null,
                c.Author != null ? c.Author.ProfilePictureRelativeUrl : null,
                c.CommentText,
                c.DatePosted,
                c.LikeCount,
                // Group comments have no spoiler flag — always false.
                false,
                currentUserId != null && c.Likes.Any(l => l.UserId == currentUserId),
                c.DateEdited))
            .ToListAsync();

        return new CommentPageDto(ThreadOrder(rootIds, comments), totalRootCount);
    }

    public async Task<CommentPageDto> GetUserProfileCommentsAsync(int profileUserId, int page, int pageSize)
    {
        await using ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync();

        // Class-A: the comment wall is profile content; respect the owner's ProfileVisibility
        // (WU-AccessGate Phase 1 — /api/comments/profile/{userId} is directly reachable).
        if (!await ProfileVisibilityGuard.IsProfileVisibleAsync(readDb, ActiveUser, profileUserId))
            return new CommentPageDto([], 0);

        (int totalRootCount, List<long> rootIds) = await PageRootIdsAsync(
            readDb.UserProfileComments.Where(c => c.ProfileUserId == profileUserId), c => c.DatePosted, page, pageSize);

        if (rootIds.Count == 0)
            return new CommentPageDto([], totalRootCount);

        int? currentUserId = ActiveUser.UserId;

        List<CommentDto> comments = await readDb.UserProfileComments
            .Where(c => rootIds.Contains(c.CommentId)
                        || (c.ParentCommentId != null && rootIds.Contains(c.ParentCommentId.Value)))
            .Select(c => new CommentDto(
                c.CommentId,
                c.ParentCommentId,
                c.UserId,
                c.Author != null ? c.Author.UserName : null,
                c.Author != null ? c.Author.ProfilePictureRelativeUrl : null,
                c.CommentText,
                c.DatePosted,
                c.LikeCount,
                // Profile-wall comments have no spoiler flag — always false.
                false,
                currentUserId != null && c.Likes.Any(l => l.UserId == currentUserId),
                c.DateEdited))
            .ToListAsync();

        return new CommentPageDto(ThreadOrder(rootIds, comments), totalRootCount);
    }

    public async Task<CommentPageDto> GetBlogPostCommentsAsync(int blogPostId, int page, int pageSize)
    {
        await using ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync();

        // Kind (g): comments are exactly as visible as the post hosting them. Bare BlogPostId FK
        // throughout, so BaseBlogPost's IsTakenDown filter never applied and nothing consulted
        // IsPublished or the rating gate. Sibling of the D2 poll leak.
        if (!await BlogPostVisibilityGuard.IsBlogPostVisibleAsync(readDb, ActiveUser, blogPostId))
            return new CommentPageDto([], 0);

        (int totalRootCount, List<long> rootIds) = await PageRootIdsAsync(
            readDb.BlogPostComments.Where(c => c.BlogPostId == blogPostId), c => c.DatePosted, page, pageSize);

        if (rootIds.Count == 0)
            return new CommentPageDto([], totalRootCount);

        int? currentUserId = ActiveUser.UserId;

        List<CommentDto> comments = await readDb.BlogPostComments
            .Where(c => rootIds.Contains(c.CommentId)
                        || (c.ParentCommentId != null && rootIds.Contains(c.ParentCommentId.Value)))
            .Select(c => new CommentDto(
                c.CommentId,
                c.ParentCommentId,
                c.UserId,
                c.Author != null ? c.Author.UserName : null,
                c.Author != null ? c.Author.ProfilePictureRelativeUrl : null,
                c.CommentText,
                c.DatePosted,
                c.LikeCount,
                // Blog-post comments have no spoiler flag — always false (IsSpoiler is on ChapterComment only).
                false,
                currentUserId != null && c.Likes.Any(l => l.UserId == currentUserId),
                c.DateEdited))
            .ToListAsync();

        return new CommentPageDto(ThreadOrder(rootIds, comments), totalRootCount);
    }

    /// <summary>
    /// Step 1 of every wall's load: the wall's root count (for PaginationControls — replies are not
    /// counted) and the page's root ids, newest first. <paramref name="datePosted"/> is a selector
    /// because <c>DatePosted</c> lives on each child type, not on <see cref="BaseComment"/>.
    /// </summary>
    private static async Task<(int TotalRootCount, List<long> RootIds)> PageRootIdsAsync<T>(
        IQueryable<T> wall, Expression<Func<T, DateTime>> datePosted, int page, int pageSize)
        where T : BaseComment
    {
        IQueryable<T> roots = wall.Where(c => c.ParentCommentId == null);

        int totalRootCount = await roots.CountAsync();
        if (totalRootCount == 0)
            return (0, []);

        List<long> rootIds = await roots
            .OrderByDescending(datePosted)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(c => c.CommentId)
            .ToListAsync();

        return (totalRootCount, rootIds);
    }

    /// <summary>
    /// In-memory ordering: roots in <paramref name="rootIds"/> order (newest first, from the paged
    /// SQL step), each followed by its replies oldest first.
    /// </summary>
    private static List<CommentDto> ThreadOrder(List<long> rootIds, List<CommentDto> comments)
    {
        Dictionary<long, int> rootOrder = rootIds
            .Select((id, idx) => (id, idx))
            .ToDictionary(t => t.id, t => t.idx);

        return comments
            .OrderBy(c => rootOrder.GetValueOrDefault(c.ParentCommentId ?? c.CommentId, int.MaxValue))
            .ThenBy(c => c.ParentCommentId.HasValue)   // roots (false) before their replies (true)
            .ThenBy(c => c.ParentCommentId.HasValue ? c.DatePosted : DateTime.MinValue)
            .ToList();
    }
}
