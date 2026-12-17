using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// A DbContext specifically for read-only operations. It disables the change tracker by default
/// for significantly better query performance, and adds all display/visibility query filters so
/// that public reads are automatically scoped to the active user's content ceiling.
///
/// <para>All named visibility filters (<c>"ContentRating"</c>, <c>"GroupAudience"</c>,
/// <c>"StoryStatus"</c>, <c>"IsTakenDown"</c>) live here — NOT on the base
/// <see cref="ApplicationDbContext"/>. The write context sees ground truth; only the read context
/// filters. See <c>content-safety.md</c> "Content Rating Filtering" for the architectural
/// principle.</para>
///
/// <para>This context owns no migration history — schema is managed entirely by
/// <see cref="ApplicationDbContext"/>. Query filters don't touch schema.</para>
/// </summary>
public class ReadOnlyApplicationDbContext : ApplicationDbContext
{
    public ReadOnlyApplicationDbContext(DbContextOptions<ReadOnlyApplicationDbContext> options, IActiveUserContext activeUser)
        : base(options, activeUser)
    {
        ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder); // entity shape, indexes, FKs, IEntityTypeConfiguration<T>

        // Display/visibility filters — all close over _activeUser (protected on ApplicationDbContext)
        // so EF re-evaluates per-instance, never freezing a cached lambda. A parameterless
        // IEntityTypeConfiguration<T> class has no DbContext instance to close over, so these must
        // live here. EF Core caches models per context type, so the base type remains unfiltered.

        // "Mature off ⇒ no trace of M-rated stories" (settled WU12).
        // No author clause, unlike StoryStatus: browse and search keep zero-trace for an author's own
        // M stories too (owner ruling: the mature setting is the Discovery plane's), so the own-story
        // reads lift this filter themselves (StoryVisibilityGuard.IsRatingLiftedAsync, personalScope).
        modelBuilder.Entity<Story>().HasQueryFilter("ContentRating",
            s => s.Rating <= (_activeUser.ShowMatureContent ? Rating.M : Rating.T));

        // "Mature off ⇒ no trace of Mature groups" (settled WU32).
        // Applies to Group only; child entities are unreachable once their parent group is filtered.
        modelBuilder.Entity<Group>().HasQueryFilter("GroupAudience",
            g => _activeUser.ShowMatureContent || g.AudienceRating != Rating.M);

        // Never-published / refused work is Class-A confidential (WU-AccessGate2, settled
        // 2026-07-23): Draft, PendingApproval, and Rejected stories are invisible to everyone
        // EXCEPT their own author (the author clause makes drafts self-visible everywhere —
        // story page, chapter navigations, MyStories hydration — with no per-path elevation).
        // Public lifecycle statuses (InProgress/Completed/OnHiatus/Cancelled/Rewriting/OpenBeta)
        // all mean "the author published this". Moderation work surfaces bypass by name (the
        // pending-submissions queue must see PendingApproval). Unlike the rating filter, this is
        // confidentiality, not consent — reveals and personalScope never bypass it. "Draft" covers
        // both a never-published story and one its author pulled back (unpublish is a legal author
        // move since WU-StoryLifecycle, owner ruling); Story.PublishedDate IS NULL tells them apart (owner ruling).
        modelBuilder.Entity<Story>().HasQueryFilter("StoryStatus",
            s => (s.StoryStatusId != StoryStatusEnum.Draft
                  && s.StoryStatusId != StoryStatusEnum.PendingApproval
                  && s.StoryStatusId != StoryStatusEnum.Rejected)
                 || (s.AuthorId != null && s.AuthorId == _activeUser.UserId));

        // Hides moderator-removed content from public reads (settled WU34).
        // Elevated read paths (mod queue) use .IgnoreQueryFilters([...]) — annotated
        // with // elevated read: so survivors are self-evidently deliberate.
        // Moderation review surfaces (report queue, pending submissions) are work surfaces and
        // bypass IsTakenDown *and* ContentRating/GroupAudience — a moderator's personal
        // ShowMatureContent setting gates ordinary browsing only, not moderation review (settled
        // 2026-07-18, supersedes the WU34-era "reach = ShowMatureContent" framing; see
        // content-safety.md §"Moderator review surfaces are work surfaces").
        // Note: ContentRating is intentionally NOT added to BaseBlogPost — TPT + a filter that
        // closes over _activeUser's ShowMatureContent generates broken EF Core 10 SQL on derived-entity
        // materialization (WU31.5). The simple boolean IsTakenDown filter is safe on TPT roots
        // (confirmed: it was on ApplicationDbContext from WU34 onwards; 1228 tests passed with it).
        modelBuilder.Entity<Story>().HasQueryFilter("IsTakenDown", s => !s.IsTakenDown);
        modelBuilder.Entity<BaseComment>().HasQueryFilter("IsTakenDown", c => !c.IsTakenDown);
        modelBuilder.Entity<BaseBlogPost>().HasQueryFilter("IsTakenDown", b => !b.IsTakenDown);
        modelBuilder.Entity<Recommendation>().HasQueryFilter("IsTakenDown", r => !r.IsTakenDown);
    }
}