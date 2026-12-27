namespace TheCanalaveLibrary.Core;

/// <summary>
/// Result of a like or an unlike, returned so the UI can reconcile optimistic state without a
/// separate read round-trip. <c>LikeCount</c> is the stored denormalized count, or null where the
/// change is stored and the count could not be read after it: the caller keeps the one it shows.
/// <c>IsLiked</c> is the caller's like state.
/// No <c>DateLiked</c> — anti-addictive design (§6.11).
/// </summary>
public record LikeResultDto(int? LikeCount, bool IsLiked);
