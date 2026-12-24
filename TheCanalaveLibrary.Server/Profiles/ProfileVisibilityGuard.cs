using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Shared profile-visibility predicate (Class-A access control — WU-AccessGate Phase 1).
/// <see cref="ProfileVisibility"/> was previously enforced only on the profile header/bio
/// (<see cref="ServerUserProfileReadService"/>); every profile-tab data path (series-by-author,
/// blog-posts-by-author, recommendations-by-user, public custom lists, profile comment wall) was
/// independently reachable over HTTP and ignored it.
/// Those services now call this predicate at the top of their profile-scoped methods and return
/// an empty result when it fails.
/// <para>
/// Semantics mirror <c>GetProfileHeaderAsync</c> exactly: the owner always passes; Private hides
/// from all non-owners; UsersOnly hides from anonymous viewers only. A missing user passes —
/// there is nothing to protect, and the caller's own query returns empty for it anyway.
/// </para>
/// <para>
/// Follows the guard contract in <c>identity-and-authorization.md</c> §"Parent-visibility guards":
/// the pure <see cref="IsVisible"/> overload owns the rule (WU-AccessGateSweep2), and the id
/// overload loads the setting and delegates. Callers that already projected the setting — e.g.
/// <see cref="BlogPostVisibilityGuard"/>, which carries a profile post's author visibility in its
/// facts — pay no extra query. Deliberately no verified-bot elevation: bots bypass consent
/// (Class B), never privacy (Class A).
/// </para>
/// </summary>
public static class ProfileVisibilityGuard
{
    public static async Task<bool> IsProfileVisibleAsync(
        ReadOnlyApplicationDbContext readDb, IActiveUserContext viewer, int profileUserId)
    {
        // Owner short-circuit: no query needed for the one viewer who always passes.
        if (viewer.UserId == profileUserId) return true;

        ProfileVisibility? visibility = await readDb.Users
            .Where(u => u.Id == profileUserId)
            .Select(u => (ProfileVisibility?)u.PrivacySettings.ProfileVisibility)
            .FirstOrDefaultAsync();

        return IsVisible(visibility, viewer, profileUserId);
    }

    /// <summary>
    /// The rule for reading a profile-tab collection by id (a custom list, a saved tag selection):
    /// its detail, permalink, stories, clone or copy. The owner always sees their own; anyone else
    /// only a public one whose owner's profile admits them, so it never shows more than the tab
    /// would. Callers answer a refusal exactly as a missing collection, as the owner-only writes
    /// answer a non-owner, so neither privacy is observable.
    /// </summary>
    public static async Task<bool> IsProfileCollectionVisibleAsync(
        ReadOnlyApplicationDbContext readDb, IActiveUserContext viewer, int ownerUserId, bool isPublic) =>
        viewer.UserId == ownerUserId
        || (isPublic && await IsProfileVisibleAsync(readDb, viewer, ownerUserId));

    /// <summary>
    /// The rule for the comments on a profile's wall: the owner always sees their own; anyone else
    /// only while the profile admits them and the wall is not off
    /// (<see cref="SocialInteractionPermission.Nobody"/>). The other tiers of
    /// <c>AllowProfileComments</c> say who may post and hide nothing.
    /// </summary>
    public static async Task<bool> IsCommentWallVisibleAsync(
        ReadOnlyApplicationDbContext readDb, IActiveUserContext viewer, int profileUserId)
    {
        if (viewer.UserId == profileUserId) return true;

        var privacy = await readDb.Users
            .Where(u => u.Id == profileUserId)
            .Select(u => new { u.PrivacySettings.ProfileVisibility, u.PrivacySettings.AllowProfileComments })
            .FirstOrDefaultAsync();

        return IsVisible(privacy?.ProfileVisibility, viewer, profileUserId)
            && privacy?.AllowProfileComments != SocialInteractionPermission.Nobody;
    }

    /// <summary>
    /// The rule, pure over an already-resolved setting. <paramref name="visibility"/> is null when
    /// the user does not exist (passes — nothing to protect).
    /// </summary>
    public static bool IsVisible(ProfileVisibility? visibility, IActiveUserContext viewer, int profileUserId)
    {
        if (viewer.UserId == profileUserId) return true;

        return visibility switch
        {
            null => true,
            ProfileVisibility.Private => false,
            ProfileVisibility.UsersOnly => viewer.UserId is not null,
            _ => true,
        };
    }
}
