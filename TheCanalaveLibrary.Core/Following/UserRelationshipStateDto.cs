namespace TheCanalaveLibrary.Core;

/// <summary>
/// State the current viewer holds toward a target user — drives both FollowButton and VouchButton.
/// The profile dispatcher (WU30) holds the one copy: it loads it via
/// <see cref="IFollowingReadService.GetRelationshipStateAsync"/>, passes it down as parameters, and
/// changes and re-reads it when one of the two raises <c>OnChanged</c>; no child component should
/// re-query this.
///
/// <c>OutgoingVouchCount</c> allows the UI to derive "at limit" without a separate call:
/// <c>AtVouchLimit = OutgoingVouchCount &gt;= FollowingConstants.MaxVouchesPerUser</c>.
/// This is the viewer's *total* outgoing vouch count, not whether they vouched for this specific
/// user — <c>IsVouched</c> answers that.
/// </summary>
public record UserRelationshipStateDto(
    bool IsFollowing,
    bool ReceiveAlerts,
    bool IsVouched,
    int OutgoingVouchCount
);
