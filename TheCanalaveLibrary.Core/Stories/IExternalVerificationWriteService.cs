namespace TheCanalaveLibrary.Core;

/// <summary>Write side — see <see cref="IExternalVerificationReadService"/> for the cluster/settled-design context.</summary>
public interface IExternalVerificationWriteService : IExternalVerificationReadService
{
    /// <summary>Lazily gets-or-creates the caller's site-wide public <see cref="User.VerificationCode"/>. Idempotent — a second call returns the same value.</summary>
    Task<string> EnsureMyVerificationCodeAsync();

    /// <summary>
    /// Submits (or re-submits after rejection) an external account for account-tier review.
    /// Upserts the (caller, platform) <see cref="UserExternalIdentity"/> to <c>Unverified</c>,
    /// clearing any prior <c>DateReviewed</c>/<c>RejectionReason</c>; an account already <c>Verified</c>
    /// with that URL and handle is left as it is. Throws
    /// <see cref="ExternalVerificationValidationException"/> if the URL isn't an absolute http/https one
    /// on the platform's own site, the handle is blank, either is over-long, the platform doesn't exist or
    /// support verification, or the account has been rejected for a reason other than <see cref="AddExternalAccountRequest.RejectionReasonShown"/>.
    /// </summary>
    Task SubmitAccountForVerificationAsync(AddExternalAccountRequest request);

    /// <summary>
    /// Author-only: requests per-link review for one of the caller's own
    /// <see cref="StoryExternalLink"/> rows, resetting it to <c>Unverified</c> and clearing any prior
    /// <c>RejectionReason</c> so it rejoins the moderator queue; a link already <c>Verified</c> is left
    /// as it is. Requires the caller already hold a <c>Verified</c> account-tier identity for that
    /// link's platform — throws <see cref="ExternalVerificationValidationException"/> ("Verify your
    /// &lt;platform&gt; account first.") otherwise, and where the link has been rejected for a reason other than
    /// <paramref name="rejectionReasonShown"/>, the one the caller's page showed, null where it showed no rejection.
    /// </summary>
    Task RequestLinkVerificationAsync(int storyExternalLinkId, string? rejectionReasonShown);

    /// <summary>Moderator-only: confirms the code was found on the profile URL, flips the account-tier identity to <c>Verified</c>. An account the member has since asked for with another address or handle than <paramref name="reviewed"/> is left as it is, with an <see cref="ExternalVerificationValidationException"/>, here and in <see cref="RejectAccountVerificationAsync"/>.</summary>
    Task ApproveAccountVerificationAsync(int userExternalIdentityId, ReviewedAccountDto reviewed);

    /// <summary>Moderator-only: the code was not found (or didn't match) — flips to <c>Rejected</c> with a reason the author can act on; an over-long one is an <see cref="ExternalVerificationValidationException"/>, here and in <see cref="RejectLinkVerificationAsync"/>.</summary>
    Task RejectAccountVerificationAsync(int userExternalIdentityId, ReviewedAccountDto reviewed, string reason);

    /// <summary>Moderator-only: confirms the linked story's listed author matches the confirmed account handle — flips the link's <see cref="VerificationStatusEnum"/> to <c>Verified</c>.</summary>
    Task ApproveLinkVerificationAsync(int storyExternalLinkId);

    /// <summary>Moderator-only: the linked story's author didn't match — flips to <c>Rejected</c> with a reason. Not hidden publicly (settled — hiding reads as an accusation).</summary>
    Task RejectLinkVerificationAsync(int storyExternalLinkId, string reason);
}
