using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side read implementation for Story Acknowledgments (WU-StatBadgeProducers). Mirrors
/// <see cref="ServerStoryLineageReadService"/>'s shape (primary-ctor over the read-context factory,
/// protected members for the derived write service).
/// </summary>
public class ServerStoryAcknowledgmentReadService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    IActiveUserContext activeUser) : IStoryAcknowledgmentReadService
{
    /// <summary>Protected so the derived write service can access it without double-capturing the
    /// constructor parameter (CS9107/CS9124 — see layer2-services.md).</summary>
    protected IActiveUserContext ActiveUser { get; } = activeUser;

    protected IDbContextFactory<ReadOnlyApplicationDbContext> ReadDbFactory { get; } = readDbFactory;

    public async Task<IReadOnlyList<StoryAcknowledgmentDto>> GetAcknowledgmentsForStoryAsync(int storyId)
    {
        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();

        // Kind (g): credits are exactly as visible as their story. The query below filters on the
        // bare StoryId FK and StoryAcknowledgment carries no filter of its own, so without this a
        // draft/taken-down/M-unrevealed story's credits were readable by id
        // (WU-AccessGateSweep2).
        if (!await StoryVisibilityGuard.IsStoryVisibleAsync(readDb, ActiveUser, storyId))
            return [];

        return await readDb.StoryAcknowledgments
            .Where(sa => sa.StoryId == storyId && sa.StatusId == StoryAcknowledgmentStatus.Accepted)
            .OrderBy(sa => sa.AcknowledgmentRoleId)
            .ThenBy(sa => sa.AcknowledgedUser.UserName)
            .Select(sa => new StoryAcknowledgmentDto(
                sa.AcknowledgmentRoleId,
                sa.AcknowledgmentRole.RoleName,
                sa.AcknowledgedUserId,
                sa.AcknowledgedUser.UserName!))
            .ToListAsync();
    }

    public async Task<StoryAcknowledgmentManageDto> GetManageDataForUserAsync()
    {
        int userId = RequireAuthenticatedUser();
        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();

        // Elevated, owner-scoped read: every filter is lifted so an author can always see and manage
        // credits on their own stories, and the credited user can always answer one (management page,
        // not a discovery surface — mirrors GetManageDataForUserAsync for lineage).
        List<StoryAcknowledgmentOutgoingDto> outgoing = await (
            from sa in readDb.StoryAcknowledgments.IgnoreQueryFilters(["ContentRating", "IsTakenDown", "StoryStatus"])
            join story in readDb.Stories.IgnoreQueryFilters(["ContentRating", "IsTakenDown", "StoryStatus"])
                on sa.StoryId equals story.StoryId
            where story.AuthorId == userId
            orderby sa.DateAcknowledged descending
            select new StoryAcknowledgmentOutgoingDto(
                sa.StoryId,
                story.StoryListing != null ? story.StoryListing.StoryTitle : string.Empty,
                sa.AcknowledgedUserId,
                sa.AcknowledgedUser.UserName,
                sa.AcknowledgmentRoleId,
                sa.AcknowledgmentRole.RoleName,
                sa.StatusId,
                sa.DateAcknowledged))
            .ToListAsync();

        List<StoryAcknowledgmentIncomingRequestDto> incoming = await (
            from sa in readDb.StoryAcknowledgments.IgnoreQueryFilters(["ContentRating", "IsTakenDown", "StoryStatus"])
            join story in readDb.Stories.IgnoreQueryFilters(["ContentRating", "IsTakenDown", "StoryStatus"])
                on sa.StoryId equals story.StoryId
            where sa.AcknowledgedUserId == userId && sa.StatusId == StoryAcknowledgmentStatus.Pending
            orderby sa.DateAcknowledged descending
            select new StoryAcknowledgmentIncomingRequestDto(
                sa.StoryId,
                // Another author's story: the filters lifted above still decide whether it is named.
                !story.IsTakenDown && story.StoryStatusId >= StoryStatusEnum.InProgress && story.StoryStatusId <= StoryStatusEnum.OpenBeta
                    ? story.StoryListing.StoryTitle
                    : null,
                story.Author != null ? story.Author.UserName : null,
                sa.AcknowledgmentRoleId,
                sa.AcknowledgmentRole.RoleName))
            .ToListAsync();

        return new StoryAcknowledgmentManageDto(outgoing, incoming);
    }

    public async Task<IReadOnlyList<AcknowledgmentRoleDto>> GetAcknowledgmentRolesAsync()
    {
        await using ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync();
        return await readDb.AcknowledgmentRoles
            .OrderBy(r => r.AcknowledgmentRoleId)
            .Select(r => new AcknowledgmentRoleDto(r.AcknowledgmentRoleId, r.RoleName))
            .ToListAsync();
    }

    /// <summary>Shared by the write service too (protected, avoids double-capturing ActiveUser).
    /// Delegates to the shared <see cref="ActiveUserContextExtensions.RequireUserId"/> guard.</summary>
    protected int RequireAuthenticatedUser() => ActiveUser.RequireUserId();
}
