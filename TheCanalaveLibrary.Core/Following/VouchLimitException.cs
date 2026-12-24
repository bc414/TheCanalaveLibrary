namespace TheCanalaveLibrary.Core;

/// <summary>
/// Thrown by <see cref="IFollowingWriteService.VouchAsync"/> when the acting user already holds
/// <see cref="FollowingConstants.MaxVouchesPerUser"/> outgoing vouches and attempts to add a sixth.
/// <c>VouchButton</c> says the same, without opening its dialog, while
/// <c>UserRelationshipStateDto.OutgoingVouchCount &gt;= MaxVouchesPerUser</c>.
/// </summary>
public sealed class VouchLimitException() : Exception(
    $"You have reached the maximum of {FollowingConstants.MaxVouchesPerUser} vouches. " +
    "Remove an existing vouch before adding a new one.");
