namespace TheCanalaveLibrary.Core;

/// <summary>
/// Read side of the Following/Vouches feature cluster. Implemented server-side by
/// <c>ServerFollowingReadService</c> (uses <c>ReadOnlyApplicationDbContext</c>) and, on WASM, by
/// <c>ClientFollowingReadService</c> over HTTP (the site has been global InteractiveAuto since the
/// Global Flip, 2026-07-13).
/// </summary>
public interface IFollowingReadService
{
    /// <summary>
    /// The current viewer's relationship state toward <paramref name="targetUserId"/>. Returns a
    /// zero-state (not following, not vouched, 0 outgoing vouches) for anonymous callers or when no
    /// row exists. Used by the profile dispatcher to initialise FollowButton and VouchButton.
    /// </summary>
    Task<UserRelationshipStateDto> GetRelationshipStateAsync(int targetUserId);

    /// <summary>
    /// Returns the vouches that other users have given to the <em>currently authenticated user</em>.
    /// Private — incoming vouches are visible only to their recipient (§5.8 display asymmetry).
    /// The active user's id comes from <c>IActiveUserContext</c>, not a parameter, so this method
    /// cannot be called for an arbitrary user's incoming list — by design.
    /// </summary>
    Task<IReadOnlyList<VouchDisplayDto>> GetIncomingVouchesAsync();
}
