using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Shared story- and chapter-visibility predicates — conditionality kind (g), the parent-visibility
/// invariant (<c>identity-and-authorization.md</c> §"Parent-visibility guards", WU-ParentVisibility).
/// <para>
/// A story's children (recommendations, arcs, chapter comments, view totals, interaction rows) must
/// never be more visible than the story. The bare-FK shape these reads used —
/// <c>readDb.Children.Where(c =&gt; c.StoryId == id)</c> — never expands <c>Story</c> into the query,
/// so none of the three <c>Story</c> filters could apply.
/// </para>
/// <para>
/// This guard leans on the filtered <c>readDb.Stories</c> set rather than restating its rules:
/// <c>ContentRating</c>, <c>StoryStatus</c> (whose author clause already makes drafts self-visible),
/// and <c>IsTakenDown</c> all live there. The only thing layered on top is
/// <see cref="IsRatingLiftedAsync"/>, which the filter deliberately cannot express. Status and
/// takedown are confidentiality, never consent — no rating lift ever bypasses them. <c>liftTakedown</c>
/// lifts the takedown filter for the report submission alone.
/// </para>
/// </summary>
public static class StoryVisibilityGuard
{
    /// <summary>
    /// True when the viewer may see this story: it survives the read context's rating/status/takedown
    /// filters, or it is rating-gated only and <see cref="IsRatingLiftedAsync"/> holds.
    /// </summary>
    public static async Task<bool> IsStoryVisibleAsync(
        ReadOnlyApplicationDbContext readDb, IActiveUserContext viewer, int storyId, bool liftTakedown = false)
    {
        IQueryable<Story> stories = Stories(readDb, liftTakedown);

        // Fast path: the filtered set already applies ContentRating + StoryStatus (author-aware)
        // + IsTakenDown. Most callers land here with a single cheap EXISTS.
        if (await stories.AnyAsync(s => s.StoryId == storyId)) return true;

        // Missing the fast path means one of its filters dropped it. Only the rating gate can be
        // lifted for a viewer, so re-ask with that one lifted: if the row still doesn't load, it's
        // absent, non-public status, or taken down (unless liftTakedown) — all final.
        bool exists = await stories
            .IgnoreQueryFilters(["ContentRating"]) // elevated read: the lift is decided post-load
            .AnyAsync(s => s.StoryId == storyId);

        return exists && await IsRatingLiftedAsync(readDb, viewer, storyId, liftTakedown);
    }

    private static IQueryable<Story> Stories(ReadOnlyApplicationDbContext readDb, bool liftTakedown) =>
        liftTakedown ? readDb.Stories.IgnoreQueryFilters(["IsTakenDown"]) : readDb.Stories; // elevated read: see the class

    /// <summary>
    /// True when this viewer's reads of this story's own page and subtree lift the
    /// <c>ContentRating</c> filter: a verified crawler, the story's own author (authors always see
    /// their own story, owner ruling), or a per-story reveal. Status stays applied, and takedown too
    /// unless <paramref name="liftTakedown"/>.
    /// </summary>
    public static async Task<bool> IsRatingLiftedAsync(
        ReadOnlyApplicationDbContext readDb, IActiveUserContext viewer, int storyId, bool liftTakedown = false) =>
        viewer.IsVerifiedBot
        || (viewer.UserId is int uid && await Stories(readDb, liftTakedown)
            .IgnoreQueryFilters(["ContentRating"]) // elevated read: is it the viewer's own story
            .AnyAsync(s => s.StoryId == storyId && s.AuthorId == uid))
        || await RevealCheck.IsRevealedAsync(readDb, viewer, RevealedEntityType.Story, storyId);

    /// <summary>
    /// The <b>confidentiality axis only</b>: the story exists, carries a public lifecycle status (or
    /// the viewer authored it), and has not been taken down — with the viewer's rating ceiling
    /// deliberately ignored.
    /// <para>
    /// The two axes are not the same thing, and <c>ReadOnlyApplicationDbContext</c> says so:
    /// <c>StoryStatus</c>/<c>IsTakenDown</c> are confidentiality and no consent ever bypasses them,
    /// whereas <c>ContentRating</c> is consent and a reveal does. A read of a story's content always
    /// wants the full <see cref="IsStoryVisibleAsync"/>. This exists for the id of a story related to
    /// something else (<see cref="NameableStories"/>) and for the write paths that are deliberately
    /// rating-permissive — <c>ServerRecommendationWriteService.SubmitAsync</c> has documented since
    /// WU29 that a reader with mature content off may still recommend an M-rated story. Use this only
    /// where such a decision is already recorded; anywhere else, use the full predicate.
    /// </para>
    /// </summary>
    public static Task<bool> IsStoryPublishedAsync(
        ReadOnlyApplicationDbContext readDb, IActiveUserContext viewer, int storyId) =>
        NameableStories(readDb).AnyAsync(s => s.StoryId == storyId);

    /// <summary>
    /// The stories whose ids a list may hand to this viewer (a group's, a profile's favorites): the
    /// confidentiality axis only, as <see cref="IsStoryPublishedAsync"/>. One that only the viewer's
    /// mature setting hides stays in, since the page's count line is made from its id. Capture it
    /// outside the query's lambdas. Lifting a filter lifts it for the whole query, so a query that lifts
    /// <c>StoryStatus</c> or <c>IsTakenDown</c> itself, as the credit and lineage manage reads do, gets
    /// nothing from this and states the rule in its projection.
    /// </summary>
    public static IQueryable<Story> NameableStories(ReadOnlyApplicationDbContext readDb) =>
        readDb.Stories.IgnoreQueryFilters(["ContentRating"]); // deliberate: consent axis not applied here

    /// <summary>
    /// True when the viewer may see this chapter: its story is visible AND the chapter is published
    /// (or the viewer authored the story). Mirrors the
    /// <c>(c.IsPublished || c.Story.AuthorId == viewerId)</c> shape used throughout
    /// <c>ServerChapterReadService</c>.
    /// </summary>
    public static async Task<bool> IsChapterVisibleAsync(
        ReadOnlyApplicationDbContext readDb, IActiveUserContext viewer, int chapterId, bool liftTakedown = false)
    {
        // Deliberate bare-FK projection: Chapter carries no query filter of its own, and touching
        // the Story navigation here would conflate "story hidden" with "chapter missing". The story
        // decision is delegated below instead, where it can be reveal-aware.
        var row = await readDb.Chapters
            .Where(c => c.ChapterId == chapterId)
            .Select(c => new { c.StoryId, c.IsPublished })
            .FirstOrDefaultAsync();

        if (row is null) return false;
        if (!await IsStoryVisibleAsync(readDb, viewer, row.StoryId, liftTakedown)) return false;
        if (row.IsPublished) return true;

        // Unpublished chapter — author only. ContentRating is lifted because an author reading their
        // own M-rated story's draft chapter must not be gated by their own display ceiling.
        return viewer.UserId is int uid
               && await Stories(readDb, liftTakedown)
                   .IgnoreQueryFilters(["ContentRating"]) // elevated read: author's own draft chapter
                   .AnyAsync(s => s.StoryId == row.StoryId && s.AuthorId == uid);
    }
}
