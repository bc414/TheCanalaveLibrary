namespace TheCanalaveLibrary.Core;

// DTOs for the WU39 verification workflow (settled 2026-07-24).
// Two tiers: account (UserExternalIdentity) and per-link (StoryExternalLink.VerificationStatus,
// reused from WU38d).

/// <summary>Author's own account-tier status for one platform — the Settings "External accounts" surface.</summary>
public record ExternalAccountDto(
    short ExternalPlatformId,
    string PlatformName,
    string ProfileUrl,
    string Handle,
    VerificationStatusEnum Status,
    string? RejectionReason);

/// <summary>A platform offering verification (<c>SupportsVerification == true</c>), with its placement instructions, for the Settings form.</summary>
public record VerificationPlatformDto(short ExternalPlatformId, string Name, string? PlacementInstructions);

/// <summary>Submits (or re-submits after rejection) an external account for account-tier review. <see cref="RejectionReasonShown"/>
/// is the moderator's reason that the page showed for the platform's account, null where it showed no rejection.</summary>
public record AddExternalAccountRequest(short ExternalPlatformId, string ProfileUrl, string Handle, string? RejectionReasonShown);

/// <summary>One pending account-tier request in the moderator queue — the mod opens <see cref="ProfileUrl"/> and looks for <see cref="VerificationCode"/>.</summary>
public record PendingAccountVerificationDto(
    int UserExternalIdentityId,
    int UserId,
    string UserName,
    short ExternalPlatformId,
    string PlatformName,
    string ProfileUrl,
    string Handle,
    string VerificationCode,
    DateTime DateRequested);

/// <summary>What a moderator decided on: the address and the handle as the queue showed them, which the member may have changed since.</summary>
public record ReviewedAccountDto(string ProfileUrl, string Handle);

/// <summary>Body of <c>POST /api/external-verification/accounts/{id}/reject</c>.</summary>
public record RejectAccountRequest(ReviewedAccountDto Reviewed, string Reason);

/// <summary>One pending per-link request in the moderator queue — the mod opens <see cref="StoryUrl"/> or <see cref="LinkUrl"/> and compares the linked story's author to <see cref="AccountHandle"/>.</summary>
public record PendingLinkVerificationDto(
    int StoryExternalLinkId,
    int StoryId,
    string StoryTitle,
    string StoryUrl,
    short ExternalPlatformId,
    string PlatformName,
    string LinkUrl,
    int AuthorUserId,
    string AuthorUserName,
    string AccountHandle,
    DateTime DateRequested);

/// <summary>Author-facing per-link status, derived (never stored) from <see cref="VerificationStatusEnum"/> + the requested flag.</summary>
public enum LinkVerificationDisplayStatus
{
    NotRequested,
    PendingReview,
    Confirmed,
    Rejected,
}

/// <summary>
/// Pure derivation of the author-facing per-link status label — unit-testable, no DbContext.
/// Mirrors <see cref="PublicVerificationCode"/>/<see cref="StorySlug"/> as a Core-only helper.
/// </summary>
public static class LinkVerificationStatusHelper
{
    public static LinkVerificationDisplayStatus GetDisplayStatus(VerificationStatusEnum status, bool verificationRequested)
    {
        return status switch
        {
            VerificationStatusEnum.Verified => LinkVerificationDisplayStatus.Confirmed,
            VerificationStatusEnum.Rejected => LinkVerificationDisplayStatus.Rejected,
            _ => verificationRequested ? LinkVerificationDisplayStatus.PendingReview : LinkVerificationDisplayStatus.NotRequested,
        };
    }
}
