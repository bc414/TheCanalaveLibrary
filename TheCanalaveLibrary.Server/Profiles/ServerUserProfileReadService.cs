using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side read implementation for public profile display (WU30).
/// All queries go through <see cref="ReadOnlyApplicationDbContext"/> (NoTracking).
///
/// <see cref="GetProfileHeaderAsync"/>: loads the banner DTO from User, UserStat, UserBadge+Badge,
/// and outgoing Vouches. The viewer's Follow/Vouch state is not part of it: the page dispatcher
/// (<c>ProfilePage.razor</c>) loads it via <c>IFollowingReadService.GetRelationshipStateAsync</c>
/// and passes it to the banner as its own parameter.
///
/// <see cref="GetProfileTextAsync"/>: reads the cold <c>UserProfile.Text</c> partition (bio HTML).
/// The dispatcher calls this separately so it can load it lazily on Profile-tab activation.
/// </summary>
public class ServerUserProfileReadService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    IActiveUserContext activeUser) : IUserProfileReadService
{
    internal const string DefaultAvatarUrl = "/img/default-avatar.svg";

    // The full user card projection. Applying it to a user inside another projection would mean
    // compiling or invoking it, which EF cannot translate, so a nested card (the vouch card here, the
    // recommender cards in ServerRecommendationReadService) keeps its own copy.
    internal static readonly Expression<Func<User, UserCardDto>> ToUserCard = u => new UserCardDto(
        u.Id,
        u.UserName!,
        u.Tagline,
        u.ProfilePictureRelativeUrl ?? DefaultAvatarUrl,
        u.UserBadges
            .AsQueryable().Where(SiteBadges.IsDisplayed)
            .OrderBy(ub => ub.DisplayOrder)
            .Select(ub => new UserCardBadgeDto(ub.BadgeKeyNavigation.IconBaseUrl, ub.BadgeKeyNavigation.DisplayName, ub.EarnedCount))
            .ToList());

    public async Task<ProfileHeaderDto?> GetProfileHeaderAsync(int userId, bool includePrivate)
    {
        await using ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync();

        var row = await readDb.Users
            .Where(u => u.Id == userId)
            .Select(u => new
            {
                u.Id,
                Username         = u.UserName!,
                u.Tagline,
                AvatarUrl        = u.ProfilePictureRelativeUrl,
                Privacy          = u.PrivacySettings,
                u.LastActiveUtc,
                u.VerificationCode,
                Stats            = u.UserStat,
                Badges           = u.UserBadges
                    .AsQueryable().Where(SiteBadges.IsDisplayed)
                    .OrderBy(ub => ub.DisplayOrder)
                    .Select(ub => new UserCardBadgeDto(ub.BadgeKeyNavigation.IconBaseUrl, ub.BadgeKeyNavigation.DisplayName, ub.EarnedCount))
                    .ToList()
            })
            .FirstOrDefaultAsync();

        if (row is null) return null;

        // Visibility gating for non-owners.
        // UsersOnly: requires the viewer to be authenticated (active user context resolves that).
        // Private: only the owner can view their own profile.
        if (!includePrivate)
        {
            if (row.Privacy.ProfileVisibility == ProfileVisibility.Private)
                return null;

            if (row.Privacy.ProfileVisibility == ProfileVisibility.UsersOnly
                && activeUser.UserId is null)
                return null;
        }

        // Outgoing vouches — loaded in a second query to avoid a fan-out join duplicating badge rows.
        List<VouchDisplayDto> vouches = await readDb.Vouches
            .Where(v => v.VouchingUserId == userId)
            .OrderBy(v => v.DateVouched)
            .Select(v => new VouchDisplayDto(
                new UserCardDto(
                    v.VouchedUser.Id,
                    v.VouchedUser.UserName!,
                    v.VouchedUser.Tagline,
                    v.VouchedUser.ProfilePictureRelativeUrl ?? DefaultAvatarUrl,
                    v.VouchedUser.UserBadges
                    .AsQueryable().Where(SiteBadges.IsDisplayed)
                    .OrderBy(ub => ub.DisplayOrder)
                    .Select(ub => new UserCardBadgeDto(ub.BadgeKeyNavigation.IconBaseUrl, ub.BadgeKeyNavigation.DisplayName, ub.EarnedCount))
                    .ToList()),
                v.VouchText,
                v.DateVouched))
            .ToListAsync();

        // Stats are suppressed when the owner chose to hide them from visitors.
        // The owner always sees their own stats (includePrivate = true).
        UserStatsDto? stats = null;
        if ((includePrivate || row.Privacy.ShowUserStats) && row.Stats is not null)
        {
            UserStat s = row.Stats;
            stats = new UserStatsDto(
                s.StoriesWritten,
                s.WordsWritten,
                s.FollowerCount,
                s.AuthorsFollowed,
                s.CommentsWritten,
                s.RecommendationsWritten,
                s.RecommendationsReceived,
                s.BlogPostsWritten,
                s.GroupsJoined,
                s.StoriesRead,
                s.StoriesInProgress);
        }

        // "Last seen" is gated exactly like Stats: hidden from non-owners when the owner opted
        // out; the owner always sees their own (includePrivate = true bypasses the gate).
        DateTime? lastSeenUtc = (includePrivate || row.Privacy.ShowActivityStatus) ? row.LastActiveUtc : null;

        return new ProfileHeaderDto(
            row.Id,
            row.Username,
            row.AvatarUrl ?? DefaultAvatarUrl,
            row.Tagline,
            row.Badges,
            vouches,
            stats,
            row.Privacy.ProfileVisibility,
            row.Privacy.AllowProfileComments,
            row.Privacy.ShowUserStats,
            lastSeenUtc,
            row.VerificationCode);
    }

    public async Task<ProfileAccessState> GetProfileAccessStateAsync(int userId)
    {
        await using ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync();

        ProfileVisibility? visibility = await readDb.Users
            .Where(u => u.Id == userId)
            .Select(u => (ProfileVisibility?)u.PrivacySettings.ProfileVisibility)
            .FirstOrDefaultAsync();

        if (visibility is null) return ProfileAccessState.NotFound;
        if (activeUser.UserId == userId) return ProfileAccessState.Visible;

        return visibility switch
        {
            ProfileVisibility.Private => ProfileAccessState.Private,
            ProfileVisibility.UsersOnly when activeUser.UserId is null => ProfileAccessState.SignInRequired,
            _ => ProfileAccessState.Visible,
        };
    }

    public async Task<string?> GetProfileTextAsync(int userId)
    {
        await using ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync();
        var row = await readDb.UserProfiles
            .Where(p => p.UserId == userId)
            .Select(p => new { p.Text, p.User.PrivacySettings.ProfileVisibility })
            .FirstOrDefaultAsync();
        if (row is null) return null;

        // The bio is profile content, and the /bio endpoint is directly reachable over HTTP — a
        // Private profile's bio must not leak when the header itself is hidden.
        if (!ProfileVisibilityGuard.IsVisible(row.ProfileVisibility, activeUser, userId)) return null;

        return row.Text;
    }

    private const int MaxUsernameSearchResults = 10;

    public async Task<IReadOnlyList<UserCardDto>> SearchUsersByNameAsync(string term)
    {
        if (string.IsNullOrWhiteSpace(term)) return [];

        await using ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync();

        // Ignores ProfileVisibility deliberately — see IUserProfileReadService.SearchUsersByNameAsync
        // doc ("addressing a user is not disclosing their profile").
        return await readDb.Users
            .Where(u => EF.Functions.ILike(u.UserName!, $"%{term}%"))
            .OrderBy(u => u.UserName)
            .Take(MaxUsernameSearchResults)
            .Select(ToUserCard)
            .ToListAsync();
    }
}
