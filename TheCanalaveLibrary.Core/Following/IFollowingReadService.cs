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
    /// zero-state (not following, not vouched, 0 outgoing vouches) when no row exists, and in process
    /// for anonymous callers; over HTTP a call without a session throws
    /// <see cref="SessionExpiredException"/>. Used by the profile dispatcher for FollowButton and
    /// VouchButton.
    /// </summary>
    Task<UserRelationshipStateDto> GetRelationshipStateAsync(int targetUserId);
}
