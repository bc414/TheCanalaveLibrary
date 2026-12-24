using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side read implementation. Projects UserStoryInteraction rows into DTOs using the
/// no-tracking ReadOnlyApplicationDbContext. Anonymous viewers receive empty/all-false results
/// without hitting the database.
/// </summary>
public class ServerUserStoryInteractionReadService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    IActiveUserContext activeUser) : IUserStoryInteractionReadService
{
    /// <summary>
    /// Exposed so the derived write service can access the viewer id without re-capturing the
    /// activeUser primary constructor parameter (avoids CS9107 double-capture warning).
    /// </summary>
    protected int? CurrentUserId => activeUser.UserId;

    /// <summary>
    /// Exposed for the derived write service's kind-(g) story guard, which needs the whole context
    /// and a read connection — same no-re-capture reason as <see cref="CurrentUserId"/>.
    /// </summary>
    protected IActiveUserContext ActiveUser => activeUser;

    /// <inheritdoc cref="ActiveUser"/>
    protected IDbContextFactory<ReadOnlyApplicationDbContext> ReadDbFactory => readDbFactory;

    public async Task<UserStoryInteractionStateDto> GetStateAsync(int storyId)
    {
        int? userId = activeUser.UserId;
        if (userId is null)
            return UserStoryInteractionStateDto.AllFalse(storyId);

        await using ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync();
        UserStoryInteraction? row = await readDb.UserStoryInteractions
            .FirstOrDefaultAsync(i => i.UserId == userId && i.StoryId == storyId);

        return row is null
            ? UserStoryInteractionStateDto.AllFalse(storyId)
            : ToDto(row);
    }

    public async Task<IReadOnlyDictionary<int, UserStoryInteractionStateDto>> GetStatesByStoryIdsAsync(
        IReadOnlyList<int> storyIds)
    {
        int? userId = activeUser.UserId;
        if (userId is null || storyIds.Count == 0)
            return new Dictionary<int, UserStoryInteractionStateDto>();

        await using ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync();
        List<UserStoryInteraction> rows = await readDb.UserStoryInteractions
            .Where(i => i.UserId == userId && storyIds.Contains(i.StoryId))
            .ToListAsync();

        return rows.ToDictionary(r => r.StoryId, ToDto);
    }

    public async Task<IReadOnlyList<int>> GetBookshelfStoryIdsAsync(BookshelfTab tab)
    {
        int? userId = activeUser.UserId;
        if (userId is null) return [];

        await using ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync();
        IQueryable<UserStoryInteraction> query = readDb.UserStoryInteractions
            .Where(i => i.UserId == userId);

        query = tab switch
        {
            BookshelfTab.Favorites => query.Where(i => i.IsFavorite),
            BookshelfTab.PrivateFavorites => query.Where(i => i.IsHiddenFavorite),
            BookshelfTab.Completed => query.Where(i => i.IsCompleted),
            BookshelfTab.Following => query.Where(i => i.IsFollowed),
            BookshelfTab.ReadItLater => query.Where(i => i.IsReadItLater),
            BookshelfTab.Ignored => query.Where(i => i.IsIgnored),
            BookshelfTab.ActivelyReading => query.Where(i => i.HasStarted && !i.IsCompleted && !i.IsIgnored),
            BookshelfTab.Abandoned => query.Where(i => i.IsIgnored && i.HasStarted),
            _ => throw new ArgumentOutOfRangeException(nameof(tab), tab,
                "Tab is not backed by UserStoryInteraction; route to the appropriate service.")
        };

        return await query.Select(i => i.StoryId).ToListAsync();
    }

    public async Task<IReadOnlyList<int>> GetFavoriteStoryIdsAsync(int userId)
    {
        // Hidden favorites (IsHiddenFavorite) are visible only to the owner.
        bool includePrivate = activeUser.UserId == userId;
        await using ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync();

        // Class-A: public favorites are profile-tab data; respect the owner's ProfileVisibility
        // (WU-AccessGate Phase 1 — the endpoint is now anonymous-callable).
        if (!await ProfileVisibilityGuard.IsProfileVisibleAsync(readDb, activeUser, userId))
            return [];

        IQueryable<Story> nameable = StoryVisibilityGuard.NameableStories(readDb);
        return await readDb.UserStoryInteractions
            .Where(i => i.UserId == userId
                        && i.IsFavorite
                        && (includePrivate || !i.IsHiddenFavorite)
                        && nameable.Any(s => s.StoryId == i.StoryId))
            .Select(i => i.StoryId)
            .ToListAsync();
    }

    private static UserStoryInteractionStateDto ToDto(UserStoryInteraction i) =>
        new(i.StoryId, i.HasStarted, i.IsCompleted, i.IsFavorite,
            i.IsHiddenFavorite, i.IsFollowed, i.IsReadItLater, i.IsIgnored);
}
