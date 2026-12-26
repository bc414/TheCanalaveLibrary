namespace TheCanalaveLibrary.Core;

/// <summary>
/// Write side of the Following/Vouches feature cluster. Inherits the read side so the profile
/// dispatcher can inject the narrowest needed interface while still having a single DI registration
/// pair. Implemented by <c>ServerFollowingWriteService</c>.
/// </summary>
public interface IFollowingWriteService : IFollowingReadService
{
    /// <summary>
    /// Records the current user as following <paramref name="targetUserId"/>. Idempotent — no-op if
    /// the row already exists. Guards against self-follow (throws <see cref="FollowingValidationException"/>).
    /// <c>ReceiveAlerts</c> defaults to <c>true</c> on the new row.
    /// <!-- New-follower notification ships via NotifyNewFollowerAsync (WU22, done). -->
    /// </summary>
    /// <returns>The alerts setting now stored, which a follow already there keeps.</returns>
    Task<bool> FollowAsync(int targetUserId);

    /// <summary>
    /// Removes the current user's follow of <paramref name="targetUserId"/>. Idempotent — no-op if
    /// no row exists.
    /// </summary>
    Task UnfollowAsync(int targetUserId);

    /// <summary>
    /// Toggles the alert-bell preference on an existing follow row. Throws
    /// <see cref="FollowingValidationException"/> if the current user does not follow
    /// <paramref name="targetUserId"/>. Turning alerts <b>on</b> where they were off is a raise — it
    /// re-enrolls the caller in the target's fan-out — so it requires the target's profile to be
    /// visible (<see cref="KeyNotFoundException"/> otherwise); turning them off is a clear and always
    /// succeeds (owner ruling, WU-AccessGateSweep2).
    /// </summary>
    Task SetReceiveAlertsAsync(int targetUserId, bool receiveAlerts);

    /// <summary>
    /// Creates a vouch from the current user to <paramref name="targetUserId"/> with an optional
    /// rich-text note. Sanitizes <paramref name="vouchText"/> via <c>IHtmlSanitizationService</c>
    /// before persisting (sanitize-once-on-save — <c>layer2-services.md</c>). Enforces the
    /// <see cref="FollowingConstants.MaxVouchesPerUser"/> limit (throws <see cref="VouchLimitException"/>
    /// at the 6th vouch). Guards against self-vouch (throws <see cref="FollowingValidationException"/>)
    /// and duplicate vouches (idempotent no-op).
    /// <!-- New-vouch notification ships via NotifyNewVouchAsync (WU22, done). -->
    /// </summary>
    /// <returns>False when a vouch already there keeps another note, so that this one was not saved.</returns>
    Task<bool> VouchAsync(int targetUserId, string? vouchText);

    /// <summary>
    /// Removes the current user's vouch for <paramref name="targetUserId"/>, and its note with it. Idempotent — no-op if
    /// the vouch does not exist. A vouch with a note is left unless <paramref name="withNote"/> says that its giver
    /// agreed to lose the note, which another tab may have given since the page was read.
    /// </summary>
    /// <returns>False when the vouch was left because it has a note.</returns>
    Task<bool> RemoveVouchAsync(int targetUserId, bool withNote);
}
