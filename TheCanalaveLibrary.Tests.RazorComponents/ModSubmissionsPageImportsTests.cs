using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render + interaction tests for the <see cref="ModSubmissionsPage"/> Imports tab (WU39):
/// the two review queues (account tier, per-link tier), Approve/Reject callbacks firing
/// with the correct id, and reject requiring a reason — mirrors the existing Stories-tab idiom in
/// the same page. Role gating ([Authorize(Roles="Moderator,Admin")]) is the services' concern,
/// covered in Integration (ExternalVerificationEndpointsTests) — this tier fakes the services and
/// renders directly. Tier: RazorComponents (bUnit).
/// </summary>
public class ModSubmissionsPageImportsTests : BunitContext
{
    private readonly FakeExternalVerificationWriteService _verification = new();

    public ModSubmissionsPageImportsTests()
    {
        Services.AddSingleton<IModerationWriteService>(new FakeModerationWriteService());
        Services.AddSingleton<IExternalVerificationWriteService>(_verification);
    }

    private async Task<IRenderedComponent<ModSubmissionsPage>> RenderOnImportsTabAsync()
    {
        IRenderedComponent<ModSubmissionsPage> cut = Render<ModSubmissionsPage>();
        await cut.FindButton("Imports").ClickAsync(new());
        return cut;
    }

    [Fact]
    public async Task ImportsTab_NoPendingItems_ShowsEmptyStates()
    {
        IRenderedComponent<ModSubmissionsPage> cut = await RenderOnImportsTabAsync();

        cut.Markup.Should().Contain("No pending account verifications.");
        cut.Markup.Should().Contain("No pending link verifications.");
    }

    [Fact]
    public async Task ImportsTab_RendersPendingAccount_WithCodeAndProfileLink()
    {
        _verification.PendingAccounts =
        [
            new PendingAccountVerificationDto(7, 3, "gengarlover", 1, "Archive of Our Own",
                "https://archiveofourown.org/users/gengarlover", "gengarlover", "TCL-Verify-ABC234", DateTime.UtcNow)
        ];

        IRenderedComponent<ModSubmissionsPage> cut = await RenderOnImportsTabAsync();

        cut.Markup.Should().Contain("gengarlover");
        cut.Markup.Should().Contain("TCL-Verify-ABC234");
        cut.Find("a[href='https://archiveofourown.org/users/gengarlover']").Should().NotBeNull();
    }

    [Fact]
    public async Task ImportsTab_ApproveAccount_CallsService_AndRemovesFromQueue()
    {
        _verification.PendingAccounts =
        [
            new PendingAccountVerificationDto(7, 3, "gengarlover", 1, "Archive of Our Own",
                "https://archiveofourown.org/users/gengarlover", "gengarlover", "TCL-Verify-ABC234", DateTime.UtcNow)
        ];

        IRenderedComponent<ModSubmissionsPage> cut = await RenderOnImportsTabAsync();
        await cut.FindButton("Approve").ClickAsync(new());

        _verification.ApprovedAccountId.Should().Be(7);
        cut.Markup.Should().Contain("No pending account verifications.");
    }

    [Fact]
    public async Task ImportsTab_RejectAccount_EmptyReason_ShowsError_DoesNotCallService()
    {
        _verification.PendingAccounts =
        [
            new PendingAccountVerificationDto(7, 3, "gengarlover", 1, "Archive of Our Own",
                "https://archiveofourown.org/users/gengarlover", "gengarlover", "TCL-Verify-ABC234", DateTime.UtcNow)
        ];

        IRenderedComponent<ModSubmissionsPage> cut = await RenderOnImportsTabAsync();
        await cut.FindButton("Reject").ClickAsync(new());
        await cut.FindButton("Confirm reject").ClickAsync(new());

        cut.Markup.Should().Contain("A rejection reason is required.");
        _verification.RejectedAccount.Should().BeNull();
    }

    [Fact]
    public async Task ImportsTab_RejectAccount_WithReason_CallsService()
    {
        _verification.PendingAccounts =
        [
            new PendingAccountVerificationDto(7, 3, "gengarlover", 1, "Archive of Our Own",
                "https://archiveofourown.org/users/gengarlover", "gengarlover", "TCL-Verify-ABC234", DateTime.UtcNow)
        ];

        IRenderedComponent<ModSubmissionsPage> cut = await RenderOnImportsTabAsync();
        await cut.FindButton("Reject").ClickAsync(new());
        await cut.Find("textarea").ChangeAsync(new() { Value = "Code not found on profile." });
        await cut.FindButton("Confirm reject").ClickAsync(new());

        _verification.RejectedAccount.Should().Be((7, "Code not found on profile."));
    }

    [Fact]
    public async Task ImportsTab_RendersPendingLink_WithStoryAndAccountHandle()
    {
        _verification.PendingLinks =
        [
            new PendingLinkVerificationDto(42, 5, "Placed Story", "/story/5", 1, "Archive of Our Own",
                "https://archiveofourown.org/works/123", 3, "gengarlover", "gengarlover", DateTime.UtcNow)
        ];

        IRenderedComponent<ModSubmissionsPage> cut = await RenderOnImportsTabAsync();

        cut.Markup.Should().Contain("Placed Story");
        cut.Markup.Should().Contain("gengarlover");
        cut.Find("a[href='/story/5']").Should().NotBeNull();
        cut.Find("a[href='https://archiveofourown.org/works/123']").Should().NotBeNull();
    }

    [Fact]
    public async Task ImportsTab_ApproveLink_CallsService_AndRemovesFromQueue()
    {
        _verification.PendingLinks =
        [
            new PendingLinkVerificationDto(42, 5, "Placed Story", "/story/5", 1, "Archive of Our Own",
                "https://archiveofourown.org/works/123", 3, "gengarlover", "gengarlover", DateTime.UtcNow)
        ];

        IRenderedComponent<ModSubmissionsPage> cut = await RenderOnImportsTabAsync();
        await cut.FindButton("Approve").ClickAsync(new());

        _verification.ApprovedLinkId.Should().Be(42);
        cut.Markup.Should().Contain("No pending link verifications.");
    }

    [Fact]
    public async Task ImportsTab_RejectLink_WithReason_CallsService()
    {
        _verification.PendingLinks =
        [
            new PendingLinkVerificationDto(42, 5, "Placed Story", "/story/5", 1, "Archive of Our Own",
                "https://archiveofourown.org/works/123", 3, "gengarlover", "gengarlover", DateTime.UtcNow)
        ];

        IRenderedComponent<ModSubmissionsPage> cut = await RenderOnImportsTabAsync();
        await cut.FindButton("Reject").ClickAsync(new());
        await cut.Find("textarea").ChangeAsync(new() { Value = "Listed author doesn't match." });
        await cut.FindButton("Confirm reject").ClickAsync(new());

        _verification.RejectedLink.Should().Be((42, "Listed author doesn't match."));
    }

    [Theory]
    [InlineData(false)] // the account tier
    [InlineData(true)]  // the per-link tier
    public async Task ImportsTab_Reject_AnExpiredSession_ThenAnEmptyReason_OffersNoStaleSignIn(bool link)
    {
        // The flag travels with the message (the WU-ErrorHandling2 follow-up, WU-TrackerFixes; these two
        // tiers' resets were untested until its review fixes).
        if (link)
            _verification.PendingLinks =
            [
                new PendingLinkVerificationDto(42, 5, "Placed Story", "/story/5", 1, "Archive of Our Own",
                    "https://archiveofourown.org/works/123", 3, "gengarlover", "gengarlover", DateTime.UtcNow)
            ];
        else
            _verification.PendingAccounts =
            [
                new PendingAccountVerificationDto(7, 3, "gengarlover", 1, "Archive of Our Own",
                    "https://archiveofourown.org/users/gengarlover", "gengarlover", "TCL-Verify-ABC234", DateTime.UtcNow)
            ];
        _verification.RejectException = new SessionExpiredException();

        IRenderedComponent<ModSubmissionsPage> cut = await RenderOnImportsTabAsync();
        await cut.FindButton("Reject").ClickAsync(new());
        await cut.Find("textarea").ChangeAsync(new() { Value = "Code not found." });
        await cut.FindButton("Confirm reject").ClickAsync(new());
        cut.SignInLinks().Should().Be(1);

        await cut.Find("textarea").ChangeAsync(new() { Value = "" });
        await cut.FindButton("Confirm reject").ClickAsync(new());

        cut.Markup.Should().Contain("A rejection reason is required.");
        cut.SignInLinks().Should().Be(0);
    }

    [Theory]
    [InlineData(false, false)] // account approve
    [InlineData(false, true)]  // account reject
    [InlineData(true, false)]  // link approve
    [InlineData(true, true)]   // link reject
    public async Task ImportsTab_ADecisionAlreadyHandled_ShowsWhy_AndReloadsTheQueue(bool link, bool reject)
    {
        SeedOneRow(link);
        _verification.AlreadyHandled = true;

        IRenderedComponent<ModSubmissionsPage> cut = await RenderOnImportsTabAsync();
        await DecideAsync(cut, reject);

        cut.Markup.Should().Contain("This verification was already handled.");
        cut.Markup.Should().Contain(link ? "No pending link verifications." : "No pending account verifications.",
            "the queue reloads, so the row another moderator handled is gone");
    }

    [Theory]
    [InlineData(false, false)] // account approve
    [InlineData(false, true)]  // account reject
    [InlineData(true, false)]  // link approve
    [InlineData(true, true)]   // link reject
    public async Task ImportsTab_ARequestSinceDeleted_ShowsWhy_AndReloadsTheQueue(bool link, bool reject)
    {
        SeedOneRow(link);
        _verification.AlreadyHandled = true;
        _verification.HandledRefusal = new KeyNotFoundException();

        IRenderedComponent<ModSubmissionsPage> cut = await RenderOnImportsTabAsync();
        await DecideAsync(cut, reject);

        cut.Markup.Should().Contain(ExceptionPresenter.NotFoundMessage);
        cut.Markup.Should().Contain(link ? "No pending link verifications." : "No pending account verifications.");
    }

    [Fact]
    public async Task ImportsTab_ARefusal_ThenTheReloadFails_KeepsTheMessage_AndTheQueue()
    {
        SeedOneRow(link: false);
        IRenderedComponent<ModSubmissionsPage> cut = await RenderOnImportsTabAsync();
        _verification.AlreadyHandled = true;
        _verification.LoadException = new HttpRequestException("Network down.");

        await DecideAsync(cut, reject: false);

        cut.Markup.Should().Contain("This verification was already handled.");
        cut.Markup.Should().NotContain("Loading", "a failed reload must reset the loading state");
        cut.Markup.Should().Contain("TCL-Verify-ABC234", "the stale queue stays on screen");
    }

    [Fact]
    public async Task ARefusalMessage_DoesNotFollowTheModeratorToTheOtherTab()
    {
        SeedOneRow(link: false);
        _verification.AlreadyHandled = true;
        IRenderedComponent<ModSubmissionsPage> cut = await RenderOnImportsTabAsync();
        await DecideAsync(cut, reject: false);

        await cut.FindButton("Stories").ClickAsync(new());

        cut.Markup.Should().NotContain("already handled");
    }

    [Theory]
    [InlineData(false)] // a refusal on the link tier, then the account tier's reject
    [InlineData(true)]  // a refusal on the account tier, then the link tier's reject
    public async Task OpeningARejectPanel_ClearsAnEarlierRefusal(bool rejectLink)
    {
        SeedOneRow(link: false);
        SeedOneRow(link: true);
        _verification.AlreadyHandled = true;
        IRenderedComponent<ModSubmissionsPage> cut = await RenderOnImportsTabAsync();

        // The Approve buttons render account tier first; the refused tier reloads empty, leaving the other's row.
        await cut.FindAll("button").Where(b => b.TextContent.Trim() == "Approve").ElementAt(rejectLink ? 0 : 1)
            .ClickAsync(new());
        cut.Markup.Should().Contain("This verification was already handled.");

        await cut.FindButton("Reject").ClickAsync(new());

        cut.FindAll("textarea").Should().ContainSingle();
        cut.Markup.Should().NotContain("already handled", "beside the open panel it would read as if that row was handled");
    }

    [Theory]
    [InlineData(false)] // the account tier
    [InlineData(true)]  // the per-link tier
    public async Task TheRejectReason_IsBoundedByItsColumn(bool link)
    {
        // A refusal closes the panel, so a reason the server would refuse for its length must not be typeable.
        SeedOneRow(link);
        IRenderedComponent<ModSubmissionsPage> cut = await RenderOnImportsTabAsync();

        await cut.FindButton("Reject").ClickAsync(new());

        cut.Find("textarea").GetAttribute("maxlength").Should().Be($"{ExternalVerificationConstants.MaxRejectionReasonLength}");
    }

    private void SeedOneRow(bool link)
    {
        if (link)
            _verification.PendingLinks =
            [
                new PendingLinkVerificationDto(42, 5, "Placed Story", "/story/5", 1, "Archive of Our Own",
                    "https://archiveofourown.org/works/123", 3, "gengarlover", "gengarlover", DateTime.UtcNow)
            ];
        else
            _verification.PendingAccounts =
            [
                new PendingAccountVerificationDto(7, 3, "gengarlover", 1, "Archive of Our Own",
                    "https://archiveofourown.org/users/gengarlover", "gengarlover", "TCL-Verify-ABC234", DateTime.UtcNow)
            ];
    }

    private static async Task DecideAsync(IRenderedComponent<ModSubmissionsPage> cut, bool reject)
    {
        if (!reject)
        {
            await cut.FindButton("Approve").ClickAsync(new());
            return;
        }
        await cut.FindButton("Reject").ClickAsync(new());
        await cut.Find("textarea").ChangeAsync(new() { Value = "Not theirs." });
        await cut.FindButton("Confirm reject").ClickAsync(new());
    }

    // ── Fake ──────────────────────────────────────────────────────────────────────

    private sealed class FakeExternalVerificationWriteService : IExternalVerificationWriteService
    {
        public List<PendingAccountVerificationDto> PendingAccounts { get; set; } = [];
        public List<PendingLinkVerificationDto> PendingLinks { get; set; } = [];

        public int? ApprovedAccountId { get; private set; }
        public (int Id, string Reason)? RejectedAccount { get; private set; }
        public int? ApprovedLinkId { get; private set; }
        public (int Id, string Reason)? RejectedLink { get; private set; }

        /// <summary>When set, both reject calls throw it (the stale-flag sequence).</summary>
        public Exception? RejectException { get; set; }

        /// <summary>
        /// When set, every decision finds its row decided by another moderator: the row leaves the
        /// queue and the call refuses, as the server does.
        /// </summary>
        public bool AlreadyHandled { get; set; }

        /// <summary>What <see cref="AlreadyHandled"/> refuses with.</summary>
        public Exception HandledRefusal { get; set; } =
            new ExternalVerificationValidationException(["This verification was already handled."]);

        /// <summary>When set, both queue reads throw it (the reload-after-refusal failure).</summary>
        public Exception? LoadException { get; set; }

        private void ThrowIfAlreadyHandled()
        {
            if (!AlreadyHandled) return;
            PendingAccounts = [];
            PendingLinks = [];
            throw HandledRefusal;
        }

        public Task<IReadOnlyList<VerificationPlatformDto>> GetVerificationPlatformsAsync() =>
            Task.FromResult((IReadOnlyList<VerificationPlatformDto>)Array.Empty<VerificationPlatformDto>());

        public Task<IReadOnlyList<ExternalAccountDto>> GetMyExternalAccountsAsync() =>
            Task.FromResult((IReadOnlyList<ExternalAccountDto>)Array.Empty<ExternalAccountDto>());

        public Task<IReadOnlyList<PendingAccountVerificationDto>> GetPendingAccountVerificationsAsync() =>
            LoadException is not null
                ? throw LoadException
                : Task.FromResult((IReadOnlyList<PendingAccountVerificationDto>)PendingAccounts);

        public Task<IReadOnlyList<PendingLinkVerificationDto>> GetPendingLinkVerificationsAsync() =>
            LoadException is not null
                ? throw LoadException
                : Task.FromResult((IReadOnlyList<PendingLinkVerificationDto>)PendingLinks);

        public Task<string> EnsureMyVerificationCodeAsync() =>
            throw new NotImplementedException("Not exercised by ModSubmissionsPage.");

        public Task SubmitAccountForVerificationAsync(AddExternalAccountRequest request) =>
            throw new NotImplementedException("Not exercised by ModSubmissionsPage.");

        public Task RequestLinkVerificationAsync(int storyExternalLinkId) =>
            throw new NotImplementedException("Not exercised by ModSubmissionsPage.");

        public Task ApproveAccountVerificationAsync(int userExternalIdentityId)
        {
            ThrowIfAlreadyHandled();
            ApprovedAccountId = userExternalIdentityId;
            PendingAccounts = PendingAccounts.Where(a => a.UserExternalIdentityId != userExternalIdentityId).ToList();
            return Task.CompletedTask;
        }

        public Task RejectAccountVerificationAsync(int userExternalIdentityId, string reason)
        {
            if (RejectException is not null) throw RejectException;
            ThrowIfAlreadyHandled();
            RejectedAccount = (userExternalIdentityId, reason);
            PendingAccounts = PendingAccounts.Where(a => a.UserExternalIdentityId != userExternalIdentityId).ToList();
            return Task.CompletedTask;
        }

        public Task ApproveLinkVerificationAsync(int storyExternalLinkId)
        {
            ThrowIfAlreadyHandled();
            ApprovedLinkId = storyExternalLinkId;
            PendingLinks = PendingLinks.Where(l => l.StoryExternalLinkId != storyExternalLinkId).ToList();
            return Task.CompletedTask;
        }

        public Task RejectLinkVerificationAsync(int storyExternalLinkId, string reason)
        {
            if (RejectException is not null) throw RejectException;
            ThrowIfAlreadyHandled();
            RejectedLink = (storyExternalLinkId, reason);
            PendingLinks = PendingLinks.Where(l => l.StoryExternalLinkId != storyExternalLinkId).ToList();
            return Task.CompletedTask;
        }
    }
}
