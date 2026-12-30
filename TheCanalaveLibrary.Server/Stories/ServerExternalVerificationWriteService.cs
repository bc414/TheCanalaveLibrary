using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server write implementation of <see cref="IExternalVerificationWriteService"/> (WU39,
/// settled 2026-07-24). Inherits the read path via primary-constructor
/// chaining (CQRS-lite with write-inherits-read).
///
/// <para><b>Two-tier verification, both manual — no server-side outbound HTTP, ever</b> (SSRF
/// surface + Cloudflare/FFN blocking risk; permanently deferred, not a future phase). A moderator
/// confirms both tiers by opening the URL in their own browser: the account tier confirms the
/// public <see cref="User.VerificationCode"/> is present on the external profile (once per user ×
/// platform, ever); the per-link tier confirms the linked story's listed author matches that
/// confirmed account (per link — platform work URLs don't name their author, so account-verified
/// alone doesn't prove any specific linked story is theirs).</para>
///
/// <para><b>Display-only — adds no gate.</b> Neither tier affects story approval or visibility
/// (Story Approval Workflow untouched). A rejected link is never hidden (hiding reads as an accusation and
/// invites misdirected reports) — the author gets private feedback (status + reason +
/// notification) to fix and re-request; a moderator who suspects actual theft uses the existing
/// report / takedown path by hand.</para>
///
/// <para><b>Notifications are best-effort</b> — every <c>NotifyXxx</c> call happens after the
/// primary write, inside a <c>try/catch</c> that logs and swallows, mirroring
/// <c>ServerModerationWriteService</c>.</para>
/// </summary>
public class ServerExternalVerificationWriteService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    ApplicationDbContext writeDb,
    IActiveUserContext activeUser,
    IWriteRateLimitService rateLimit,
    INotificationProducer notifications,
    ILogger<ServerExternalVerificationWriteService> logger)
    : ServerExternalVerificationReadService(readDbFactory, activeUser), IExternalVerificationWriteService
{
    // ── Author — account tier ─────────────────────────────────────────────────────

    public async Task<string> EnsureMyVerificationCodeAsync()
    {
        int userId = ActiveUser.RequireUserId();

        if (await writeDb.Users.Where(u => u.Id == userId).Select(u => u.VerificationCode).SingleAsync() is { } code)
            return code;

        // Collision space is ~1 billion (32^6). A code another account has is refused by the filtered unique index on
        // User.VerificationCode, and the write starts over with a new one. One that another tab has stored since, and
        // shown, stays. The statement answers with what is stored, so no read after it can fail.
        return await WriteTransaction.RunAsync(writeDb, async () => (await writeDb.Database.SqlQuery<string>($"""
            UPDATE "AspNetUsers" SET verification_code = COALESCE(verification_code, {PublicVerificationCode.New()})
            WHERE id = {userId} RETURNING verification_code AS "Value"
            """).ToListAsync()).Single());
    }

    public async Task SubmitAccountForVerificationAsync(AddExternalAccountRequest request)
    {
        int userId = ActiveUser.RequireUserId();

        // Cleaned here, since the context's own cleaning does not see the statement that stores them.
        string profileUrl = PlainText.Stored(request.ProfileUrl, "Profile URL");
        string handle = PlainText.Stored(request.Handle, "Handle");

        if (!SafeUri.TryCreate(profileUrl, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ExternalVerificationValidationException(["Profile URL must be an absolute http or https URL."]);
        if (profileUrl.Length > ExternalVerificationConstants.MaxProfileUrlLength)
            throw new ExternalVerificationValidationException(
                [$"Profile URL must be {ExternalVerificationConstants.MaxProfileUrlLength} characters or fewer."]);

        if (string.IsNullOrWhiteSpace(handle))
            throw new ExternalVerificationValidationException(["Handle is required."]);
        handle = handle.Trim();
        if (handle.Length > ExternalVerificationConstants.MaxHandleLength)
            throw new ExternalVerificationValidationException(
                [$"Handle must be {ExternalVerificationConstants.MaxHandleLength} characters or fewer."]);

        ExternalPlatform platform = await writeDb.ExternalPlatforms
            .SingleOrDefaultAsync(p => p.ExternalPlatformId == request.ExternalPlatformId)
            ?? throw new ExternalVerificationValidationException([$"Platform {request.ExternalPlatformId} doesn't exist."]);
        if (!platform.SupportsVerification)
            throw new ExternalVerificationValidationException([$"{platform.Name} does not support verification."]);
        if (platform.DomainPattern is { } domain && !ExternalPlatformSite.Contains(domain, uri))
            throw new ExternalVerificationValidationException(
                [$"Profile URL must be an address on {domain}, {platform.Name}'s site."]);

        // The statement below holds it too, for a rejection stored meanwhile: here so that a refused request is not charged.
        if (await writeDb.UserExternalIdentities.AnyAsync(i => i.UserId == userId && i.ExternalPlatformId == request.ExternalPlatformId
                && i.VerificationStatus == VerificationStatusEnum.Rejected && i.RejectionReason != request.RejectionReasonShown))
            throw RejectedSinceShown($"your {platform.Name} account");

        rateLimit.EnsureAllowed(WriteActionKind.VerificationRequest, userId);

        // The code must exist before the author is told to go place it.
        await EnsureMyVerificationCodeAsync();

        // Upsert to Unverified — a re-submit after Rejected clears the prior review, same as a
        // fresh submission (settled: one row per user × platform, resubmission just resets it).
        // An account verified as it is asked for is left alone: a page opened before a moderator approved it
        // still offers the button, and the reset would undo the approval. In one statement, so that this also holds
        // for an approval stored while the request was on its way. So is a rejection whose reason the member has not
        // read, which the reset would take away.
        int stored = await WriteTransaction.RunAsync(writeDb, () => writeDb.Database.ExecuteSqlAsync($"""
            INSERT INTO user_external_identities AS stored
                (user_id, external_platform_id, profile_url, handle, verification_status, date_requested)
            VALUES ({userId}, {request.ExternalPlatformId}, {profileUrl}, {handle}, {(short)VerificationStatusEnum.Unverified}, {DateTime.UtcNow})
            ON CONFLICT (user_id, external_platform_id) DO UPDATE SET
                profile_url = EXCLUDED.profile_url, handle = EXCLUDED.handle, verification_status = EXCLUDED.verification_status,
                date_requested = EXCLUDED.date_requested, date_reviewed = NULL, reviewed_by_moderator_user_id = NULL, rejection_reason = NULL
            WHERE (stored.verification_status <> {(short)VerificationStatusEnum.Verified}
                    OR stored.profile_url <> EXCLUDED.profile_url OR stored.handle <> EXCLUDED.handle)
                AND (stored.verification_status <> {(short)VerificationStatusEnum.Rejected}
                    OR stored.rejection_reason IS NOT DISTINCT FROM {request.RejectionReasonShown})
            """));
        if (stored == 0 && await writeDb.UserExternalIdentities.AnyAsync(i => i.UserId == userId
                && i.ExternalPlatformId == request.ExternalPlatformId && i.VerificationStatus == VerificationStatusEnum.Rejected))
            throw RejectedSinceShown($"your {platform.Name} account");
    }

    // ── Author — per-link tier ────────────────────────────────────────────────────

    public async Task RequestLinkVerificationAsync(int storyExternalLinkId, string? rejectionReasonShown)
    {
        int userId = ActiveUser.RequireUserId();

        StoryExternalLink link = await writeDb.StoryExternalLinks
            .Include(l => l.Story)
            .SingleOrDefaultAsync(l => l.StoryExternalLinkId == storyExternalLinkId)
            ?? throw new KeyNotFoundException($"Story link {storyExternalLinkId} was not found.");

        if (link.Story.AuthorId != userId)
            throw new UnauthorizedAccessException("You must be the author of this story.");

        // A verified link has nothing to request, though an editor left open while a moderator approved it
        // still offers the button: nothing is charged for it.
        if (link.VerificationStatus == VerificationStatusEnum.Verified)
            return;

        bool accountVerified = await writeDb.UserExternalIdentities.AnyAsync(i =>
            i.UserId == userId && i.ExternalPlatformId == link.ExternalPlatformId &&
            i.VerificationStatus == VerificationStatusEnum.Verified);

        if (!accountVerified)
        {
            string platformName = await writeDb.ExternalPlatforms
                .Where(p => p.ExternalPlatformId == link.ExternalPlatformId)
                .Select(p => p.Name)
                .SingleAsync();
            throw new ExternalVerificationValidationException([$"Verify your {platformName} account first."]);
        }

        // The write below holds it too, for a rejection stored meanwhile: here so that a refused request is not charged.
        if (link.VerificationStatus == VerificationStatusEnum.Rejected && link.RejectionReason != rejectionReasonShown)
            throw RejectedSinceShown("this link");

        rateLimit.EnsureAllowed(WriteActionKind.VerificationRequest, userId);

        // Back to pending, clearing the prior review, as the account tier's re-submit does: the link
        // queue lists only Unverified links, so a Rejected link left Rejected would never reach it. The
        // write itself leaves a verified link alone, since a moderator may have approved it meanwhile, and one rejected
        // for a reason the author has not read, which it would take away.
        DateTime now = DateTime.UtcNow;
        int requested = await WriteTransaction.RunAsync(writeDb, () => writeDb.StoryExternalLinks
            .Where(l => l.StoryExternalLinkId == storyExternalLinkId && l.VerificationStatus != VerificationStatusEnum.Verified
                        && (l.VerificationStatus != VerificationStatusEnum.Rejected || l.RejectionReason == rejectionReasonShown))
            .ExecuteUpdateAsync(u => u
                .SetProperty(l => l.VerificationStatus, VerificationStatusEnum.Unverified)
                .SetProperty(l => l.DateVerificationRequested, now)
                .SetProperty(l => l.RejectionReason, (string?)null)));
        if (requested > 0) return;
        VerificationStatusEnum status = await writeDb.StoryExternalLinks
            .Where(l => l.StoryExternalLinkId == storyExternalLinkId)
            .Select(l => (VerificationStatusEnum?)l.VerificationStatus)
            .SingleOrDefaultAsync()
            ?? throw new KeyNotFoundException($"Story link {storyExternalLinkId} was not found.");
        if (status == VerificationStatusEnum.Rejected) throw RejectedSinceShown("this link");
    }

    /// <summary>The refusal of a new request over a rejection that its author has not been shown, the same in both tiers.</summary>
    private static ExternalVerificationValidationException RejectedSinceShown(string what) =>
        new([$"A moderator has reviewed {what} since you last saw it here and couldn't confirm it, so nothing was sent. Read the reason, then ask again."]);

    // ── Moderator — account tier ──────────────────────────────────────────────────

    public async Task ApproveAccountVerificationAsync(int userExternalIdentityId, ReviewedAccountDto reviewed)
    {
        int modId = ActiveUser.RequireModerator();
        int userId = await DecideAccountAsync(userExternalIdentityId, reviewed, modId, VerificationStatusEnum.Verified, reason: null);

        // Never the acting moderator (a moderator reviewing their own account): no receipt for their
        // own act — the job drop-self did before an owner ruling null-sourced the band (layer2-services.md).
        try { if (userId != modId) await notifications.NotifyExternalAccountVerifiedAsync(userId); }
        catch (Exception ex) { logger.LogWarning(ex, "ExternalAccountVerified notification failed for identity {Id}", userExternalIdentityId); }
    }

    public async Task RejectAccountVerificationAsync(int userExternalIdentityId, ReviewedAccountDto reviewed, string reason)
    {
        int modId = ActiveUser.RequireModerator();
        reason = PlainText.Stored(reason, "The reason"); // stored set-based in DecideAccountAsync
        EnsureReasonFits(reason);
        int userId = await DecideAccountAsync(userExternalIdentityId, reviewed, modId, VerificationStatusEnum.Rejected, reason);

        try { if (userId != modId) await notifications.NotifyExternalAccountRejectedAsync(userId); }
        catch (Exception ex) { logger.LogWarning(ex, "ExternalAccountRejected notification failed for identity {Id}", userExternalIdentityId); }
    }

    /// <summary>
    /// Records a moderator's decision on an account request still pending (Unverified, what the queue
    /// lists) for what the moderator saw, and returns the account owner's id. The update is conditional on
    /// both, so a double click, a second moderator, a reject over a verified account or an address or handle
    /// that nobody has looked at changes nothing and refuses before any notification is sent.
    /// </summary>
    private async Task<int> DecideAccountAsync(
        int userExternalIdentityId, ReviewedAccountDto reviewed, int modId, VerificationStatusEnum outcome, string? reason)
    {
        IQueryable<UserExternalIdentity> request = writeDb.UserExternalIdentities
            .Where(i => i.UserExternalIdentityId == userExternalIdentityId);
        IQueryable<UserExternalIdentity> pending = request.Where(i => i.VerificationStatus == VerificationStatusEnum.Unverified);
        var account = await request
            .Select(i => new { i.UserId, i.User.UserName, Platform = i.ExternalPlatform.Name })
            .SingleOrDefaultAsync()
            ?? throw new KeyNotFoundException($"Verification request {userExternalIdentityId} was not found.");

        DateTime now = DateTime.UtcNow;
        int affected = await WriteTransaction.RunAsync(writeDb, () => pending
            .Where(i => i.ProfileUrl == reviewed.ProfileUrl && i.Handle == reviewed.Handle)
            .ExecuteUpdateAsync(u => u
                .SetProperty(i => i.VerificationStatus, outcome)
                .SetProperty(i => i.DateReviewed, now)
                .SetProperty(i => i.ReviewedByModeratorUserId, modId)
                .SetProperty(i => i.RejectionReason, reason)));
        if (affected == 0)
            throw new ExternalVerificationValidationException([await pending.AnyAsync()
                ? $"{account.UserName} has given another address or handle for {account.Platform} since you saw this request, "
                    + "so nothing was decided. Open the profile again before you decide."
                : "This account verification was already handled."]);

        return account.UserId;
    }

    // ── Moderator — per-link tier ─────────────────────────────────────────────────

    public async Task ApproveLinkVerificationAsync(int storyExternalLinkId)
    {
        // The per-link tier records no reviewer, and the outcome notification is null-sourced (owner ruling — the
        // moderator is never named to the author); the id only keeps a moderator reviewing their own
        // story's link from notifying themselves.
        int modId = ActiveUser.RequireModerator();
        (int storyId, int? authorId) = await DecideLinkAsync(storyExternalLinkId, VerificationStatusEnum.Verified, reason: null);

        try
        {
            if (authorId is int author && author != modId)
                await notifications.NotifyExternalLinkVerifiedAsync(author, storyId);
        }
        catch (Exception ex) { logger.LogWarning(ex, "ExternalLinkVerified notification failed for link {Id}", storyExternalLinkId); }
    }

    public async Task RejectLinkVerificationAsync(int storyExternalLinkId, string reason)
    {
        int modId = ActiveUser.RequireModerator(); // see ApproveLinkVerificationAsync
        reason = PlainText.Stored(reason, "The reason"); // stored set-based in DecideLinkAsync
        EnsureReasonFits(reason);
        (int storyId, int? authorId) = await DecideLinkAsync(storyExternalLinkId, VerificationStatusEnum.Rejected, reason);

        try
        {
            if (authorId is int author && author != modId)
                await notifications.NotifyExternalLinkRejectedAsync(author, storyId);
        }
        catch (Exception ex) { logger.LogWarning(ex, "ExternalLinkRejected notification failed for link {Id}", storyExternalLinkId); }
    }

    /// <summary>
    /// The per-link twin of <see cref="DecideAccountAsync"/>: pending is Unverified with a request on
    /// record. It takes no address: another one is another row (<see cref="ServerStoryWriteService"/>'s
    /// update). Unlike the link queue, it does not re-check that the author's account is still verified:
    /// a link already verified stays so when its author re-submits that account, so a decision racing
    /// the re-submit leaves no state that could not arise anyway. Returns the link's story and its author.
    /// </summary>
    private async Task<(int StoryId, int? AuthorId)> DecideLinkAsync(int storyExternalLinkId, VerificationStatusEnum outcome, string? reason)
    {
        var link = await writeDb.StoryExternalLinks
            .Where(l => l.StoryExternalLinkId == storyExternalLinkId)
            .Select(l => new { l.StoryId, l.Story.AuthorId })
            .SingleOrDefaultAsync()
            ?? throw new KeyNotFoundException($"Story link {storyExternalLinkId} was not found.");

        int affected = await WriteTransaction.RunAsync(writeDb, () => writeDb.StoryExternalLinks
            .Where(l => l.StoryExternalLinkId == storyExternalLinkId
                        && l.VerificationStatus == VerificationStatusEnum.Unverified
                        && l.DateVerificationRequested != null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(l => l.VerificationStatus, outcome)
                .SetProperty(l => l.RejectionReason, reason)));
        if (affected == 0)
            throw new ExternalVerificationValidationException(["This link verification was already handled."]);

        return (link.StoryId, link.AuthorId);
    }

    /// <summary>Refuses a rejection reason past its column's length, the same in both tiers.</summary>
    private static void EnsureReasonFits(string reason)
    {
        if (reason.Length > ExternalVerificationConstants.MaxRejectionReasonLength)
            throw new ExternalVerificationValidationException(
                [$"The reason must be {ExternalVerificationConstants.MaxRejectionReasonLength} characters or fewer."]);
    }
}
