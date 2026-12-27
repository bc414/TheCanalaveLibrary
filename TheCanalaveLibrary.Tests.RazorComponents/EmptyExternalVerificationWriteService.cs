using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="IExternalVerificationWriteService"/> for a page that injects it but is not under test for
/// it: every list read returns empty, and every other member throws.
/// </summary>
public sealed class EmptyExternalVerificationWriteService : IExternalVerificationWriteService
{
    public Task<IReadOnlyList<VerificationPlatformDto>> GetVerificationPlatformsAsync() => Task.FromResult<IReadOnlyList<VerificationPlatformDto>>([]);
    public Task<IReadOnlyList<ExternalAccountDto>> GetMyExternalAccountsAsync() => Task.FromResult<IReadOnlyList<ExternalAccountDto>>([]);
    public Task<IReadOnlyList<PendingAccountVerificationDto>> GetPendingAccountVerificationsAsync() => Task.FromResult<IReadOnlyList<PendingAccountVerificationDto>>([]);
    public Task<IReadOnlyList<PendingLinkVerificationDto>> GetPendingLinkVerificationsAsync() => Task.FromResult<IReadOnlyList<PendingLinkVerificationDto>>([]);
    public Task<string> EnsureMyVerificationCodeAsync() => throw new NotImplementedException();
    public Task SubmitAccountForVerificationAsync(AddExternalAccountRequest request) => throw new NotImplementedException();
    public Task RequestLinkVerificationAsync(int storyExternalLinkId, string? rejectionReasonShown) => throw new NotImplementedException();
    public Task ApproveAccountVerificationAsync(int userExternalIdentityId, ReviewedAccountDto reviewed) => throw new NotImplementedException();
    public Task RejectAccountVerificationAsync(int userExternalIdentityId, ReviewedAccountDto reviewed, string reason) => throw new NotImplementedException();
    public Task ApproveLinkVerificationAsync(int storyExternalLinkId) => throw new NotImplementedException();
    public Task RejectLinkVerificationAsync(int storyExternalLinkId, string reason) => throw new NotImplementedException();
}
