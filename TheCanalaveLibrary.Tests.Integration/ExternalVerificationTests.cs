using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Integration tests for the two-tier verification workflow (WU39, settled 2026-07-24): the account
/// tier (<see cref="UserExternalIdentity"/>, confirmed once
/// per user × platform) and the per-link tier (existing <see cref="StoryExternalLink.VerificationStatus"/>,
/// gated on the account tier already being Verified). Tier: Integration (real Testcontainers
/// Postgres — the unique-index upsert semantics and the queue filters must be real).
/// </summary>
[Collection("Postgres")]
public class ExternalVerificationTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _authorId;
    private int _modId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _authorId = await SeedUserAsync("Author");
        _modId = await SeedUserAsync("Mod");
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private async Task<int> SeedExternalLinkAsync(
        int storyId, short platformId = 1,
        string url = "https://archiveofourown.org/works/999", DateTime? requestedAt = null)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var link = new StoryExternalLink
        {
            StoryId = storyId,
            ExternalPlatformId = platformId,
            Url = url,
            VerificationStatus = VerificationStatusEnum.Unverified,
            DateVerificationRequested = requestedAt
        };
        db.StoryExternalLinks.Add(link);
        await db.SaveChangesAsync();
        return link.StoryExternalLinkId;
    }

    private async Task SubmitAccountAsync(int userId, short platformId, string handle, string? profileUrl = null, string? reasonShown = null)
    {
        SetActiveUser(userId);
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationWriteService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();
        await svc.SubmitAccountForVerificationAsync(new AddExternalAccountRequest(
            platformId, profileUrl ?? Reviewed(handle, platformId).ProfileUrl, handle, reasonShown));
    }

    /// <summary>What the queue shows of an account submitted with <paramref name="handle"/> alone.</summary>
    private static ReviewedAccountDto Reviewed(string handle, short platformId = 1) =>
        new($"https://{(platformId == 1 ? "archiveofourown.org" : "www.fanfiction.net")}/users/{handle}", handle);

    private async Task<int> GetIdentityIdAsync(int userId, short platformId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return db.UserExternalIdentities
            .Single(i => i.UserId == userId && i.ExternalPlatformId == platformId)
            .UserExternalIdentityId;
    }

    /// <summary>Submits and mod-approves an account in one call — the setup most link-tier tests need.</summary>
    private async Task VerifyAccountAsync(int userId, short platformId, string handle)
    {
        await SubmitAccountAsync(userId, platformId, handle);
        int identityId = await GetIdentityIdAsync(userId, platformId);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationWriteService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();
        await svc.ApproveAccountVerificationAsync(identityId, Reviewed(handle, platformId));
    }

    // ── Account tier ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task EnsureMyVerificationCodeAsync_CreatesOnce_IdempotentOnSecondCall()
    {
        SetActiveUser(_authorId);
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationWriteService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();

        string first = await svc.EnsureMyVerificationCodeAsync();
        string second = await svc.EnsureMyVerificationCodeAsync();

        first.Should().StartWith("TCL-Verify-");
        second.Should().Be(first, "the code is lazily created once and reused — never regenerated");
    }

    [Fact]
    public async Task SubmitAccountForVerificationAsync_CreatesUnverified()
    {
        await SubmitAccountAsync(_authorId, 1, "gengarlover");

        SetActiveUser(_authorId);
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationReadService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationReadService>();
        IReadOnlyList<ExternalAccountDto> accounts = await svc.GetMyExternalAccountsAsync();

        accounts.Should().ContainSingle(a =>
            a.ExternalPlatformId == 1 && a.Status == VerificationStatusEnum.Unverified && a.Handle == "gengarlover");
    }

    [Fact]
    public async Task SubmitAccountForVerificationAsync_UnsupportedPlatform_Throws()
    {
        // ExternalPlatformId 7 = "Other" — SupportsVerification = false (seeded, no placement surface).
        SetActiveUser(_authorId);
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationWriteService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();

        Func<Task> act = () => svc.SubmitAccountForVerificationAsync(
            new AddExternalAccountRequest(7, "https://example.test/u/x", "x", null));

        await act.Should().ThrowAsync<ExternalVerificationValidationException>();
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("\\\\\u202E")] // The framework's own parse throws for this one.
    [InlineData("https://\u202E")] // The framework takes this one, though it names no host.
    public async Task SubmitAccountForVerificationAsync_InvalidProfileUrl_Throws(string url)
    {
        Func<Task> act = () => SubmitAccountAsync(_authorId, 1, "x", url);

        (await act.Should().ThrowAsync<ExternalVerificationValidationException>())
            .Which.Errors.Should().Equal("Profile URL must be an absolute http or https URL.");
    }

    [Theory]
    [InlineData(1, "https://example.com/users/newcomer", "Profile URL must be an address on archiveofourown.org, Archive of Our Own's site.")]
    [InlineData(3, "http://localhost/whatever", "Profile URL must be an address on wattpad.com, Wattpad's site.")]
    public async Task SubmitAccountForVerificationAsync_AnAddressOnAnotherSite_IsRefusedNamingTheSiteExpected(
        short platformId, string url, string error)
    {
        Func<Task> act = () => SubmitAccountAsync(_authorId, platformId, "newcomer", url);

        (await act.Should().ThrowAsync<ExternalVerificationValidationException>()).Which.Errors.Should().Equal(error);
        using IServiceScope scope = Factory.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().UserExternalIdentities.AnyAsync())
            .Should().BeFalse("a moderator would be asked to open it");
    }

    [Fact]
    public async Task SubmitAccountForVerificationAsync_ResubmitAfterReject_ResetsToUnverifiedAndClearsReason()
    {
        await SubmitAccountAsync(_authorId, 1, "gengarlover");
        int identityId = await GetIdentityIdAsync(_authorId, 1);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await using AsyncServiceScope modScope = Factory.Services.CreateAsyncScope();
        IExternalVerificationWriteService modSvc = modScope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();
        await modSvc.RejectAccountVerificationAsync(identityId, Reviewed("gengarlover"), "Code not found on profile.");

        // Upsert — same (user, platform) pair, not a second row (unique index would reject a duplicate insert).
        await SubmitAccountAsync(_authorId, 1, "gengarlover", reasonShown: "Code not found on profile.");

        SetActiveUser(_authorId);
        await using AsyncServiceScope readScope = Factory.Services.CreateAsyncScope();
        IExternalVerificationReadService readSvc = readScope.ServiceProvider.GetRequiredService<IExternalVerificationReadService>();
        ExternalAccountDto account = (await readSvc.GetMyExternalAccountsAsync()).Single(a => a.ExternalPlatformId == 1);

        account.Status.Should().Be(VerificationStatusEnum.Unverified);
        account.RejectionReason.Should().BeNull("re-submitting clears the prior rejection reason");
    }

    private async Task<UserExternalIdentity> GetIdentityAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().UserExternalIdentities
            .AsNoTracking().SingleAsync(i => i.UserId == _authorId && i.ExternalPlatformId == 1);
    }

    [Theory]
    [InlineData("gengarlover", null)]
    [InlineData(" \u2068gengarlover\u2069 ", "https://archiveofourown.org/users/gengarlover\u202C")] // as copied, stored without the marks
    public async Task SubmitAccountForVerificationAsync_OnAnAccountVerifiedAsAskedFor_ChangesNothing(string handle, string? profileUrl)
    {
        // A settings page left open while a moderator approved the account still offers Request review.
        await VerifyAccountAsync(_authorId, 1, "gengarlover");
        UserExternalIdentity approved = await GetIdentityAsync();

        await SubmitAccountAsync(_authorId, 1, handle, profileUrl);

        approved.VerificationStatus.Should().Be(VerificationStatusEnum.Verified);
        (await GetIdentityAsync()).Should().BeEquivalentTo(approved, "a stale click must not undo a moderator's approval");
    }

    [Theory]
    [InlineData("mimikyulover", "https://archiveofourown.org/users/gengarlover")]
    [InlineData("gengarlover", "https://archiveofourown.org/users/mimikyulover")]
    public async Task SubmitAccountForVerificationAsync_WithAnotherHandleOrAddress_PutsAVerifiedAccountBackToPending(string handle, string profileUrl)
    {
        await VerifyAccountAsync(_authorId, 1, "gengarlover");

        await SubmitAccountAsync(_authorId, 1, handle, profileUrl);

        (await GetIdentityAsync()).Should().Match<UserExternalIdentity>(i =>
            i.VerificationStatus == VerificationStatusEnum.Unverified && i.Handle == handle && i.ProfileUrl == profileUrl
            && i.DateReviewed == null && i.ReviewedByModeratorUserId == null);
    }

    [Theory]
    [InlineData("gengarlover", VerificationStatusEnum.Verified)]
    [InlineData("mimikyulover", VerificationStatusEnum.Unverified)]
    public async Task SubmitAccountForVerificationAsync_WhileAModeratorApproves_KeepsOnlyAnApprovalOfWhatItAsksFor(
        string handle, VerificationStatusEnum expected)
    {
        await SubmitAccountAsync(_authorId, 1, "gengarlover");
        UserExternalIdentity asked = await GetIdentityAsync();

        await WhileUncommittedAsync($"""
            UPDATE user_external_identities SET verification_status = {(short)VerificationStatusEnum.Verified}, date_reviewed = now(),
                reviewed_by_moderator_user_id = {_modId}
            WHERE user_external_identity_id = {asked.UserExternalIdentityId}
            """, () => SubmitAccountAsync(_authorId, 1, handle, asked.ProfileUrl));

        UserExternalIdentity stored = await GetIdentityAsync();
        stored.VerificationStatus.Should().Be(expected, "nobody has reviewed another handle");
        stored.Handle.Should().Be(handle);
        stored.ReviewedByModeratorUserId.Should().Be(expected == VerificationStatusEnum.Verified ? _modId : null);
    }

    [Fact]
    public async Task SubmitAccountForVerificationAsync_WhileAModeratorRejects_KeepsTheRejection()
    {
        await SubmitAccountAsync(_authorId, 1, "gengarlover");

        await FluentActions.Awaiting(() => WhileUncommittedAsync(
                $"UPDATE user_external_identities SET verification_status = {(short)VerificationStatusEnum.Rejected}, rejection_reason = 'No'",
                () => SubmitAccountAsync(_authorId, 1, "mimikyulover")))
            .Should().ThrowAsync<ExternalVerificationValidationException>("nobody has read the reason");

        (await GetIdentityAsync()).Should().Match<UserExternalIdentity>(i =>
            i.VerificationStatus == VerificationStatusEnum.Rejected && i.RejectionReason == "No" && i.Handle == "gengarlover");
    }

    [Fact]
    public async Task SubmitAccountForVerificationAsync_SentTwiceAtOnce_AnswersBoth()
    {
        await WhileUncommittedAsync($"""
            INSERT INTO user_external_identities (user_id, external_platform_id, profile_url, handle, verification_status)
            VALUES ({_authorId}, 1, 'https://archiveofourown.org/users/gengarlover', 'gengarlover', {(short)VerificationStatusEnum.Unverified})
            """, () => SubmitAccountAsync(_authorId, 1, "gengarlover"));

        (await GetIdentityAsync()).VerificationStatus.Should().Be(VerificationStatusEnum.Unverified);
    }

    [Fact]
    public async Task ApproveAccountVerificationAsync_FlipsStatus_StampsModAndDate_WritesNotification()
    {
        await SubmitAccountAsync(_authorId, 1, "gengarlover");
        int identityId = await GetIdentityIdAsync(_authorId, 1);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationWriteService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();
        await svc.ApproveAccountVerificationAsync(identityId, Reviewed("gengarlover"));

        using IServiceScope verifyScope = Factory.Services.CreateScope();
        ApplicationDbContext db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        UserExternalIdentity identity = db.UserExternalIdentities.Single(i => i.UserExternalIdentityId == identityId);

        identity.VerificationStatus.Should().Be(VerificationStatusEnum.Verified);
        identity.ReviewedByModeratorUserId.Should().Be(_modId);
        identity.DateReviewed.Should().NotBeNull();

        db.Notifications.Should().ContainSingle(n =>
            n.RecipientUserId == _authorId && n.NotificationTypeId == NotificationTypeEnum.ExternalAccountVerified
            && n.SourceUserId == null, "D5: the reviewing moderator is never named to the user");
    }

    [Fact]
    public async Task RejectAccountVerificationAsync_FlipsStatus_RecordsReason_WritesNotification()
    {
        await SubmitAccountAsync(_authorId, 1, "gengarlover");
        int identityId = await GetIdentityIdAsync(_authorId, 1);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationWriteService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();
        await svc.RejectAccountVerificationAsync(identityId, Reviewed("gengarlover"), "Code not found on profile.");

        using IServiceScope verifyScope = Factory.Services.CreateScope();
        ApplicationDbContext db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        UserExternalIdentity identity = db.UserExternalIdentities.Single(i => i.UserExternalIdentityId == identityId);

        identity.VerificationStatus.Should().Be(VerificationStatusEnum.Rejected);
        identity.RejectionReason.Should().Be("Code not found on profile.");

        db.Notifications.Should().ContainSingle(n =>
            n.RecipientUserId == _authorId && n.NotificationTypeId == NotificationTypeEnum.ExternalAccountRejected
            && n.SourceUserId == null, "D5: the reviewing moderator is never named to the user");
    }

    private async Task DecideAsync(int identityId, ReviewedAccountDto reviewed, bool reject)
    {
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationWriteService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();
        if (reject) await svc.RejectAccountVerificationAsync(identityId, reviewed, "Code not found on profile.");
        else await svc.ApproveAccountVerificationAsync(identityId, reviewed);
    }

    [Theory]
    [InlineData("mimikyulover", "https://archiveofourown.org/users/gengarlover", false)]
    [InlineData("mimikyulover", "https://archiveofourown.org/users/gengarlover", true)]
    [InlineData("gengarlover", "https://archiveofourown.org/users/mimikyulover", false)]
    [InlineData("gengarlover", "https://archiveofourown.org/users/mimikyulover", true)]
    public async Task AnAccountDecision_OnAnotherHandleOrAddressThanTheQueueShowed_ChangesNothing_AndSaysSo(
        string handle, string profileUrl, bool reject)
    {
        await SubmitAccountAsync(_authorId, 1, "gengarlover");
        await SubmitAccountAsync(_authorId, 1, handle, profileUrl);
        UserExternalIdentity asked = await GetIdentityAsync();

        await FluentActions.Invoking(() => DecideAsync(asked.UserExternalIdentityId, Reviewed("gengarlover"), reject))
            .Should().ThrowAsync<ExternalVerificationValidationException>().WithMessage("*another address or handle*nothing was decided*");

        (await GetIdentityAsync()).Should().BeEquivalentTo(asked, "nobody has looked at the new one");
        using (IServiceScope scope = Factory.Services.CreateScope())
            (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Notifications.AnyAsync()).Should().BeFalse();

        await DecideAsync(asked.UserExternalIdentityId, new(profileUrl, handle), reject);
        (await GetIdentityAsync()).VerificationStatus.Should().Be(reject ? VerificationStatusEnum.Rejected : VerificationStatusEnum.Verified);
    }

    [Fact]
    public async Task AnAccountApproval_WhileTheMemberChangesTheHandle_DoesNotVerifyTheNewOne()
    {
        await SubmitAccountAsync(_authorId, 1, "gengarlover");
        int identityId = await GetIdentityIdAsync(_authorId, 1);

        await FluentActions.Invoking(() => WhileUncommittedAsync(
                $"UPDATE user_external_identities SET handle = 'mimikyulover' WHERE user_external_identity_id = {identityId}",
                () => DecideAsync(identityId, Reviewed("gengarlover"), reject: false)))
            .Should().ThrowAsync<ExternalVerificationValidationException>().WithMessage("*another address or handle*");

        (await GetIdentityAsync()).VerificationStatus.Should().Be(VerificationStatusEnum.Unverified);
    }

    [Fact]
    public async Task AnAccountDecision_OnARequestSentAgainAsItWas_Holds()
    {
        await SubmitAccountAsync(_authorId, 1, "gengarlover");
        await SubmitAccountAsync(_authorId, 1, "gengarlover");

        await DecideAsync(await GetIdentityIdAsync(_authorId, 1), Reviewed("gengarlover"), reject: false);

        (await GetIdentityAsync()).VerificationStatus.Should().Be(VerificationStatusEnum.Verified);
    }

    [Fact]
    public async Task AccountWrites_NonModerator_Throws()
    {
        await SubmitAccountAsync(_authorId, 1, "gengarlover");
        int identityId = await GetIdentityIdAsync(_authorId, 1);

        SetActiveUser(_authorId); // authenticated, not a moderator
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationWriteService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();

        Func<Task> act = () => svc.ApproveAccountVerificationAsync(identityId, Reviewed("gengarlover"));

        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task ModeratorActions_OnAnUnknownId_AreKeyNotFound_NotTheOld401()
    {
        // WU-ModerationIntegrity: SingleAsync on a client-supplied id threw
        // InvalidOperationException, which the endpoint layer maps to 401. Now 404.
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationWriteService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();

        await FluentActions.Invoking(() => svc.ApproveAccountVerificationAsync(999_999, Reviewed("x"))).Should().ThrowAsync<KeyNotFoundException>();
        await FluentActions.Invoking(() => svc.RejectLinkVerificationAsync(999_999, "x")).Should().ThrowAsync<KeyNotFoundException>();
    }

    [Fact]
    public async Task ModeratorQueues_RefuseANonModerator_InTheService()
    {
        // Owner ruling: the two queue reads gate in the service, not only at the endpoint — on the SSR
        // circuit there is no endpoint, only the page's [Authorize].
        SetActiveUser(_authorId);
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationReadService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationReadService>();

        await FluentActions.Invoking(() => svc.GetPendingAccountVerificationsAsync()).Should().ThrowAsync<UnauthorizedAccessException>();
        await FluentActions.Invoking(() => svc.GetPendingLinkVerificationsAsync()).Should().ThrowAsync<UnauthorizedAccessException>();
    }

    // ── Per-link tier ────────────────────────────────────────────────────────────

    [Fact]
    public async Task RequestLinkVerificationAsync_WithoutVerifiedAccount_Throws()
    {
        int storyId = await SeedStoryAsync(_authorId);
        int linkId = await SeedExternalLinkAsync(storyId);

        SetActiveUser(_authorId);
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationWriteService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();

        Func<Task> act = () => svc.RequestLinkVerificationAsync(linkId, null);

        await act.Should().ThrowAsync<ExternalVerificationValidationException>()
            .WithMessage("*account first*", "the account tier must be Verified before a per-link request is meaningful");
    }

    [Fact]
    public async Task RequestLinkVerificationAsync_NonOwner_Throws()
    {
        int storyId = await SeedStoryAsync(_authorId);
        int linkId = await SeedExternalLinkAsync(storyId);
        int otherUserId = await SeedUserAsync("NotTheAuthor");

        SetActiveUser(otherUserId);
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationWriteService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();

        Func<Task> act = () => svc.RequestLinkVerificationAsync(linkId, null);

        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task RequestLinkVerificationAsync_WithVerifiedAccount_SetsDateVerificationRequested()
    {
        int storyId = await SeedStoryAsync(_authorId);
        int linkId = await SeedExternalLinkAsync(storyId);
        await VerifyAccountAsync(_authorId, 1, "gengarlover");

        SetActiveUser(_authorId);
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationWriteService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();
        await svc.RequestLinkVerificationAsync(linkId, null);

        using IServiceScope verifyScope = Factory.Services.CreateScope();
        ApplicationDbContext db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.StoryExternalLinks.Single(l => l.StoryExternalLinkId == linkId)
            .DateVerificationRequested.Should().NotBeNull();
    }

    [Fact]
    public async Task ApproveLinkVerificationAsync_FlipsStatus_WritesNotification()
    {
        int storyId = await SeedStoryAsync(_authorId);
        int linkId = await SeedExternalLinkAsync(storyId, requestedAt: DateTime.UtcNow);
        await VerifyAccountAsync(_authorId, 1, "gengarlover");

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationWriteService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();
        await svc.ApproveLinkVerificationAsync(linkId);

        using IServiceScope verifyScope = Factory.Services.CreateScope();
        ApplicationDbContext db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.StoryExternalLinks.Single(l => l.StoryExternalLinkId == linkId)
            .VerificationStatus.Should().Be(VerificationStatusEnum.Verified);

        db.Notifications.Should().ContainSingle(n =>
            n.RecipientUserId == _authorId && n.NotificationTypeId == NotificationTypeEnum.ExternalLinkVerified
            && n.RelatedEntityId == storyId && n.SourceUserId == null, "D5: null-sourced");
    }

    [Fact]
    public async Task RejectLinkVerificationAsync_FlipsStatus_RecordsReason_WritesNotification_LinkNotHidden()
    {
        int storyId = await SeedStoryAsync(_authorId);
        int linkId = await SeedExternalLinkAsync(storyId, requestedAt: DateTime.UtcNow);
        await VerifyAccountAsync(_authorId, 1, "gengarlover");

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationWriteService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();
        await svc.RejectLinkVerificationAsync(linkId, "Listed author doesn't match.");

        using IServiceScope verifyScope = Factory.Services.CreateScope();
        ApplicationDbContext db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        StoryExternalLink link = db.StoryExternalLinks.Single(l => l.StoryExternalLinkId == linkId);

        link.VerificationStatus.Should().Be(VerificationStatusEnum.Rejected);
        link.RejectionReason.Should().Be("Listed author doesn't match.");
        // Settled 2026-07-24: a rejected link is NOT deleted/hidden — it stays a plain public link.

        db.Notifications.Should().ContainSingle(n =>
            n.RecipientUserId == _authorId && n.NotificationTypeId == NotificationTypeEnum.ExternalLinkRejected
            && n.SourceUserId == null, "D5: null-sourced");
    }

    [Fact]
    public async Task RequestLinkVerificationAsync_AfterRejection_ResetsToUnverified_AndReturnsToTheQueue()
    {
        int storyId = await SeedStoryAsync(_authorId);
        int linkId = await SeedExternalLinkAsync(storyId, requestedAt: DateTime.UtcNow);
        await VerifyAccountAsync(_authorId, 1, "gengarlover");

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await using (AsyncServiceScope modScope = Factory.Services.CreateAsyncScope())
            await modScope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>()
                .RejectLinkVerificationAsync(linkId, "Listed author doesn't match.");

        SetActiveUser(_authorId);
        await using (AsyncServiceScope authorScope = Factory.Services.CreateAsyncScope())
            await authorScope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>()
                .RequestLinkVerificationAsync(linkId, "Listed author doesn't match.");

        using (IServiceScope verifyScope = Factory.Services.CreateScope())
        {
            StoryExternalLink link = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
                .StoryExternalLinks.Single(l => l.StoryExternalLinkId == linkId);
            link.VerificationStatus.Should().Be(VerificationStatusEnum.Unverified);
            link.RejectionReason.Should().BeNull();
        }

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await using AsyncServiceScope queueScope = Factory.Services.CreateAsyncScope();
        IReadOnlyList<PendingLinkVerificationDto> queue = await queueScope.ServiceProvider
            .GetRequiredService<IExternalVerificationReadService>().GetPendingLinkVerificationsAsync();
        queue.Should().ContainSingle(p => p.StoryExternalLinkId == linkId, "a re-request puts the rejected link back in the queue");
    }

    [Fact]
    public async Task RequestLinkVerificationAsync_OnAVerifiedLink_LeavesItVerified()
    {
        // An editor left open while a moderator approved the link still offers Request verification.
        int storyId = await SeedStoryAsync(_authorId);
        int linkId = await SeedExternalLinkAsync(storyId, requestedAt: DateTime.UtcNow);
        await VerifyAccountAsync(_authorId, 1, "gengarlover");

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await using (AsyncServiceScope modScope = Factory.Services.CreateAsyncScope())
            await modScope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>()
                .ApproveLinkVerificationAsync(linkId);

        SetActiveUser(_authorId);
        await using (AsyncServiceScope authorScope = Factory.Services.CreateAsyncScope())
            await authorScope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>()
                .RequestLinkVerificationAsync(linkId, null);

        using IServiceScope verifyScope = Factory.Services.CreateScope();
        verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .StoryExternalLinks.Single(l => l.StoryExternalLinkId == linkId)
            .VerificationStatus.Should().Be(VerificationStatusEnum.Verified, "a stale click must not undo a moderator's approval");
    }

    [Theory]
    [InlineData(VerificationStatusEnum.Rejected, VerificationStatusEnum.Verified)]
    [InlineData(VerificationStatusEnum.Unverified, VerificationStatusEnum.Rejected)]
    public async Task RequestLinkVerificationAsync_WhileAModeratorDecides_KeepsTheDecision(VerificationStatusEnum read, VerificationStatusEnum decided)
    {
        int linkId = await SeedExternalLinkAsync(await SeedStoryAsync(_authorId), requestedAt: DateTime.UtcNow);
        await VerifyAccountAsync(_authorId, 1, "gengarlover");
        await ExecuteAsync($"UPDATE story_external_links SET verification_status = {(short)read}");

        SetActiveUser(_authorId);
        using IServiceScope scope = Factory.Services.CreateScope();
        Func<Task> request = () => WhileUncommittedAsync($"UPDATE story_external_links SET verification_status = {(short)decided}, rejection_reason = 'No'",
            () => scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>().RequestLinkVerificationAsync(linkId, null));
        if (decided == VerificationStatusEnum.Rejected)
            await request.Should().ThrowAsync<ExternalVerificationValidationException>("nobody has read the reason");
        else
            await request();

        using IServiceScope verifyScope = Factory.Services.CreateScope();
        verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>().StoryExternalLinks.Single()
            .VerificationStatus.Should().Be(decided);
    }

    /// <summary>The page showed what is asked for as waiting, or as rejected for another reason than the one stored since.</summary>
    [Theory]
    [InlineData(true, null)]
    [InlineData(true, "Listed author doesn't match.")]
    [InlineData(false, null)]
    [InlineData(false, "Code not found on profile.")]
    public async Task ARequestOverARejection_IsStoredOnlyOnceItsReasonWasShown_ThroughTheWasmClient(bool link, string? shown)
    {
        const string reason = "Not “yours”, & no code. 🦎";
        int storyId = await SeedStoryAsync(_authorId);
        int linkId = await SeedExternalLinkAsync(storyId, requestedAt: DateTime.UtcNow);
        await VerifyAccountAsync(_authorId, 1, "gengarlover");
        string table = link ? "story_external_links" : "user_external_identities";
        await ExecuteAsync($"UPDATE {table} SET verification_status = {(short)VerificationStatusEnum.Rejected}, rejection_reason = '{reason}'");
        SetActiveUser(_authorId);
        HttpClient http = Factory.CreateClient();
        ClientExternalVerificationWriteService client = new(http);
        Task askAsync(string? reasonShown) => link
            ? client.RequestLinkVerificationAsync(linkId, reasonShown)
            : client.SubmitAccountForVerificationAsync(new(1, "https://archiveofourown.org/users/other", "other", reasonShown));
        async Task<(VerificationStatusEnum Status, string? Reason)> readAsync()
        {
            if (!link) return (await client.GetMyExternalAccountsAsync()).Select(a => (a.Status, a.RejectionReason)).Single();
            StoryEditDTO story = (await new ClientStoryReadService(http).GetStoryForEditAsync(storyId))!;
            return story.ExternalLinks.Select(l => (l.VerificationStatus, l.RejectionReason)).Single();
        }

        await FluentActions.Awaiting(() => askAsync(shown)).Should().ThrowAsync<ExternalVerificationValidationException>()
            .WithMessage($"A moderator has reviewed {(link ? "this link" : "your * account")} since you last saw it here *");

        (VerificationStatusEnum, string? Reason) now = await readAsync();
        now.Should().Be((VerificationStatusEnum.Rejected, reason));
        await askAsync(now.Reason);
        (await readAsync()).Should().Be((VerificationStatusEnum.Unverified, null));
    }

    [Fact]
    public async Task RequestLinkVerificationAsync_AsTheLinkIsRemoved_IsNotFound()
    {
        int linkId = await SeedExternalLinkAsync(await SeedStoryAsync(_authorId));
        await VerifyAccountAsync(_authorId, 1, "gengarlover");

        SetActiveUser(_authorId);
        using IServiceScope scope = Factory.Services.CreateScope();
        await FluentActions.Awaiting(() => WhileUncommittedAsync("DELETE FROM story_external_links",
                () => scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>().RequestLinkVerificationAsync(linkId, null)))
            .Should().ThrowAsync<KeyNotFoundException>().WithMessage($"Story link {linkId} was not found.");
    }

    [Fact]
    public async Task AModeratorReviewingTheirOwnAccountAndLink_GetsNoOutcomeNotification()
    {
        // The guardrail's general rule (owner ruling, layer2-services.md §"Notification Generation"): 76–79 are
        // null-sourced (owner ruling), so drop-self no longer keeps a moderator's own review out of their bell —
        // the call site must. Before that ruling the moderator was the source and drop-self did it.
        int storyId = await SeedStoryAsync(_modId);
        int approvedLink = await SeedExternalLinkAsync(storyId, requestedAt: DateTime.UtcNow);
        int rejectedLink = await SeedExternalLinkAsync(storyId, url: "https://archiveofourown.org/works/1000", requestedAt: DateTime.UtcNow);
        await VerifyAccountAsync(_modId, 1, "modhandle");     // 76 — self-reviewed
        await SubmitAccountAsync(_modId, 2, "modhandle2");
        int rejectedIdentity = await GetIdentityIdAsync(_modId, 2);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await using (AsyncServiceScope scope = Factory.Services.CreateAsyncScope())
        {
            IExternalVerificationWriteService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();
            await svc.RejectAccountVerificationAsync(rejectedIdentity, Reviewed("modhandle2", 2), "Wrong handle."); // 77
            await svc.ApproveLinkVerificationAsync(approvedLink);                                                   // 78
            await svc.RejectLinkVerificationAsync(rejectedLink, "Not theirs.");                                    // 79
        }

        using IServiceScope verifyScope = Factory.Services.CreateScope();
        ApplicationDbContext db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Notifications.Where(n => n.RecipientUserId == _modId).Select(n => n.NotificationTypeId)
            .Should().NotContain(
            [
                NotificationTypeEnum.ExternalAccountVerified, NotificationTypeEnum.ExternalAccountRejected,
                NotificationTypeEnum.ExternalLinkVerified, NotificationTypeEnum.ExternalLinkRejected,
            ], "a moderator gets no receipt for their own review");
        db.UserExternalIdentities.Single(i => i.UserExternalIdentityId == rejectedIdentity)
            .VerificationStatus.Should().Be(VerificationStatusEnum.Rejected, "the review itself still lands");
    }

    [Fact]
    public async Task AnAccountDecision_OnARequestAlreadyDecided_ChangesNothing_AndSendsNoSecondNotification()
    {
        // A second moderator (or a double click) approving again, then rejecting over the approval.
        await VerifyAccountAsync(_authorId, 1, "gengarlover");
        int identityId = await GetIdentityIdAsync(_authorId, 1);
        int otherModId = await SeedUserAsync("OtherMod");

        SetActiveUser(FakeActiveUserContext.Moderator(otherModId));
        await using (AsyncServiceScope scope = Factory.Services.CreateAsyncScope())
        {
            IExternalVerificationWriteService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();
            await FluentActions.Invoking(() => svc.ApproveAccountVerificationAsync(identityId, Reviewed("gengarlover")))
                .Should().ThrowAsync<ExternalVerificationValidationException>().WithMessage("*already handled*");
            await FluentActions.Invoking(() => svc.RejectAccountVerificationAsync(identityId, Reviewed("gengarlover"), "Second look."))
                .Should().ThrowAsync<ExternalVerificationValidationException>().WithMessage("*already handled*");
        }

        using IServiceScope verifyScope = Factory.Services.CreateScope();
        ApplicationDbContext db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        UserExternalIdentity identity = db.UserExternalIdentities.Single(i => i.UserExternalIdentityId == identityId);
        identity.VerificationStatus.Should().Be(VerificationStatusEnum.Verified, "a reject never un-verifies a verified account");
        identity.ReviewedByModeratorUserId.Should().Be(_modId, "the first decision's review stands");
        identity.RejectionReason.Should().BeNull();
        db.Notifications.Where(n => n.RecipientUserId == _authorId).Select(n => n.NotificationTypeId)
            .Should().BeEquivalentTo([NotificationTypeEnum.ExternalAccountVerified], "the author hears one outcome, once");
    }

    [Fact]
    public async Task ALinkDecision_OnALinkAlreadyDecidedOrNeverRequested_ChangesNothing_AndSendsNoSecondNotification()
    {
        int storyId = await SeedStoryAsync(_authorId);
        int decidedLink = await SeedExternalLinkAsync(storyId, requestedAt: DateTime.UtcNow);
        int unrequestedLink = await SeedExternalLinkAsync(storyId, url: "https://archiveofourown.org/works/1000");
        await VerifyAccountAsync(_authorId, 1, "gengarlover");

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await using (AsyncServiceScope scope = Factory.Services.CreateAsyncScope())
        {
            IExternalVerificationWriteService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();
            await svc.ApproveLinkVerificationAsync(decidedLink);

            await FluentActions.Invoking(() => svc.ApproveLinkVerificationAsync(decidedLink))
                .Should().ThrowAsync<ExternalVerificationValidationException>().WithMessage("*already handled*");
            await FluentActions.Invoking(() => svc.RejectLinkVerificationAsync(decidedLink, "Second look."))
                .Should().ThrowAsync<ExternalVerificationValidationException>().WithMessage("*already handled*");
            await FluentActions.Invoking(() => svc.ApproveLinkVerificationAsync(unrequestedLink))
                .Should().ThrowAsync<ExternalVerificationValidationException>("a link with no request on record is not pending");
        }

        using IServiceScope verifyScope = Factory.Services.CreateScope();
        ApplicationDbContext db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        StoryExternalLink link = db.StoryExternalLinks.Single(l => l.StoryExternalLinkId == decidedLink);
        link.VerificationStatus.Should().Be(VerificationStatusEnum.Verified);
        link.RejectionReason.Should().BeNull();
        db.StoryExternalLinks.Single(l => l.StoryExternalLinkId == unrequestedLink)
            .VerificationStatus.Should().Be(VerificationStatusEnum.Unverified);
        db.Notifications.Where(n => n.RecipientUserId == _authorId).Select(n => n.NotificationTypeId)
            .Should().BeEquivalentTo([NotificationTypeEnum.ExternalAccountVerified, NotificationTypeEnum.ExternalLinkVerified],
                "the author hears each outcome once");
    }

    // ── Moderator queues ─────────────────────────────────────────────────────────

    [Fact]
    public async Task GetPendingAccountVerificationsAsync_OnlyReturnsUnverified()
    {
        await SubmitAccountAsync(_authorId, 1, "gengarlover"); // stays Unverified
        int otherUser = await SeedUserAsync("Other");
        await VerifyAccountAsync(otherUser, 2, "someone"); // submitted then approved — must not appear

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationReadService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationReadService>();
        IReadOnlyList<PendingAccountVerificationDto> pending = await svc.GetPendingAccountVerificationsAsync();

        pending.Should().ContainSingle(p => p.UserId == _authorId);
    }

    [Fact]
    public async Task GetPendingLinkVerificationsAsync_ExcludesRequestedLinkOnUnverifiedAccount()
    {
        int storyId = await SeedStoryAsync(_authorId);
        await SeedExternalLinkAsync(storyId, requestedAt: DateTime.UtcNow);
        await SubmitAccountAsync(_authorId, 1, "gengarlover"); // requested but NOT yet Verified

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationReadService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationReadService>();
        IReadOnlyList<PendingLinkVerificationDto> pending = await svc.GetPendingLinkVerificationsAsync();

        pending.Should().BeEmpty("no per-link queue item exists until the account tier is Verified for that platform");
    }

    [Fact]
    public async Task GetPendingLinkVerificationsAsync_IncludesLinkOnceAccountVerified()
    {
        int storyId = await SeedStoryAsync(_authorId);
        int linkId = await SeedExternalLinkAsync(storyId, requestedAt: DateTime.UtcNow);
        await VerifyAccountAsync(_authorId, 1, "gengarlover");

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationReadService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationReadService>();
        IReadOnlyList<PendingLinkVerificationDto> pending = await svc.GetPendingLinkVerificationsAsync();

        pending.Should().ContainSingle(p => p.StoryExternalLinkId == linkId && p.AccountHandle == "gengarlover");
    }

    [Fact]
    public async Task GetPendingLinkVerificationsAsync_ExcludesNotYetRequestedLink()
    {
        int storyId = await SeedStoryAsync(_authorId);
        await SeedExternalLinkAsync(storyId); // never requested (DateVerificationRequested null)
        await VerifyAccountAsync(_authorId, 1, "gengarlover");

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        IExternalVerificationReadService svc = scope.ServiceProvider.GetRequiredService<IExternalVerificationReadService>();
        IReadOnlyList<PendingLinkVerificationDto> pending = await svc.GetPendingLinkVerificationsAsync();

        pending.Should().BeEmpty();
    }

    // ── Story-page projection ────────────────────────────────────────────────────

    [Fact]
    public async Task StoryPageProjection_VerifiedLinkAndVerifiedAccount_SurfacesHandleAndProfileUrl()
    {
        int storyId = await SeedStoryAsync(_authorId);
        int linkId = await SeedExternalLinkAsync(storyId, requestedAt: DateTime.UtcNow);
        await VerifyAccountAsync(_authorId, 1, "gengarlover");

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await using AsyncServiceScope modScope = Factory.Services.CreateAsyncScope();
        IExternalVerificationWriteService modSvc = modScope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>();
        await modSvc.ApproveLinkVerificationAsync(linkId);

        await using AsyncServiceScope readScope = Factory.Services.CreateAsyncScope();
        IStoryReadService storyRead = readScope.ServiceProvider.GetRequiredService<IStoryReadService>();
        StoryDetailsDTO? details = await storyRead.GetStoryByIdAsync(storyId);

        StoryExternalLinkDto dto = details!.ExternalLinks.Single();
        dto.IsReviewed.Should().BeTrue();
        dto.AuthorAccountHandle.Should().Be("gengarlover");
        dto.AuthorAccountProfileUrl.Should().NotBeNull();
    }

    [Fact]
    public async Task StoryPageProjection_UnreviewedLink_HasNullHandleAndProfileUrl()
    {
        int storyId = await SeedStoryAsync(_authorId);
        await SeedExternalLinkAsync(storyId);
        await VerifyAccountAsync(_authorId, 1, "gengarlover"); // account verified, but link never reviewed

        await using AsyncServiceScope readScope = Factory.Services.CreateAsyncScope();
        IStoryReadService storyRead = readScope.ServiceProvider.GetRequiredService<IStoryReadService>();
        StoryDetailsDTO? details = await storyRead.GetStoryByIdAsync(storyId);

        StoryExternalLinkDto dto = details!.ExternalLinks.Single();
        dto.IsReviewed.Should().BeFalse();
        dto.AuthorAccountHandle.Should().BeNull();
        dto.AuthorAccountProfileUrl.Should().BeNull();
    }
}
