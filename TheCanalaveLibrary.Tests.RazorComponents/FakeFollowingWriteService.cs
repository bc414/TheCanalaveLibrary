using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// In-memory stand-in for <see cref="IFollowingWriteService"/> used by <see cref="FollowButtonTests"/>
/// and <see cref="VouchButtonTests"/>. Records the calls tests assert on, without needing a host
/// or database.
/// </summary>
public class FakeFollowingWriteService : IFollowingWriteService
{
    public List<int> FollowCalls { get; } = [];
    public List<int> UnfollowCalls { get; } = [];
    public List<(int TargetUserId, bool ReceiveAlerts)> SetAlertsCalls { get; } = [];

    /// <summary>Set to make every write throw — the server refused it (error-path tests).</summary>
    public Exception? WriteThrows { get; set; }

    /// <summary>What a follow or a vouch answers. False: another tab's row was there and kept its own value.</summary>
    public bool Answer { get; set; } = true;

    /// <summary>Whether the vouch to be removed has a note, without whose loss agreed to it stays.</summary>
    public bool VouchHasNote { get; set; }

    private Task<bool> Done() => WriteThrows is { } ex ? Task.FromException<bool>(ex) : Task.FromResult(Answer);

    public Task<bool> FollowAsync(int targetUserId) { FollowCalls.Add(targetUserId); return Done(); }
    public Task UnfollowAsync(int targetUserId) { UnfollowCalls.Add(targetUserId); return Done(); }
    public Task SetReceiveAlertsAsync(int targetUserId, bool receiveAlerts) { SetAlertsCalls.Add((targetUserId, receiveAlerts)); return Done(); }
    public Task<bool> VouchAsync(int targetUserId, string? vouchText) => Done();
    public async Task<bool> RemoveVouchAsync(int targetUserId, bool withNote) => await Done() && (withNote || !VouchHasNote);

    // Read method — returns a harmless default; not exercised by the component render tests.
    public Task<UserRelationshipStateDto> GetRelationshipStateAsync(int targetUserId) =>
        Task.FromResult(new UserRelationshipStateDto(false, false, false, 0));
}
