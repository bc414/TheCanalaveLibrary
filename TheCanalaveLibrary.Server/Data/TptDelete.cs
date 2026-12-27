using Microsoft.EntityFrameworkCore;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Deletes the TPT dependents of a content parent through their <b>base</b> rows — owner ruling
/// (WU-TptHardDelete, 2026-09-30). Rule: <c>layer1-data-model.md</c> §"Hard-deleting a content parent";
/// transaction order: <c>layer2-services.md</c> §"Hard deletes of content parents".
/// <para>
/// <b>Why the service must do this — the structural fact.</b> A TPT child row (say
/// <c>chapter_comments</c>) carries two FKs: <c>comment_id → base_comments</c> (base → child; deleting
/// the base row removes both rows) and <c>chapter_id → chapters</c> (parent → child; a cascade there
/// would remove only the child row and orphan its base row). For a parent delete to reach
/// <c>base_comments</c>, the base table would need an FK to the parent, and the polymorphic base has
/// no column to hang one on. Cascades flow along FKs, so <b>no arrangement of <c>ON DELETE
/// CASCADE</c> can make a content-parent delete reach the base rows.</b> The parent → child FKs are
/// therefore RESTRICT: a path that skips this class fails with 23001 (restrict_violation) instead of
/// orphaning rows.
/// </para>
/// <para>
/// <b>Why one statement per child kind is complete — the composition argument.</b>
/// <list type="bullet">
///   <item>Each statement deletes base rows selected through the child table; the base → child
///   CASCADE removes each child row.</item>
///   <item><c>comment_likes</c>, <c>poll_options</c> and <c>poll_votes</c> cascade off the deleted
///   base rows (options off <c>base_polls</c>, votes off options).</item>
///   <item>Reply sets are closed under each scope: all four <c>Post*CommentAsync</c> methods refuse a
///   parent comment from another scope, so every reply of a deleted comment is in the same set.</item>
///   <item>If a reply ever escaped its scope, <c>base_comments.parent_comment_id</c> is SET NULL
///   (owner ruling) and reparents it to top level instead of failing the delete.</item>
/// </list>
/// </para>
/// <para>
/// <b>Mechanics.</b> Parameterized raw SQL (a <see cref="FormattableString"/>; <c>RETURNING</c> only the writers,
/// where their counts move), executed immediately, inside the <b>caller's</b> transaction. Never LINQ — <c>ExecuteDeleteAsync</c>
/// is unsupported on a TPT base-type <c>DbSet</c>. Never materialized — the owner ruling forbids loading the
/// children only to <c>RemoveRange</c> them. Every statement is idempotent, so a retried
/// execution-strategy delegate re-runs it safely.
/// </para>
/// <para>
/// <b>No group-scope method.</b> No group-delete path exists. A future group delete
/// adds <c>GroupDependentsAsync</c> here (group comments, then each group post through
/// <see cref="BlogPostAsync"/>'s shape); until then the RESTRICT FKs on <c>group_comments</c> and
/// <c>group_blog_posts</c> make such a path fail on its first group with content.
/// </para>
/// </summary>
public static class TptDelete
{
    /// <summary>
    /// Deletes every comment on one chapter (replies included) through <c>base_comments</c>, after
    /// locking the chapter row <c>FOR UPDATE</c> to the end of the caller's transaction: the chapter-scope
    /// twin of <see cref="StoryCommentsAsync"/>'s lock, so a comment posted mid-delete waits and then fails
    /// its own FK check instead of failing the chapter delete with 23001. Call it before reading the
    /// chapter, so the read sees the row as locked.
    /// </summary>
    public static async Task<int> ChapterCommentsAsync(ApplicationDbContext writeDb, int chapterId)
    {
        await writeDb.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM chapters WHERE chapter_id = {chapterId} FOR UPDATE");
        return await writeDb.Database.ExecuteSqlAsync($"""
            DELETE FROM base_comments
            WHERE comment_id IN (SELECT comment_id FROM chapter_comments WHERE chapter_id = {chapterId})
            """);
    }

    /// <summary>
    /// Deletes every comment on every chapter of one story through <c>base_comments</c> — the
    /// story-scope entry used by the moderation hard delete (<c>ApplyHardDeleteAsync</c>) and by the
    /// author story delete (<c>ServerStoryWriteService.DeleteStoryAsync</c>, owner ruling). The
    /// caller then deletes the story; its chapters cascade, and the RESTRICT on
    /// <c>chapter_comments.chapter_id</c> is satisfied because no comment row is left.
    /// <para>
    /// <b>The story's chapter rows are locked first</b> (<c>FOR UPDATE</c>, held to the end of the
    /// caller's transaction; WU-AuthorStoryDelete review fixes, 2026-10-13). Both callers run more
    /// statements between this one and the story delete (the author path waits on the Spotlight booking
    /// lock). Without the lock, a comment posted in that window passes its FK check against a chapter
    /// nothing holds, commits, and then the cascade's RESTRICT check on that chapter fails the whole
    /// delete with 23001. A comment insert's FK check takes <c>FOR KEY SHARE</c> on its chapter, which
    /// conflicts with <c>FOR UPDATE</c>, so a concurrent post now waits, and then fails its own FK check
    /// once the chapter is gone. <c>ORDER BY</c> fixes the lock order, so two deletes of one story queue
    /// instead of deadlocking, and the story's own row comes before them, as in every save that locks both.
    /// That lock leaves a foreign key's check through: a Spotlight booking under way holds the lock the author
    /// path waits for next, and still has to store the story's placement.
    /// </para>
    /// <para>Returns what <see cref="DeletedContentCounters.StoryAsync"/> takes off once the delete has committed.</para>
    /// </summary>
    public static async Task<DeletedStory> StoryCommentsAsync(ApplicationDbContext writeDb, int storyId)
    {
        await writeDb.Database.ExecuteSqlAsync($"SELECT 1 FROM stories WHERE story_id = {storyId} FOR NO KEY UPDATE");
        await writeDb.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM chapters WHERE story_id = {storyId} ORDER BY chapter_id FOR UPDATE");
        int wordCount = await writeDb.Stories
            .Where(s => s.StoryId == storyId).Select(s => s.WordCount).FirstOrDefaultAsync(); // none: another delete was first
        List<int?> recommenders = await writeDb.Recommendations
            .Where(r => r.StoryId == storyId).Select(r => r.RecommenderId).ToListAsync();
        List<StoryReader> readers = await writeDb.UserStoryInteractions
            .Where(i => i.StoryId == storyId && (i.HasStarted || i.IsCompleted || i.IsIgnored || i.IsFavorite))
            .Select(i => new StoryReader(i.UserId, i.IsCompleted, i.HasStarted && !i.IsCompleted, i.IsIgnored, i.IsFavorite))
            .ToListAsync();
        List<int?> commentWriters = await writeDb.Database.SqlQuery<int?>($"""
            DELETE FROM base_comments
            WHERE comment_id IN (
                SELECT cc.comment_id
                FROM chapter_comments cc
                JOIN chapters c ON c.chapter_id = cc.chapter_id
                WHERE c.story_id = {storyId})
            RETURNING user_id AS "Value"
            """).ToListAsync();
        return new DeletedStory(wordCount, recommenders, readers, commentWriters);
    }

    /// <summary>
    /// Deletes every comment on one user's profile wall through <c>base_comments</c> — the account
    /// deletion's half of <c>user_profile_comments.profile_user_id</c>'s RESTRICT (the in-schema
    /// precedent for the owner ruling's posture). Unlike the other scopes it takes no lock of its own:
    /// <c>UserDeletionService</c> locks the user row first, since that lock also holds off the follows,
    /// vouches and notifications on the user's other RESTRICT edges. Returns each comment's writer, for
    /// <see cref="DeletedContentCounters"/>.
    /// </summary>
    public static async Task<List<int?>> ProfileWallCommentsAsync(ApplicationDbContext writeDb, int profileUserId) =>
        await writeDb.Database.SqlQuery<int?>($"""
            DELETE FROM base_comments
            WHERE comment_id IN (SELECT comment_id FROM user_profile_comments WHERE profile_user_id = {profileUserId})
            RETURNING user_id AS "Value"
            """).ToListAsync();

    /// <summary>
    /// Deletes one blog post's comments (through <c>base_comments</c>) and polls (through
    /// <c>base_polls</c>; options and votes cascade), leaving the post itself. Used where the post is
    /// a loaded entity the caller removes through EF (the moderation hard delete); otherwise call
    /// <see cref="BlogPostAsync"/>. Works for every <c>BaseBlogPost</c> subtype.
    /// <para>The <c>base_blog_posts</c> row is locked first (<c>FOR UPDATE</c>, to the end of the caller's
    /// transaction), as <see cref="ChapterCommentsAsync"/> locks its chapter: both RESTRICT children name
    /// that row, so a comment or poll posted mid-delete waits and then fails its own FK check instead of
    /// failing the post delete with 23001.</para>
    /// <para>Returns each comment's writer, for <see cref="DeletedContentCounters"/>.</para>
    /// </summary>
    public static async Task<List<int?>> BlogPostDependentsAsync(ApplicationDbContext writeDb, int blogPostId)
    {
        await writeDb.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM base_blog_posts WHERE blog_post_id = {blogPostId} FOR UPDATE");
        List<int?> commentWriters = await writeDb.Database.SqlQuery<int?>($"""
            DELETE FROM base_comments
            WHERE comment_id IN (SELECT comment_id FROM blog_post_comments WHERE blog_post_id = {blogPostId})
            RETURNING user_id AS "Value"
            """).ToListAsync();
        await writeDb.Database.ExecuteSqlAsync($"""
            DELETE FROM base_polls
            WHERE poll_id IN (SELECT poll_id FROM blog_post_polls WHERE blog_post_id = {blogPostId})
            """);
        return commentWriters;
    }

    /// <summary>
    /// Deletes one blog post of any subtype with its dependents: <see cref="BlogPostDependentsAsync"/>,
    /// then the <c>base_blog_posts</c> row. The base → child CASCADE removes the profile, group or site
    /// child row, and the post's likes cascade. Returns the writers of its comments, or null when no base row
    /// was left to delete.
    /// </summary>
    public static async Task<List<int?>?> BlogPostAsync(ApplicationDbContext writeDb, int blogPostId)
    {
        List<int?> commentWriters = await BlogPostDependentsAsync(writeDb, blogPostId);
        int deleted = await writeDb.Database.ExecuteSqlAsync(
            $"DELETE FROM base_blog_posts WHERE blog_post_id = {blogPostId}");
        return deleted == 0 ? null : commentWriters;
    }
}

/// <summary>What a story's delete takes off members' counts, read while the story still stood: its words, who wrote each
/// recommendation of it and each comment on its chapters (null where that account is gone), and who had marked it.</summary>
public sealed record DeletedStory(int WordCount, List<int?> Recommenders, List<StoryReader> Readers, List<int?> CommentWriters);

/// <summary>A member who had started, finished or ignored a story or made it a favorite.</summary>
public sealed record StoryReader(int UserId, bool IsCompleted, bool IsInProgress, bool IsIgnored, bool IsFavorite);
