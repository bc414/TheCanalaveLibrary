using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side read implementation for Groups (WU32). All list queries rely on
/// the <c>GroupAudience</c> named query filter — Mature groups are invisible to mature-disabled
/// users without any per-method guard needed. See <c>content-safety.md</c>
/// §"Group Audience-Visibility Filter."
/// </summary>
public class ServerGroupReadService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    IActiveUserContext activeUser) : IGroupReadService
{
    /// <summary>
    /// Exposed as a protected property so the derived write service can access the user context
    /// without double-capturing the constructor parameter (eliminates CS9107/CS9124 warnings).
    /// See <c>layer2-services.md</c> §"CS9107/CS9124."
    /// </summary>
    protected IActiveUserContext ActiveUser { get; } = activeUser;

    /// <summary>
    /// Read contexts are created per method from this factory (`await using`) — see
    /// <c>layer2-services.md</c> §"Read-context concurrency: factory per method".
    /// </summary>
    protected IDbContextFactory<ReadOnlyApplicationDbContext> ReadDbFactory { get; } = readDbFactory;

    public async Task<(GroupCardDto[] Items, int TotalCount)> GetListingsAsync(int page, int pageSize)
    {
        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();

        // GroupAudience filter is applied automatically — Mature groups filtered for mature-disabled users.
        IOrderedQueryable<Group> query = readDb.Groups.OrderByDescending(g => g.DateCreated);

        int totalCount = await query.CountAsync();
        if (totalCount == 0) return ([], 0);

        List<GroupCardDto> items = await query
            .Page(g => g.GroupId, page, pageSize)
            .Select(g => new GroupCardDto(
                g.GroupId,
                g.GroupName,
                g.Description,
                // Derived at projection time from the two rating columns; not stored.
                GroupAudienceTypeMapper.FromRatings(g.AudienceRating, g.MaxContentRating),
                g.GroupMembers.Count,
                g.DateCreated))
            .ToListAsync();

        return (items.ToArray(), totalCount);
    }

    public async Task<GroupDetailDto?> GetByIdAsync(int groupId)
    {
        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();

        // Reveal-aware (WU-AccessGate, Direct-navigation plane): a per-group consent or a
        // verified crawler lifts the audience filter for THIS read — one group reveal covers all
        // group-owned content (this detail read is the page's sole data root; folders/comments/
        // blog sections hydrate only after it returns).
        IQueryable<Group> groups = readDb.Groups;
        if (ActiveUser.IsVerifiedBot
            || await RevealCheck.IsRevealedAsync(readDb, ActiveUser, RevealedEntityType.Group, groupId))
        {
            // elevated read: per-group consent (or Pattern-B verified crawler) on the detail path
            groups = groups.IgnoreQueryFilters(["GroupAudience"]);
        }

        IQueryable<Story> nameable = StoryVisibilityGuard.NameableStories(readDb);

        // Audience filter applied automatically otherwise. Returns null if not visible or not found.
        var row = await groups
            .Where(g => g.GroupId == groupId)
            .Select(g => new
            {
                g.GroupId,
                g.GroupName,
                g.Description,
                g.AudienceRating,
                g.MaxContentRating,
                g.CreatorId,
                CreatorDisplayName = g.Creator != null ? g.Creator.UserName : null,
                MemberCount = g.GroupMembers.Count,
                AdminCount = g.GroupMembers.Count(m => m.Role == GroupRole.Admin),
                g.DateCreated,
                Stories = g.GroupStories
                    .Where(gs => nameable.Any(s => s.StoryId == gs.StoryId))
                    .OrderBy(gs => gs.GroupStoryId)
                    .Select(gs => new GroupStoryDto(gs.GroupStoryId, gs.StoryId))
                    .ToList()
            })
            .FirstOrDefaultAsync();

        if (row is null) return null;

        // Build the folder tree from a flat list.
        List<GroupFolderDto> folderTree = await BuildFolderTreeAsync(groupId);

        return new GroupDetailDto(
            row.GroupId,
            row.GroupName,
            row.Description,
            GroupAudienceTypeMapper.FromRatings(row.AudienceRating, row.MaxContentRating),
            row.MaxContentRating,
            row.CreatorId,
            row.CreatorDisplayName,
            row.MemberCount,
            row.DateCreated,
            folderTree,
            row.Stories,
            row.AdminCount);
    }

    public async Task<GatedMetadataDto?> GetGroupGateAsync(int groupId)
    {
        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();

        // elevated read: gated-existence metadata — GroupAudience bypassed so the interstitial
        // can acknowledge the group exists. Only M-audience groups gate; null = genuinely absent
        // → real 404. Name/creator/rating only (interstitial metadata rule, settled 2026-07-19).
        return await readDb.Groups
            .IgnoreQueryFilters(["GroupAudience"])
            .Where(g => g.GroupId == groupId && g.AudienceRating == Rating.M)
            .Select(g => new GatedMetadataDto(
                RevealedEntityType.Group,
                g.GroupId,
                g.GroupName,
                g.CreatorId,
                g.Creator != null ? g.Creator.UserName : null,
                g.AudienceRating))
            .FirstOrDefaultAsync();
    }

    public async Task<GroupRole?> GetCurrentUserRoleAsync(int groupId)
    {
        int? userId = ActiveUser.UserId;
        if (userId is null) return null;

        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();
        return await readDb.GroupMembers
            .Where(m => m.GroupId == groupId && m.UserId == userId)
            .Select(m => (GroupRole?)m.Role)
            .FirstOrDefaultAsync();
    }

    public async Task<(GroupMemberDto[] Members, int TotalCount)> GetMembersAsync(
        int groupId, int page, int pageSize)
    {
        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();

        // Kind (g): the roster is as visible as the group. Bare GroupId FK — the Group navigation is
        // never expanded, so GroupAudience could not apply, and an M-audience group's full membership
        // (usernames, avatars, roles, join dates) was anonymously enumerable even though the sibling
        // GetByIdAsync is fully reveal-gated.
        if (!await GroupVisibilityGuard.IsGroupVisibleAsync(readDb, ActiveUser, groupId))
            return ([], 0);

        IOrderedQueryable<GroupMember> query = readDb.GroupMembers
            .Where(m => m.GroupId == groupId)
            .OrderBy(m => m.DateJoined);

        int totalCount = await query.CountAsync();
        if (totalCount == 0) return ([], 0);

        List<GroupMemberDto> members = await query
            .Page(m => m.UserId, page, pageSize)
            .Select(m => new GroupMemberDto(
                m.UserId,
                m.User != null ? m.User.UserName : null,
                m.User != null
                    ? (m.User.ProfilePictureRelativeUrl ?? ImageDefaults.AvatarUrl)
                    : ImageDefaults.AvatarUrl,
                m.Role,
                m.DateJoined))
            .ToListAsync();

        return (members.ToArray(), totalCount);
    }

    // ── Internal helper ───────────────────────────────────────────────────────────

    /// <summary>
    /// Loads all folders for a group flat, then assembles the tree in-memory.
    /// EF does not support recursive CTEs in a single LINQ query; loading flat and
    /// re-nesting in-memory is the clean alternative for folder trees of practical depth.
    /// </summary>
    protected async Task<List<GroupFolderDto>> BuildFolderTreeAsync(int groupId)
    {
        // Creates its own context — callers' contexts are already disposed or mid-use by the time
        // this runs; helper-owns-context keeps the per-method rule uniform.
        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();
        IQueryable<Story> nameable = StoryVisibilityGuard.NameableStories(readDb);

        // Flat load — includes each folder's direct story assignments.
        var flatFolders = await readDb.GroupFolders
            .Where(f => f.GroupId == groupId)
            .OrderBy(f => f.SortOrder).ThenBy(f => f.GroupFolderId)
            .Select(f => new
            {
                f.GroupFolderId,
                f.GroupId,
                f.ParentFolderId,
                f.Name,
                f.MaxRating,
                f.SortOrder,
                Stories = f.GroupStories
                    .Where(gs => nameable.Any(s => s.StoryId == gs.StoryId))
                    .OrderBy(gs => gs.GroupStoryId)
                    .Select(gs => new GroupStoryDto(gs.GroupStoryId, gs.StoryId))
                    .ToList()
            })
            .ToListAsync();

        // Index by id for fast child lookup.
        var byParent = flatFolders.ToLookup(f => f.ParentFolderId);

        // Recursive builder.
        List<GroupFolderDto> BuildChildren(int? parentId) =>
            byParent[parentId]
                .Select(f => new GroupFolderDto(
                    f.GroupFolderId,
                    f.GroupId,
                    f.ParentFolderId,
                    f.Name,
                    f.MaxRating,
                    f.SortOrder,
                    f.Stories,
                    BuildChildren(f.GroupFolderId)))
                .ToList();

        return BuildChildren(null);
    }
}
