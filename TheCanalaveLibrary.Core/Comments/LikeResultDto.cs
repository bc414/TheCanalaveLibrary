namespace TheCanalaveLibrary.Core;

/// <summary>
/// Result of a like or an unlike, returned so the UI can reconcile optimistic state without a
/// separate read round-trip. <c>LikeCount</c> is the stored denormalized count;
/// <c>IsLiked</c> is the caller's like state.
/// No <c>DateLiked</c> — anti-addictive design (§6.11).
/// </summary>
public record LikeResultDto(int LikeCount, bool IsLiked);
