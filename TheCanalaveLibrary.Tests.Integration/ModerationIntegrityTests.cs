using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// The report-lifecycle integrity rules WU-ModerationIntegrity built (2026-09-30), per owner rulings
/// and audit findings — rule text in <c>layer2-services.md</c> §"Moderation Services":
/// <list type="bullet">
///   <item><b>Sibling closing</b> (owner ruling): a removal closes every other open report on the same
///   <c>(type, id)</c> target (soft and hard), the counter moves by the rows closed, every sibling
///   reporter hears it with their own report id; no-action and account actions close nothing; a
///   same-numbered target of another type is untouched; a claimed sibling closes; a Message target
///   closes its siblings with no counter.</item>
///   <item><b>A standing takedown</b> answers a removal's report: its reason and date stay, the reporters hear the
///   outcome, the author nothing.</item>
///   <item><b>Status guards</b>: a resolved report cannot be resolved again (any path), an
///   unknown id is <see cref="KeyNotFoundException"/>, two racing resolves have exactly one winner, a
///   User report cannot be removed.</item>
///   <item><b>Submission</b>: one open report per reporter per target (service check and the
///   index's race), a resolved report can be re-filed, anonymous reports are not deduped, the counter
///   moves once per row.</item>
///   <item><b><c>ReportedUserId</c></b> (owner ruling) for every target type, NULL for authorless content, nulled
///   (not deleted) when the account goes; the history reads it and keeps deleted targets.</item>
///   <item><b>Zombie closure at the source</b>: account deletion closes the reports on
///   what it destroys, silently, and leaves reports on surviving content open.</item>
///   <item><b>Account-status table</b> (on both entry points) and Reinstate; the report-driven
///   action tells the member reporter (81), keeps its decrement past the stamp bump, and resolves a
///   report about an already-banned account against the standing ban (review fixes). A moderator
///   circuit that already tracks the target decides on, and writes back, the row as it is now, not as
///   it loaded it (WU-PrivateMessageEmail review fixes, 2026-10-13).</item>
///   <item><b>Read gates</b> (owner ruling): every moderator-only read refuses a signed-in non-moderator (403 type)
///   and an anonymous caller (401 type) on the service itself — the tier that catches a circuit-path
///   regression.</item>
/// </list>
/// FK parents: users via <see cref="IntegrationTestBase.SeedUserAsync"/>, stories via
/// <see cref="IntegrationTestBase.SeedStoryAsync"/>, recommendations via
/// <see cref="IntegrationTestBase.SeedRecommendationAsync"/>, blog posts via
/// <see cref="IntegrationTestBase.SeedProfileBlogPostAsync"/>; comments and messages
/// (conversation + participants + message) inline; <c>report_reasons</c>/<c>report_statuses</c> are
/// Respawn-ignored seeds. Multi-report tests seed distinct reporters — the partial unique index allows
/// one open report per reporter per target.
/// Tier: <b>Integration</b> (real Testcontainers Postgres via <see cref="PostgresFixture"/>).
/// </summary>
[Collection("Postgres")]
public class ModerationIntegrityTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _modId;
    private short _reasonId;
    private readonly List<IServiceScope> _scopes = [];

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _modId = await SeedUserAsync("Mod");
        using IServiceScope scope = Factory.Services.CreateScope();
        _reasonId = await Db(scope).ReportReasons.OrderBy(r => r.ReportReasonId).Select(r => r.ReportReasonId).FirstAsync();
    }

    public override async Task DisposeAsync()
    {
        foreach (IServiceScope scope in _scopes) scope.Dispose();
        await base.DisposeAsync();
    }

    // ── Sibling closing on removal (owner ruling) ────────────────────────────────

    [Fact]
    public async Task Removal_ClosesEverySiblingOnTheTarget_CounterToZero_EveryReporterHearsIt()
    {
        int authorId = await SeedUserAsync("Author");
        int storyId = await SeedStoryAsync(authorId);
        (int r1, int r2, int r3) = (await SeedUserAsync("R1"), await SeedUserAsync("R2"), await SeedUserAsync("R3"));
        long primary = await SubmitAsAsync(r1, ReportedEntityType.Story, storyId);
        long sibling2 = await SubmitAsAsync(r2, ReportedEntityType.Story, storyId);
        long sibling3 = await SubmitAsAsync(r3, ReportedEntityType.Story, storyId);
        (await StoryCounterAsync(storyId)).Should().Be(3);

        // A sibling claimed by another moderator still closes (a claim is triage bookkeeping, not a lock).
        int otherModId = await SeedUserAsync("OtherMod");
        SetActiveUser(FakeActiveUserContext.Moderator(otherModId));
        await Mod().ClaimReportAsync(sibling3);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ResolveWithRemovalAsync(primary, "Rule 3: spam.");

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(scope);
        List<Report> rows = await db.Reports.Where(r => r.ReportedEntityId == storyId
                && r.ReportedEntityType == ReportedEntityType.Story).OrderBy(r => r.ReportId).ToListAsync();
        rows.Should().HaveCount(3, "nothing is deleted from the ledger");
        rows.Should().OnlyContain(r => r.ReportStatusId == ReportStatusEnum.ResolvedActionTaken,
            "action WAS taken on their target — 'no action' would be false");
        rows.Should().OnlyContain(r => r.ModeratorUserId == _modId);
        Report primaryRow = rows.Single(r => r.ReportId == primary);
        rows.Where(r => r.ReportId != primary).Should().OnlyContain(r =>
            r.DateResolved == primaryRow.DateResolved
            && r.ActionTaken == $"Closed with report #{primary}: Rule 3: spam.",
            "a sibling records the same timestamp and names the report that closed it");
        (await StoryCounterAsync(storyId)).Should().Be(0,
            "the count means 'unanswered questions against this target' — a removal answers all of them");

        foreach ((int reporter, long reportId) in new[] { (r1, primary), (r2, sibling2), (r3, sibling3) })
            (await db.Notifications.CountAsync(n => n.RecipientUserId == reporter
                    && n.NotificationTypeId == NotificationTypeEnum.ReportResolved
                    && n.RelatedEntityId == reportId))
                .Should().Be(1, $"reporter {reporter} learns the outcome of their own report #{reportId} (spec §5.21)");
        (await db.Notifications.AnyAsync(n => n.RecipientUserId == authorId
            && n.NotificationTypeId == NotificationTypeEnum.ContentRemoved)).Should().BeTrue();
    }

    [Fact]
    public async Task Removal_WithTheLongestReason_CutsTheSiblingsNote_NeverThroughACharacter()
    {
        int storyId = await SeedStoryAsync(await SeedUserAsync("Author"));
        long primary = await SubmitAsAsync(await SeedUserAsync("R1"), ReportedEntityType.Story, storyId);
        long sibling = await SubmitAsAsync(await SeedUserAsync("R2"), ReportedEntityType.Story, storyId);

        // Two UTF-16 units each, placed so that the note's cut falls between the two of one.
        string prefix = $"Closed with report #{primary}: ";
        string lead = prefix.Length % 2 == 0 ? "a" : "";
        string reason = lead + string.Concat(Enumerable.Repeat("\U0001F600", (ModerationConstants.MaxReasonLength - lead.Length) / 2));
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));

        await Mod().ResolveWithRemovalAsync(primary, reason);

        using IServiceScope scope = Factory.Services.CreateScope();
        string note = (await Db(scope).Reports.SingleAsync(r => r.ReportId == sibling)).ActionTaken!;
        note.Should().HaveLength(ModerationConstants.MaxReasonLength - 1);
        (prefix + reason).Should().StartWith(note);
    }

    [Fact]
    public async Task HardDelete_ClosesTheSiblings_AndTheReportRowsOutliveTheTarget_EveryReporterHearsIt()
    {
        // The owner's test list asks for "the same shape with hardDelete: true" — three reporters, all
        // three closed, three reporters notified. The counter is vacuous here: it dies with the row.
        int storyId = await SeedStoryAsync(await SeedUserAsync("Author"));
        (int r1, int r2, int r3) = (await SeedUserAsync("R1"), await SeedUserAsync("R2"), await SeedUserAsync("R3"));
        long primary = await SubmitAsAsync(r1, ReportedEntityType.Story, storyId);
        long sibling2 = await SubmitAsAsync(r2, ReportedEntityType.Story, storyId);
        long sibling3 = await SubmitAsAsync(r3, ReportedEntityType.Story, storyId);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ResolveWithRemovalAsync(primary, "Illegal content.", hardDelete: true);

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(scope);
        (await db.Stories.AnyAsync(s => s.StoryId == storyId)).Should().BeFalse();
        List<Report> rows = await db.Reports.Where(r => r.ReportedEntityType == ReportedEntityType.Story
            && r.ReportedEntityId == storyId).ToListAsync();
        rows.Should().HaveCount(3).And.OnlyContain(r => r.ReportStatusId == ReportStatusEnum.ResolvedActionTaken,
            "hard delete is where an unclosed sibling would be an unreachable zombie");

        foreach ((int reporter, long reportId) in new[] { (r1, primary), (r2, sibling2), (r3, sibling3) })
            (await db.Notifications.CountAsync(n => n.RecipientUserId == reporter
                    && n.NotificationTypeId == NotificationTypeEnum.ReportResolved
                    && n.RelatedEntityId == reportId))
                .Should().Be(1, $"reporter {reporter} learns the outcome of their own report #{reportId} (spec §5.21)");
    }

    [Fact]
    public async Task HardDelete_ACommitWhoseAcknowledgementIsLost_AnswersSuccess_AndStillNotifies()
    {
        // The commit lands and its reply is lost: a replay would find the report resolved and refuse it,
        // skipping the post-commit work. The check sees that the transaction committed.
        int authorId = await SeedUserAsync("Author");
        int storyId = await SeedStoryAsync(authorId);
        string cover = $"/uploads/stories/{storyId}/cover.png";
        using (IServiceScope seed = Factory.Services.CreateScope())
            await Db(seed).StoryListings.Where(l => l.StoryId == storyId)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.CoverArtRelativeUrl, cover));
        int reporterId = await SeedUserAsync("R1");
        long reportId = await SubmitAsAsync(reporterId, ReportedEntityType.Story, storyId);
        using IServiceScope storageScope = Factory.Services.CreateScope();
        ThrowingDeleteImageStorageService storage = new(storageScope.ServiceProvider.GetRequiredService<IImageStorageService>());

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await ResolveLosingTheFirstCommitAcknowledgementAsync(
            svc => svc.ResolveWithRemovalAsync(reportId, "Illegal content.", hardDelete: true), storage);

        storage.DeleteAttempts.Should().Equal([cover], "the committed attempt's cover delete still runs");
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(scope);
        (await db.Stories.AnyAsync(s => s.StoryId == storyId)).Should().BeFalse();
        (await db.Notifications.AnyAsync(n => n.RecipientUserId == reporterId
            && n.NotificationTypeId == NotificationTypeEnum.ReportResolved && n.RelatedEntityId == reportId))
            .Should().BeTrue("the committed attempt's notifications still run");
        (await db.Notifications.AnyAsync(n => n.RecipientUserId == authorId
            && n.NotificationTypeId == NotificationTypeEnum.ContentRemoved)).Should().BeTrue();
    }

    [Fact]
    public async Task NoActionAndAccountAction_ACommitWhoseAcknowledgementIsLost_AnswerSuccess_AndStillNotify()
    {
        // The other two resolve paths pass their own status and text to the same check.
        int authorId = await SeedUserAsync("Author");
        int storyId = await SeedStoryAsync(authorId);
        (int r1, int r2) = (await SeedUserAsync("R1"), await SeedUserAsync("R2"));
        long noAction = await SubmitAsAsync(r1, ReportedEntityType.Story, storyId);
        long warn = await SubmitAsAsync(r2, ReportedEntityType.Story, storyId);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await ResolveLosingTheFirstCommitAcknowledgementAsync(svc => svc.ResolveNoActionAsync(noAction, null));
        await ResolveLosingTheFirstCommitAcknowledgementAsync(
            svc => svc.ApplyAccountActionAsync(warn, ModeratorActionType.WarnUser, "Warned."));

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(scope);
        (await db.Notifications.AnyAsync(n => n.RecipientUserId == r1
            && n.NotificationTypeId == NotificationTypeEnum.ReportResolvedNoAction && n.RelatedEntityId == noAction))
            .Should().BeTrue();
        (await db.Notifications.AnyAsync(n => n.RecipientUserId == r2
            && n.NotificationTypeId == NotificationTypeEnum.ReportResolved && n.RelatedEntityId == warn))
            .Should().BeTrue();
        (await db.Notifications.AnyAsync(n => n.RecipientUserId == authorId
            && n.NotificationTypeId == NotificationTypeEnum.AccountWarning)).Should().BeTrue();
        (await StoryCounterAsync(storyId)).Should().Be(0, "each resolve decremented once, never replayed");
    }

    [Fact]
    public async Task ResolveNoAction_LeavesTheSiblingsOpen_AndTheCounterAtNMinusOne()
    {
        int storyId = await SeedStoryAsync(await SeedUserAsync("Author"));
        long primary = await SubmitAsAsync(await SeedUserAsync("R1"), ReportedEntityType.Story, storyId);
        await SubmitAsAsync(await SeedUserAsync("R2"), ReportedEntityType.Story, storyId);
        await SubmitAsAsync(await SeedUserAsync("R3"), ReportedEntityType.Story, storyId);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ResolveNoActionAsync(primary, "Within the rules.");

        using IServiceScope scope = Factory.Services.CreateScope();
        (await Db(scope).Reports.CountAsync(r => r.ReportedEntityId == storyId
                && r.ReportStatusId == ReportStatusEnum.Open))
            .Should().Be(2, "one moderator's 'no' is a ruling on one complaint");
        (await StoryCounterAsync(storyId)).Should().Be(2);
    }

    [Fact]
    public async Task AccountAction_ClosesNoSibling()
    {
        int storyId = await SeedStoryAsync(await SeedUserAsync("Author"));
        long primary = await SubmitAsAsync(await SeedUserAsync("R1"), ReportedEntityType.Story, storyId);
        await SubmitAsAsync(await SeedUserAsync("R2"), ReportedEntityType.Story, storyId);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ApplyAccountActionAsync(primary, ModeratorActionType.WarnUser, "Warned.");

        using IServiceScope scope = Factory.Services.CreateScope();
        (await Db(scope).Reports.CountAsync(r => r.ReportedEntityId == storyId
            && r.ReportStatusId == ReportStatusEnum.Open)).Should().Be(1,
            "the content stays live, so the other report still asks a live question");
        (await StoryCounterAsync(storyId)).Should().Be(1);
    }

    [Fact]
    public async Task Removal_LeavesAReportOnTheSameNumberedTargetOfAnotherType_Untouched()
    {
        int storyId = await SeedStoryAsync(await SeedUserAsync("Author"));
        long primary = await SubmitAsAsync(await SeedUserAsync("R1"), ReportedEntityType.Story, storyId);
        // "Comment N" where N is the story's id: reports carry no FK, so the row stands on its own.
        long commentNumbered = await SeedReportAsync(ReportedEntityType.Comment, storyId, await SeedUserAsync("R2"));

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ResolveWithRemovalAsync(primary, "Removed.");

        using IServiceScope scope = Factory.Services.CreateScope();
        (await Db(scope).Reports.SingleAsync(r => r.ReportId == commentNumbered)).ReportStatusId
            .Should().Be(ReportStatusEnum.Open, "closure is keyed on the (type, id) PAIR — story 5 is not comment 5");
    }

    [Fact]
    public async Task Removal_OfAMessage_ClosesItsSiblings_WithNoCounter()
    {
        int senderId = await SeedUserAsync("Sender");
        int recipientId = await SeedUserAsync("Recipient");
        long messageId = await SeedMessageAsync(senderId, recipientId);
        long primary = await SubmitAsAsync(recipientId, ReportedEntityType.Message, messageId);
        // Only a participant may report a message (WU-TrackerFixes), so the sibling
        // is the conversation's other participant rather than an outsider.
        long sibling = await SubmitAsAsync(senderId, ReportedEntityType.Message, messageId);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ResolveWithRemovalAsync(primary, "Harassment.");

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(scope);
        (await db.PrivateMessages.AnyAsync(m => m.MessageId == messageId)).Should().BeFalse(
            "a message has no takedown columns — removal hard-deletes it");
        (await db.Reports.SingleAsync(r => r.ReportId == sibling)).ReportStatusId
            .Should().Be(ReportStatusEnum.ResolvedActionTaken, "Message keeps the sibling half of the sibling-report ruling");
    }

    // ── A standing takedown answers the report ───────────────────────────────────

    [Fact]
    public async Task Removal_OfContentTakenDownAlready_KeepsThatTakedown_AndTellsOnlyTheReporters()
    {
        int authorId = await SeedUserAsync("Author");
        int storyId = await SeedStoryAsync(authorId);
        long first = await SubmitAsAsync(await SeedUserAsync("R1"), ReportedEntityType.Story, storyId);
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ResolveWithRemovalAsync(first, "Rule 3: spam.");
        Story takenDown = await LoadStoryAsync(storyId);

        // Reported by members who still had the page open.
        (int r2, int r3) = (await SeedUserAsync("R2"), await SeedUserAsync("R3"));
        long second = await SubmitAsAsync(r2, ReportedEntityType.Story, storyId);
        long sibling = await SubmitAsAsync(r3, ReportedEntityType.Story, storyId);
        int otherModId = await SeedUserAsync("OtherMod");
        SetActiveUser(FakeActiveUserContext.Moderator(otherModId));
        await Mod().ResolveWithRemovalAsync(second, "Rule 5: theft.");

        Story story = await LoadStoryAsync(storyId);
        (story.IsTakenDown, story.TakedownReason, story.TakedownDate).Should().Be((true, "Rule 3: spam.", takenDown.TakedownDate));
        story.ActiveReportCount.Should().Be(0);
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(scope);
        (await db.Reports.Where(r => r.ReportId == second || r.ReportId == sibling).OrderBy(r => r.ReportId)
                .Select(r => new { r.ReportStatusId, r.ModeratorUserId, r.ActionTaken }).ToListAsync())
            .Should().Equal(
                new { ReportStatusId = ReportStatusEnum.ResolvedActionTaken, ModeratorUserId = (int?)otherModId, ActionTaken = (string?)"Rule 5: theft." },
                new { ReportStatusId = ReportStatusEnum.ResolvedActionTaken, ModeratorUserId = (int?)otherModId, ActionTaken = (string?)$"Closed with report #{second}: Rule 5: theft." });
        foreach ((int reporter, long reportId) in new[] { (r2, second), (r3, sibling) })
            (await db.Notifications.CountAsync(n => n.RecipientUserId == reporter
                    && n.NotificationTypeId == NotificationTypeEnum.ReportResolved && n.RelatedEntityId == reportId))
                .Should().Be(1, "reporters always learn the outcome (spec §5.21)");
        (await db.Notifications.CountAsync(n => n.RecipientUserId == authorId
            && n.NotificationTypeId == NotificationTypeEnum.ContentRemoved)).Should().Be(1, "their story was removed once");
    }

    [Fact]
    public async Task Removal_OfContentAnotherModeratorTakesDownMeanwhile_KeepsThatTakedown()
    {
        int authorId = await SeedUserAsync("Author");
        int storyId = await SeedStoryAsync(authorId);
        long report = await SubmitAsAsync(await SeedUserAsync("R1"), ReportedEntityType.Story, storyId);
        InterleavingCommandInterceptor otherModHides = new(ConnectionString, "UPDATE stories",
            $"UPDATE stories SET is_taken_down = true, takedown_reason = 'Rule 3: spam.', takedown_date = now() WHERE story_id = {storyId}");

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerModerationWriteService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerModerationWriteService>(scope, ConnectionString, otherModHides);
        await using (writeDb)
            await svc.ResolveWithRemovalAsync(report, "Rule 5: theft.");

        otherModHides.Fired.Should().BeTrue();
        (await LoadStoryAsync(storyId)).TakedownReason.Should().Be("Rule 3: spam.");
        ApplicationDbContext db = Db(scope);
        (await db.Reports.SingleAsync(r => r.ReportId == report)).ReportStatusId.Should().Be(ReportStatusEnum.ResolvedActionTaken);
        (await db.Notifications.AnyAsync(n => n.RecipientUserId == authorId
            && n.NotificationTypeId == NotificationTypeEnum.ContentRemoved)).Should().BeFalse("the other moderator's removal tells them");
    }

    // ── Status guards ────────────────────────────────────────────────────────────

    [Fact]
    public async Task ResolvingAnAlreadyResolvedReport_IsRefusedOnEveryPath_AndTheCounterHolds()
    {
        int storyId = await SeedStoryAsync(await SeedUserAsync("Author"));
        long report = await SubmitAsAsync(await SeedUserAsync("R1"), ReportedEntityType.Story, storyId);
        await SubmitAsAsync(await SeedUserAsync("R2"), ReportedEntityType.Story, storyId); // keeps the counter at 1 after
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ResolveNoActionAsync(report, "Fine.");
        (await StoryCounterAsync(storyId)).Should().Be(1);

        Func<Task>[] again =
        [
            () => Mod().ResolveNoActionAsync(report, "Again."),
            () => Mod().ResolveWithRemovalAsync(report, "Again."),
            () => Mod().ApplyAccountActionAsync(report, ModeratorActionType.WarnUser, "Again."),
        ];
        foreach (Func<Task> act in again)
            await act.Should().ThrowAsync<ModerationValidationException>().WithMessage("*already been resolved*");

        (await StoryCounterAsync(storyId)).Should().Be(1,
            "a second resolution used to decrement again — the counter the triage sort orders on went negative");
    }

    [Fact]
    public async Task ResolvingAnUnknownReport_IsKeyNotFound_OnEveryPath()
    {
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await FluentActions.Invoking(() => Mod().ResolveNoActionAsync(999_999, null)).Should().ThrowAsync<KeyNotFoundException>();
        await FluentActions.Invoking(() => Mod().ResolveWithRemovalAsync(999_999, "x")).Should().ThrowAsync<KeyNotFoundException>();
        await FluentActions.Invoking(() => Mod().ApplyAccountActionAsync(999_999, ModeratorActionType.WarnUser, "x"))
            .Should().ThrowAsync<KeyNotFoundException>();
    }

    [Fact]
    public async Task TwoRacingResolutions_ExactlyOneWins_AndTheCounterMovesOnce()
    {
        int storyId = await SeedStoryAsync(await SeedUserAsync("Author"));
        long report = await SubmitAsAsync(await SeedUserAsync("R1"), ReportedEntityType.Story, storyId);
        await SubmitAsAsync(await SeedUserAsync("R2"), ReportedEntityType.Story, storyId);
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));

        // Lock-serialized contention: the loser blocks on FOR UPDATE, then reads the committed status
        // (testing.md: the Task.WhenAll shape is right where a lock serializes and "one wins" is the claim).
        Task a = Mod().ResolveNoActionAsync(report, "A");
        Task b = Mod().ResolveNoActionAsync(report, "B");
        Task all = Task.WhenAll(a, b);
        try { await all; } catch { /* inspected below */ }

        new[] { a, b }.Count(t => t.IsCompletedSuccessfully).Should().Be(1);
        new[] { a, b }.Single(t => t.IsFaulted).Exception!.InnerException.Should().BeOfType<ModerationValidationException>();
        (await StoryCounterAsync(storyId)).Should().Be(1);
    }

    [Fact]
    public async Task RemovalOfAUserReport_IsRefused_AndTheReportStaysOpen()
    {
        int target = await SeedUserAsync("ReportedUser");
        long report = await SubmitAsAsync(await SeedUserAsync("R1"), ReportedEntityType.User, target);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await FluentActions.Invoking(() => Mod().ResolveWithRemovalAsync(report, "x"))
            .Should().ThrowAsync<ModerationValidationException>().WithMessage("*account action*");

        using IServiceScope scope = Factory.Services.CreateScope();
        (await Db(scope).Reports.SingleAsync(r => r.ReportId == report)).ReportStatusId.Should().Be(ReportStatusEnum.Open);
    }

    // ── Submission dedup and order ───────────────────────────────────────────────

    [Fact]
    public async Task ADuplicateOpenReport_IsRefused_AndCountedOnce()
    {
        int storyId = await SeedStoryAsync(await SeedUserAsync("Author"));
        int reporter = await SeedUserAsync("R1");
        await SubmitAsAsync(reporter, ReportedEntityType.Story, storyId);

        await FluentActions.Invoking(() => SubmitAsAsync(reporter, ReportedEntityType.Story, storyId))
            .Should().ThrowAsync<ModerationValidationException>().WithMessage("*already reported this*");

        using IServiceScope scope = Factory.Services.CreateScope();
        (await Db(scope).Reports.CountAsync(r => r.ReportedEntityId == storyId)).Should().Be(1);
        (await StoryCounterAsync(storyId)).Should().Be(1, "one account no longer adds +N to the triage sort");
    }

    [Fact]
    public async Task AReporterMayReportAgain_OnceTheirReportIsResolved()
    {
        int storyId = await SeedStoryAsync(await SeedUserAsync("Author"));
        int reporter = await SeedUserAsync("R1");
        long first = await SubmitAsAsync(reporter, ReportedEntityType.Story, storyId);
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ResolveNoActionAsync(first, "Fine.");

        long second = await SubmitAsAsync(reporter, ReportedEntityType.Story, storyId);

        second.Should().NotBe(first);
        (await StoryCounterAsync(storyId)).Should().Be(1);
    }

    [Fact]
    public async Task AnonymousReports_AreNotDeduped()
    {
        int storyId = await SeedStoryAsync(await SeedUserAsync("Author"));
        SetActiveUser(FakeActiveUserContext.Anonymous());
        await Submission().SubmitReportAsync(new SubmitReportRequest(ReportedEntityType.Story, storyId, _reasonId, null));
        await Submission().SubmitReportAsync(new SubmitReportRequest(ReportedEntityType.Story, storyId, _reasonId, null));

        using IServiceScope scope = Factory.Services.CreateScope();
        (await Db(scope).Reports.CountAsync(r => r.ReportedEntityId == storyId && r.ReporterUserId == null))
            .Should().Be(2, "a NULL reporter is distinct in the partial unique index");
        (await StoryCounterAsync(storyId)).Should().Be(2);
    }

    [Fact]
    public async Task ADuplicateLandingBetweenTheCheckAndTheInsert_IsRefusedByTheIndex_WithTheSameMessage()
    {
        int storyId = await SeedStoryAsync(await SeedUserAsync("Author"));
        int reporter = await SeedUserAsync("R1");
        SetActiveUser(reporter);

        // The competing open report by the same reporter lands just before our INSERT — after the
        // service's AnyAsync check — so only the partial unique index can refuse it.
        InterleavingCommandInterceptor interceptor = new(ConnectionString, "INSERT INTO reports",
            interleavedSql: $"""
                INSERT INTO reports (reporter_user_id, reported_entity_type, reported_entity_id,
                                     report_reason_id, report_status_id, date_reported)
                VALUES ({reporter}, {(short)ReportedEntityType.Story}, {storyId}, {_reasonId}, 0, now());
                """,
            interceptReaders: true);
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerModerationWriteService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerModerationWriteService>(scope, ConnectionString, interceptor);
        await using (writeDb)
        {
            await FluentActions.Invoking(() => svc.SubmitReportAsync(
                    new SubmitReportRequest(ReportedEntityType.Story, storyId, _reasonId, null)))
                .Should().ThrowAsync<ModerationValidationException>().WithMessage("*already reported this*",
                    "the race is answered like the common case — never a raw 500");
        }
        interceptor.Fired.Should().BeTrue();

        using IServiceScope verify = Factory.Services.CreateScope();
        (await Db(verify).Reports.CountAsync(r => r.ReportedEntityId == storyId)).Should().Be(1);
        (await StoryCounterAsync(storyId)).Should().Be(0,
            "the counter moves only after the row commits — the refused insert never bumped it");
    }

    [Fact]
    public async Task TheUniqueIndex_RefusesTwoOpenReportsByOneReporterOnOneTarget()
    {
        int storyId = await SeedStoryAsync();
        int reporter = await SeedUserAsync("R1");
        await SeedReportAsync(ReportedEntityType.Story, storyId, reporter);

        Func<Task> second = () => SeedReportAsync(ReportedEntityType.Story, storyId, reporter);
        (await second.Should().ThrowAsync<DbUpdateException>())
            .Which.InnerException.Should().BeOfType<PostgresException>()
            .Which.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
    }

    // ── ReportedUserId (owner ruling) ────────────────────────────────────────────

    [Fact]
    public async Task ReportedUserId_ResolvesTheAnswerableAccount_ForEveryTargetType()
    {
        int author = await SeedUserAsync("Author");
        int profileOwner = await SeedUserAsync("ProfileOwner");
        int commenter = await SeedUserAsync("Commenter");
        int recommender = await SeedUserAsync("Recommender");
        int sender = await SeedUserAsync("Sender");
        int reporter = await SeedUserAsync("Reporter");
        int storyId = await SeedStoryAsync(author);
        long commentId = await SeedProfileCommentAsync(profileOwner, commenter);
        int blogPostId = await SeedProfileBlogPostAsync(author);
        int recId = await SeedRecommendationAsync(recommenderId: recommender, storyId: storyId);
        long messageId = await SeedMessageAsync(sender, reporter);

        var expectations = new (ReportedEntityType Type, long Id, int Expected)[]
        {
            (ReportedEntityType.Story, storyId, author),
            (ReportedEntityType.Comment, commentId, commenter),
            (ReportedEntityType.BlogPost, blogPostId, author),
            (ReportedEntityType.Recommendation, recId, recommender),
            (ReportedEntityType.Message, messageId, sender),
            (ReportedEntityType.User, profileOwner, profileOwner),
        };
        foreach ((ReportedEntityType type, long id, _) in expectations)
            await SubmitAsAsync(reporter, type, id);

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(scope);
        foreach ((ReportedEntityType type, long id, int expected) in expectations)
            (await db.Reports.SingleAsync(r => r.ReportedEntityType == type && r.ReportedEntityId == id))
                .ReportedUserId.Should().Be(expected, $"the answerable account for a {type} report");
    }

    [Fact]
    public async Task AuthorlessContent_StaysReportable_WithANullReportedUser()
    {
        int storyId = await SeedStoryAsync(authorId: null);

        long report = await SubmitAsAsync(await SeedUserAsync("R1"), ReportedEntityType.Story, storyId);

        using IServiceScope scope = Factory.Services.CreateScope();
        (await Db(scope).Reports.SingleAsync(r => r.ReportId == report)).ReportedUserId.Should().BeNull(
            "submission uses the nullable resolver form and never throws on NULL");
    }

    [Fact]
    public async Task DeletingTheAnswerableAccount_NullsReportedUser_AndKeepsTheRow()
    {
        int author = await SeedUserAsync("Author");
        int storyId = await SeedStoryAsync(author);
        long report = await SubmitAsAsync(await SeedUserAsync("R1"), ReportedEntityType.Story, storyId);

        await DeleteUserAsync(author);

        using IServiceScope scope = Factory.Services.CreateScope();
        Report row = await Db(scope).Reports.SingleAsync(r => r.ReportId == report);
        row.ReportedUserId.Should().BeNull("ON DELETE SET NULL — reports outlive the accounts they name");
        row.ReportStatusId.Should().Be(ReportStatusEnum.Open,
            "the story survives its author's deletion (SET NULL), so its report is still a live question");
    }

    [Fact]
    public async Task History_ReadsReportedUserId_AndKeepsRowsWhoseTargetIsGone()
    {
        int author = await SeedUserAsync("Author");
        int keptStory = await SeedStoryAsync(author);
        int removedStory = await SeedStoryAsync(author);
        await SubmitAsAsync(await SeedUserAsync("R1"), ReportedEntityType.Story, keptStory);
        long goneReport = await SubmitAsAsync(await SeedUserAsync("R2"), ReportedEntityType.Story, removedStory);
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ResolveWithRemovalAsync(goneReport, "Illegal.", hardDelete: true);

        UserModerationHistoryDto history = (await Mod().GetUserModerationHistoryAsync(author))!;

        history.Reports.Should().HaveCount(2, "content reports are part of the person's history");
        ReportQueueItemDto gone = history.Reports.Single(r => r.ReportId == goneReport);
        gone.TargetLabel.Should().Be("[deleted Story]", "the ledger outlives its target — the row is kept, not dropped");
        gone.TargetUrl.Should().BeNull();
    }

    // ── Zombie closure at the source (account deletion) ──────────────────────────

    [Fact]
    public async Task DeletingAUser_ClosesReportsOnTheAccountAndItsProfileComments_ButNotOnSurvivingContent()
    {
        int doomed = await SeedUserAsync("Doomed");
        int commenter = await SeedUserAsync("Commenter");
        int storyId = await SeedStoryAsync(doomed);
        long profileCommentId = await SeedProfileCommentAsync(doomed, commenter);
        long userReport = await SubmitAsAsync(await SeedUserAsync("R1"), ReportedEntityType.User, doomed);
        long commentReport = await SubmitAsAsync(await SeedUserAsync("R2"), ReportedEntityType.Comment, profileCommentId);
        long storyReport = await SubmitAsAsync(await SeedUserAsync("R3"), ReportedEntityType.Story, storyId);

        await DeleteUserAsync(doomed);

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(scope);
        foreach (long closed in new[] { userReport, commentReport })
        {
            Report row = await db.Reports.SingleAsync(r => r.ReportId == closed);
            row.ReportStatusId.Should().Be(ReportStatusEnum.ResolvedNoAction,
                "no moderation action happened — ResolvedActionTaken would read as a prior sanction");
            row.ModeratorUserId.Should().BeNull();
            row.ActionTaken.Should().StartWith("Closed automatically");
            row.DateResolved.Should().NotBeNull();
        }
        // The comment's author is the commenter, whose account survives and whose history shows this row
        // (ReportedUserId) — so the note names the deleted profile, never "its owner's account".
        Report commentRow = await db.Reports.SingleAsync(r => r.ReportId == commentReport);
        commentRow.ReportedUserId.Should().Be(commenter);
        commentRow.ActionTaken.Should().Contain("on a profile whose account was deleted");
        (await db.Reports.SingleAsync(r => r.ReportId == storyReport)).ReportStatusId
            .Should().Be(ReportStatusEnum.Open, "the story survives (SET NULL), so its report stays actionable");
        (await db.Notifications.AnyAsync(n => n.NotificationTypeId == NotificationTypeEnum.ReportResolvedNoAction
            || n.NotificationTypeId == NotificationTypeEnum.ReportResolved)).Should().BeFalse(
            "closure at the source is silent — 81/82 would claim a moderator review that never happened");
    }

    // ── The account-status transition table and Reinstate ────────────────────────

    [Fact]
    public async Task Suspend_WithoutAFutureEndDate_IsRefused()
    {
        int target = await SeedUserAsync("Target");
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));

        foreach (DateTime? until in new DateTime?[] { null, DateTime.UtcNow.AddMinutes(-1) })
            await FluentActions.Invoking(() => Mod().ApplyAccountActionToUserAsync(
                    target, _reasonId, ModeratorActionType.SuspendUser, "x", until))
                .Should().ThrowAsync<ModerationValidationException>().WithMessage("*suspension end date in the future*");

        (await LoadUserAsync(target)).AccountStatus.Should().Be(AccountStatusEnum.Active,
            "a null-dated suspension used to be written verbatim — the user signed straight back in");
    }

    [Fact]
    public async Task EveryActionButReinstate_IsRefusedOnABannedUser()
    {
        int target = await SeedUserAsync("Target");
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ApplyAccountActionToUserAsync(target, _reasonId, ModeratorActionType.BanUser, "Banned.");

        await FluentActions.Invoking(() => Mod().ApplyAccountActionToUserAsync(
            target, _reasonId, ModeratorActionType.WarnUser, "x")).Should().ThrowAsync<ModerationValidationException>()
            .WithMessage("*lifted only by Reinstate*", "warning a banned user used to silently unban them");
        await FluentActions.Invoking(() => Mod().ApplyAccountActionToUserAsync(
            target, _reasonId, ModeratorActionType.SuspendUser, "x", DateTime.UtcNow.AddDays(3)))
            .Should().ThrowAsync<ModerationValidationException>();
        await FluentActions.Invoking(() => Mod().ApplyAccountActionToUserAsync(
            target, _reasonId, ModeratorActionType.BanUser, "x")).Should().ThrowAsync<ModerationValidationException>()
            .WithMessage("*already banned*");

        (await LoadUserAsync(target)).AccountStatus.Should().Be(AccountStatusEnum.Banned);
    }

    [Fact]
    public async Task Warn_OnALiveSuspension_IsRefused_ButAllowedOnceItHasExpired()
    {
        int target = await SeedUserAsync("Target");
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ApplyAccountActionToUserAsync(target, _reasonId, ModeratorActionType.SuspendUser, "x",
            DateTime.UtcNow.AddDays(3));

        await FluentActions.Invoking(() => Mod().ApplyAccountActionToUserAsync(
                target, _reasonId, ModeratorActionType.WarnUser, "x"))
            .Should().ThrowAsync<ModerationValidationException>().WithMessage("*would lift the suspension*");

        await SetAccountStatusAsync(target, AccountStatusEnum.Suspended, DateTime.UtcNow.AddDays(-1));
        await Mod().ApplyAccountActionToUserAsync(target, _reasonId, ModeratorActionType.WarnUser, "Expired, now warned.");
        User user = await LoadUserAsync(target);
        user.AccountStatus.Should().Be(AccountStatusEnum.Warned);
        user.SuspendedUntilUtc.Should().BeNull("every non-Suspend status clears the date");
    }

    [Fact]
    public async Task Ban_OnASuspendedUser_ClearsTheSuspensionDate()
    {
        int target = await SeedUserAsync("Target");
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ApplyAccountActionToUserAsync(target, _reasonId, ModeratorActionType.SuspendUser, "x",
            DateTime.UtcNow.AddDays(3));
        await Mod().ApplyAccountActionToUserAsync(target, _reasonId, ModeratorActionType.BanUser, "Escalated.");

        User user = await LoadUserAsync(target);
        user.AccountStatus.Should().Be(AccountStatusEnum.Banned);
        user.SuspendedUntilUtc.Should().BeNull("'set only while Suspended' — a stale date used to survive the ban");
    }

    [Fact]
    public async Task Reinstate_ReturnsABannedUserToActive_FilesOneAuditRow_AndTheyCanSignIn()
    {
        int target = await SeedUserAsync("Target");
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ApplyAccountActionToUserAsync(target, _reasonId, ModeratorActionType.BanUser, "Banned.");
        int counterBefore = (await LoadUserAsync(target)).ActiveReportCount;

        await Mod().ReinstateUserAsync(target, "  Appeal upheld.  ");

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(scope);
        User user = await db.Users.SingleAsync(u => u.Id == target);
        user.AccountStatus.Should().Be(AccountStatusEnum.Active);
        user.SuspendedUntilUtc.Should().BeNull();
        user.ActiveReportCount.Should().Be(counterBefore, "the audit row opens and resolves together");

        Report audit = await db.Reports.Where(r => r.ReportedEntityType == ReportedEntityType.User
                && r.ReportedEntityId == target).OrderByDescending(r => r.ReportId).FirstAsync();
        audit.ReportReasonId.Should().Be(1, "the seeded 'Other' reason — the administrative-row precedent");
        audit.ReporterUserId.Should().Be(_modId);
        audit.ModeratorUserId.Should().Be(_modId);
        audit.ReportedUserId.Should().Be(target);
        audit.ReportStatusId.Should().Be(ReportStatusEnum.ResolvedActionTaken);
        audit.ActionTaken.Should().Be("Appeal upheld.");
        audit.Notes.Should().Be("Appeal upheld.");

        SignInManager<User> signIn = scope.ServiceProvider.GetRequiredService<SignInManager<User>>();
        (await signIn.CanSignInAsync(user)).Should().BeTrue("a wrongful ban is reversible in-app");
    }

    [Fact]
    public async Task Reinstate_IsRefusedForAnActiveUser_Self_AnUnknownUser_AndANonModerator()
    {
        int target = await SeedUserAsync("Target");
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));

        await FluentActions.Invoking(() => Mod().ReinstateUserAsync(target, "x"))
            .Should().ThrowAsync<ModerationValidationException>().WithMessage("*already active*");
        await FluentActions.Invoking(() => Mod().ReinstateUserAsync(_modId, "x"))
            .Should().ThrowAsync<ModerationValidationException>().WithMessage("*yourself*");
        await FluentActions.Invoking(() => Mod().ReinstateUserAsync(999_999, "x"))
            .Should().ThrowAsync<KeyNotFoundException>();

        SetActiveUser(target);
        await FluentActions.Invoking(() => Mod().ReinstateUserAsync(_modId, "x", new(AccountStatusEnum.Active, null)))
            .Should().ThrowAsync<UnauthorizedAccessException>();
    }

    // The page may have been open since before another moderator's decision.
    [Theory]
    [InlineData(AccountStatusEnum.Suspended, 3, AccountStatusEnum.Suspended, 30, true)] // lengthened
    [InlineData(AccountStatusEnum.Suspended, 3, AccountStatusEnum.Banned, null, true)]
    [InlineData(AccountStatusEnum.Active, null, AccountStatusEnum.Suspended, 30, true)]
    [InlineData(AccountStatusEnum.Suspended, 3, AccountStatusEnum.Suspended, 3, false)]
    public async Task AnAccountAction_HoldsOnlyForTheStandingThePageShowed(
        AccountStatusEnum shownStatus, int? shownDays, AccountStatusEnum status, int? days, bool refused)
    {
        DateTime today = DateTime.UtcNow.Date;
        AccountStatusDto shown = new(shownStatus, shownDays is int s ? today.AddDays(s) : null);
        int target = await SeedUserAsync("Target");
        long report = await SubmitAsAsync(await SeedUserAsync("R1"), ReportedEntityType.User, target);
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        DateTime? end = days is int d ? today.AddDays(d) : null;
        async Task standAsync()
        {
            using IServiceScope scope = Factory.Services.CreateScope();
            await Db(scope).Users.Where(u => u.Id == target)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.AccountStatus, status).SetProperty(x => x.SuspendedUntilUtc, end));
        }

        foreach (Func<Task> act in new Func<Task>[]
                 {
                     () => Mod().ReinstateUserAsync(target, "x", shown),
                     () => Mod().ApplyAccountActionToUserAsync(target, _reasonId, ModeratorActionType.SuspendUser, "x", shown, today.AddDays(2)),
                     () => Mod().ApplyAccountActionAsync(report, ModeratorActionType.SuspendUser, "x", shown, today.AddDays(2)),
                 })
        {
            await standAsync();
            if (!refused)
            {
                await act();
                continue;
            }

            await act.Should().ThrowAsync<ModerationValidationException>();
            User stored = await LoadUserAsync(target);
            (stored.AccountStatus, stored.SuspendedUntilUtc).Should().Be((status, end));
        }

        using IServiceScope after = Factory.Services.CreateScope();
        (await Db(after).Reports.CountAsync(r => r.ReportStatusId == ReportStatusEnum.ResolvedActionTaken)).Should().Be(refused ? 0 : 3);
    }

    [Fact]
    public async Task ASuspensionThatOnlyRanOutSinceThePageShowedIt_IsNoOtherDecision()
    {
        int target = await SeedUserAsync("Target");
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));

        await Mod().ApplyAccountActionToUserAsync(target, _reasonId, ModeratorActionType.WarnUser, "x",
            new(AccountStatusEnum.Suspended, DateTime.UtcNow.AddMinutes(-1)));

        (await LoadUserAsync(target)).AccountStatus.Should().Be(AccountStatusEnum.Warned);
    }

    [Fact]
    public async Task TheAccountActionPaths_RefuseReinstateUser()
    {
        int target = await SeedUserAsync("Target");
        long report = await SubmitAsAsync(await SeedUserAsync("R1"), ReportedEntityType.User, target);
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));

        await FluentActions.Invoking(() => Mod().ApplyAccountActionAsync(report, ModeratorActionType.ReinstateUser, "x"))
            .Should().ThrowAsync<ModerationValidationException>().WithMessage("*use Reinstate*");
        await FluentActions.Invoking(() => Mod().ApplyAccountActionToUserAsync(
                target, _reasonId, ModeratorActionType.ReinstateUser, "x"))
            .Should().ThrowAsync<ModerationValidationException>().WithMessage("*use Reinstate*");
    }

    // ── A moderator circuit that already tracks the target (WU-PrivateMessageEmail review fixes) ──
    // One scope models the circuit: its write context outlives every call, and an earlier action's
    // tracked User must not come back from identity resolution with the values it was loaded with
    // (layer2-services.md "Set-based writes leave a call's tracked copies stale").

    [Fact]
    public async Task ASuspend_OnACircuitThatTrackedTheTarget_KeepsEveryColumnChangedSince()
    {
        int target = await SeedUserAsync("Target");
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using IServiceScope circuit = Factory.Services.CreateScope();
        IModerationWriteService mod = circuit.ServiceProvider.GetRequiredService<IModerationWriteService>();
        await mod.ApplyAccountActionToUserAsync(target, _reasonId, ModeratorActionType.WarnUser, "First warning.");

        // Elsewhere, after the warning: the member unsubscribes from message email with the one-click
        // POST, and another member reports them. Both are set-based writes from other scopes.
        string token = Factory.Services.GetRequiredService<MessagingUnsubscribeTokenService>().CreateToken(target);
        using HttpClient client = Factory.CreateClient();
        (await client.PostAsync(MessagingUnsubscribeTokenService.PathFor(token), null))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        await SubmitAsAsync(await SeedUserAsync("R1"), ReportedEntityType.User, target);
        (await LoadUserAsync(target)).ActiveReportCount.Should().Be(1);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await mod.ApplyAccountActionToUserAsync(target, _reasonId, ModeratorActionType.SuspendUser, "Escalated.",
            DateTime.UtcNow.AddDays(3));

        User user = await LoadUserAsync(target);
        user.AccountStatus.Should().Be(AccountStatusEnum.Suspended);
        user.EmailOnNewMessage.Should().BeFalse(
            "a stamp bump that wrote every column of a stale copy undid the unsubscribe");
        user.ActiveReportCount.Should().Be(1, "the same stale copy put the counter back to its old value");
    }

    [Fact]
    public async Task AnAutoApproveChange_OnACircuitThatTrackedTheTarget_SeesAnotherModeratorsChange()
    {
        int target = await SeedUserAsync("Target");
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using IServiceScope circuit = Factory.Services.CreateScope();
        IModerationWriteService mod = circuit.ServiceProvider.GetRequiredService<IModerationWriteService>();
        await mod.SetCanAutoApproveAsync(target, canAutoApprove: false, _reasonId, "Revoked.");

        SetActiveUser(FakeActiveUserContext.Moderator(await SeedUserAsync("OtherMod")));
        await Mod().SetCanAutoApproveAsync(target, canAutoApprove: true, _reasonId, "Restored on appeal.");

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await mod.SetCanAutoApproveAsync(target, canAutoApprove: false, _reasonId, "Revoked again.");

        (await LoadUserAsync(target)).CanAutoApprove.Should().BeFalse(
            "the circuit's copy still read false, so the revoke was skipped as 'unchanged'");
        using IServiceScope scope = Factory.Services.CreateScope();
        (await Db(scope).Reports.CountAsync(r => r.ReportedEntityType == ReportedEntityType.User
                && r.ReportedEntityId == target))
            .Should().Be(3, "each of the three changes files its audit row");
    }

    [Fact]
    public async Task Reinstate_OnACircuitThatTrackedTheTarget_SeesTheCurrentStatus()
    {
        int target = await SeedUserAsync("Target");
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        using IServiceScope circuit = Factory.Services.CreateScope();
        IModerationWriteService mod = circuit.ServiceProvider.GetRequiredService<IModerationWriteService>();
        await mod.ApplyAccountActionToUserAsync(target, _reasonId, ModeratorActionType.BanUser, "Banned.");

        SetActiveUser(FakeActiveUserContext.Moderator(await SeedUserAsync("OtherMod")));
        await Mod().ReinstateUserAsync(target, "Appeal upheld.");

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await FluentActions.Invoking(() => mod.ReinstateUserAsync(target, "Appeal upheld."))
            .Should().ThrowAsync<ModerationValidationException>().WithMessage("*already active*",
                "the circuit's copy still read Banned, so a second reinstatement went through");
    }

    [Fact]
    public async Task AReportDrivenAccountAction_TellsTheMemberReporterTheOutcome()
    {
        int author = await SeedUserAsync("Author");
        int reporter = await SeedUserAsync("R1");
        long report = await SubmitAsAsync(reporter, ReportedEntityType.Story, await SeedStoryAsync(author));

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ApplyAccountActionAsync(report, ModeratorActionType.WarnUser, "Warned.");

        using IServiceScope scope = Factory.Services.CreateScope();
        Notification resolved = await Db(scope).Notifications.SingleAsync(n => n.RecipientUserId == reporter
            && n.NotificationTypeId == NotificationTypeEnum.ReportResolved);
        resolved.RelatedEntityId.Should().Be(report, "spec §5.21: reporters always learn the outcome");
        resolved.SourceUserId.Should().BeNull("the moderator is never named");
    }

    [Theory]
    [InlineData(ModeratorActionType.SuspendUser)]
    [InlineData(ModeratorActionType.BanUser)]
    public async Task AReportDrivenEjection_OfAReportedUser_KeepsTheDecrement_PastTheStampBump(ModeratorActionType action)
    {
        // Identity's base store writes the whole row back as it was loaded, so a decrement of the user's
        // own ActiveReportCount made before it was lost.
        int target = await SeedUserAsync("Target");
        long report = await SubmitAsAsync(await SeedUserAsync("R1"), ReportedEntityType.User, target);
        await SubmitAsAsync(await SeedUserAsync("R2"), ReportedEntityType.User, target);
        User before = await LoadUserAsync(target);
        before.ActiveReportCount.Should().Be(2);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ApplyAccountActionAsync(report, action, "Ejected.",
            action == ModeratorActionType.SuspendUser ? DateTime.UtcNow.AddDays(7) : null);

        User after = await LoadUserAsync(target);
        after.SecurityStamp.Should().NotBe(before.SecurityStamp, "Suspend/Ban end live sessions (WU38a)");
        after.ActiveReportCount.Should().Be(1,
            "the resolved report leaves the count; the other report still asks a live question");
    }

    [Fact]
    public async Task AReportDrivenActionTheTableRefuses_LeavesTheReportOpen_AndChangesNothing()
    {
        // The transition table runs inside the report-driven path's transaction, after the lock — a
        // refusal there must roll back cleanly: report Open, counter and status untouched.
        int target = await SeedUserAsync("Target");
        long report = await SubmitAsAsync(await SeedUserAsync("R1"), ReportedEntityType.User, target);
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));

        foreach (DateTime? until in new DateTime?[] { null, DateTime.UtcNow.AddMinutes(-1) })
            await FluentActions.Invoking(() => Mod().ApplyAccountActionAsync(
                    report, ModeratorActionType.SuspendUser, "x", until))
                .Should().ThrowAsync<ModerationValidationException>().WithMessage("*suspension end date in the future*");
        await AssertUntouchedAsync(AccountStatusEnum.Active);

        await Mod().ApplyAccountActionToUserAsync(target, _reasonId, ModeratorActionType.BanUser, "Banned.");
        await FluentActions.Invoking(() => Mod().ApplyAccountActionAsync(report, ModeratorActionType.WarnUser, "x"))
            .Should().ThrowAsync<ModerationValidationException>().WithMessage("*lifted only by Reinstate*");
        await FluentActions.Invoking(() => Mod().ApplyAccountActionAsync(
                report, ModeratorActionType.SuspendUser, "x", DateTime.UtcNow.AddDays(3)))
            .Should().ThrowAsync<ModerationValidationException>().WithMessage("*lifted only by Reinstate*");
        await AssertUntouchedAsync(AccountStatusEnum.Banned);

        async Task AssertUntouchedAsync(AccountStatusEnum status)
        {
            using IServiceScope scope = Factory.Services.CreateScope();
            (await Db(scope).Reports.SingleAsync(r => r.ReportId == report)).ReportStatusId
                .Should().Be(ReportStatusEnum.Open);
            User user = await LoadUserAsync(target);
            user.ActiveReportCount.Should().Be(1);
            user.AccountStatus.Should().Be(status);
        }
    }

    [Fact]
    public async Task AReportDrivenBan_OnABannedAccount_ResolvesTheReportAgainstTheStandingBan()
    {
        // Derived (refined by the review fixes). Without this, a banned
        // account's other reports could close only as "no action" — Warn/Suspend are refused on Banned,
        // a User report cannot be removed, and account actions close no siblings (owner ruling).
        int target = await SeedUserAsync("Target");
        int reporter = await SeedUserAsync("R1");
        long report = await SubmitAsAsync(reporter, ReportedEntityType.User, target);
        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ApplyAccountActionToUserAsync(target, _reasonId, ModeratorActionType.BanUser, "Banned.");
        string stampAfterTheBan = (await LoadUserAsync(target)).SecurityStamp!;

        await Mod().ApplyAccountActionAsync(report, ModeratorActionType.BanUser, "Covered by the standing ban.");

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(scope);
        Report row = await db.Reports.SingleAsync(r => r.ReportId == report);
        row.ReportStatusId.Should().Be(ReportStatusEnum.ResolvedActionTaken, "the account IS banned — 'no action' would be false");
        row.ActionTaken.Should().Be("Covered by the standing ban.");
        User user = await LoadUserAsync(target);
        user.AccountStatus.Should().Be(AccountStatusEnum.Banned);
        user.ActiveReportCount.Should().Be(0);
        user.SecurityStamp.Should().Be(stampAfterTheBan, "the ban's sessions were ended when it was imposed");
        (await db.Notifications.CountAsync(n => n.RecipientUserId == target
            && n.NotificationTypeId == NotificationTypeEnum.AccountBanned)).Should().Be(1,
            "no second 74 — the reason the moderator-initiated path refuses a second ban");
        (await db.Notifications.CountAsync(n => n.RecipientUserId == reporter
            && n.NotificationTypeId == NotificationTypeEnum.ReportResolved && n.RelatedEntityId == report))
            .Should().Be(1, "spec §5.21: reporters always learn the outcome");
    }

    [Fact]
    public async Task ARemoval_NeverSendsTheActingModeratorAReceiptForTheirOwnSiblingReport()
    {
        // The moderator filed a sibling through the ordinary Report button; a member's report is the primary.
        int storyId = await SeedStoryAsync(await SeedUserAsync("Author"));
        int member = await SeedUserAsync("R1");
        long primary = await SubmitAsAsync(member, ReportedEntityType.Story, storyId);
        long modSibling = await SubmitAsAsync(_modId, ReportedEntityType.Story, storyId);

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ResolveWithRemovalAsync(primary, "Removed.");

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(scope);
        (await db.Reports.SingleAsync(r => r.ReportId == modSibling)).ReportStatusId
            .Should().Be(ReportStatusEnum.ResolvedActionTaken, "the moderator's own sibling still closes");
        (await db.Notifications.AnyAsync(n => n.RecipientUserId == _modId
            && n.NotificationTypeId == NotificationTypeEnum.ReportResolved)).Should().BeFalse(
            "a receipt for their own act (the owner-ruled guardrail's general rule)");
        (await db.Notifications.AnyAsync(n => n.RecipientUserId == member
            && n.NotificationTypeId == NotificationTypeEnum.ReportResolved && n.RelatedEntityId == primary))
            .Should().BeTrue();
    }

    [Fact]
    public async Task AReportDrivenAccountAction_OnAReportTheModeratorFiled_SendsThemNoReceipt()
    {
        int author = await SeedUserAsync("Author");
        long report = await SubmitAsAsync(_modId, ReportedEntityType.Story, await SeedStoryAsync(author));

        SetActiveUser(FakeActiveUserContext.Moderator(_modId));
        await Mod().ApplyAccountActionAsync(report, ModeratorActionType.WarnUser, "Warned.");

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(scope);
        (await db.Notifications.AnyAsync(n => n.RecipientUserId == _modId
            && n.NotificationTypeId == NotificationTypeEnum.ReportResolved)).Should().BeFalse(
            "the moderator filed and resolved it — a receipt would mail them their own act");
        (await db.Notifications.AnyAsync(n => n.RecipientUserId == author
            && n.NotificationTypeId == NotificationTypeEnum.AccountWarning)).Should().BeTrue("the action itself lands");
    }

    // ── Moderator-only reads gate in the service (owner ruling) ──────────────────

    [Fact]
    public async Task EveryModeratorOnlyRead_RefusesASignedInNonModerator()
    {
        int plainUser = await SeedUserAsync("Plain");
        SetActiveUser(plainUser);
        using IServiceScope scope = Factory.Services.CreateScope();
        IModerationReadService moderation = scope.ServiceProvider.GetRequiredService<IModerationReadService>();
        IExternalVerificationReadService verification = scope.ServiceProvider.GetRequiredService<IExternalVerificationReadService>();
        ISiteDailyStatReadService stats = scope.ServiceProvider.GetRequiredService<ISiteDailyStatReadService>();
        ISpotlightSlotAllocator allocator = scope.ServiceProvider.GetRequiredService<ISpotlightSlotAllocator>();

        Func<Task>[] reads =
        [
            () => moderation.GetReportQueueAsync(),
            () => moderation.GetPendingSubmissionsAsync(),
            () => moderation.GetUserModerationHistoryAsync(plainUser),
            () => verification.GetPendingAccountVerificationsAsync(),
            () => verification.GetPendingLinkVerificationsAsync(),
            () => stats.GetLatestAsync(),
            () => stats.GetSeriesAsync(7),
            () => allocator.GetRemainingMonthlyGrantCapacityAsync(),
        ];
        foreach (Func<Task> read in reads)
            await read.Should().ThrowAsync<UnauthorizedAccessException>(
                "the page's [Authorize] does not protect the circuit — the service is the gate");

        // Throws rather than returning empty: a mis-registered surface must look broken, not empty.
        // The reporter-facing reason list stays open to any signed-in user.
        (await scope.ServiceProvider.GetRequiredService<IReportSubmissionService>().GetReportReasonsAsync())
            .Should().NotBeEmpty();
    }

    [Fact]
    public async Task AModeratorOnlyRead_RefusesAnAnonymousCaller_AsUnauthenticated()
    {
        SetActiveUser(FakeActiveUserContext.Anonymous());
        using IServiceScope scope = Factory.Services.CreateScope();

        await FluentActions.Invoking(() => scope.ServiceProvider.GetRequiredService<IModerationReadService>()
                .GetReportQueueAsync())
            .Should().ThrowAsync<InvalidOperationException>("anonymous → 401, the shared guard's other branch");
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────

    private static ApplicationDbContext Db(IServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

    /// <summary>Runs <paramref name="resolve"/> on the production service over a write context whose first
    /// commit lands but loses its acknowledgement; <paramref name="args"/> replace its DI services.</summary>
    private async Task ResolveLosingTheFirstCommitAcknowledgementAsync(
        Func<ServerModerationWriteService, Task> resolve, params object[] args)
    {
        StoryDeletionTests.LostCommitAcknowledgement lostAck = new();
        using (IServiceScope modScope = Factory.Services.CreateScope())
        {
            (ServerModerationWriteService svc, ApplicationDbContext writeDb) =
                InterleavingCommandInterceptor.CreateService<ServerModerationWriteService>(modScope, ConnectionString, lostAck, args);
            await using (writeDb)
                await resolve(svc);
        }
        lostAck.Fired.Should().BeTrue("the first commit's acknowledgement must have been lost");
    }

    private IModerationWriteService Mod()
    {
        IServiceScope scope = Factory.Services.CreateScope();
        _scopes.Add(scope);
        return scope.ServiceProvider.GetRequiredService<IModerationWriteService>();
    }

    private IReportSubmissionService Submission()
    {
        IServiceScope scope = Factory.Services.CreateScope();
        _scopes.Add(scope);
        return scope.ServiceProvider.GetRequiredService<IReportSubmissionService>();
    }

    /// <summary>Files a report through the real submission path as <paramref name="reporterId"/> and
    /// returns its id. Leaves the active user as the reporter.</summary>
    private async Task<long> SubmitAsAsync(int reporterId, ReportedEntityType type, long id)
    {
        SetActiveUser(reporterId);
        await Submission().SubmitReportAsync(new SubmitReportRequest(type, id, _reasonId, null));
        using IServiceScope scope = Factory.Services.CreateScope();
        return await Db(scope).Reports
            .Where(r => r.ReporterUserId == reporterId && r.ReportedEntityType == type && r.ReportedEntityId == id)
            .OrderByDescending(r => r.ReportId).Select(r => r.ReportId).FirstAsync();
    }

    private async Task<int> StoryCounterAsync(int storyId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await Db(scope).Stories.Where(s => s.StoryId == storyId).Select(s => s.ActiveReportCount).SingleAsync();
    }

    private async Task<Story> LoadStoryAsync(int storyId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await Db(scope).Stories.AsNoTracking().SingleAsync(s => s.StoryId == storyId);
    }

    private async Task<User> LoadUserAsync(int userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await Db(scope).Users.AsNoTracking().SingleAsync(u => u.Id == userId);
    }

    private async Task DeleteUserAsync(int userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<UserDeletionService>().DeleteUserAsync(userId))
            .Should().BeTrue();
    }

    /// <summary>FK parents: both users (profile owner, commenter).</summary>
    private async Task<long> SeedProfileCommentAsync(int profileUserId, int commenterId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(scope);
        UserProfileComment comment = new()
        {
            ProfileUserId = profileUserId, UserId = commenterId, CommentText = "a wall comment", DatePosted = DateTime.UtcNow,
        };
        db.UserProfileComments.Add(comment);
        await db.SaveChangesAsync();
        return comment.CommentId;
    }

    /// <summary>FK parents: a conversation (parentless), both participants, then the message.</summary>
    private async Task<long> SeedMessageAsync(int senderId, int recipientId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Db(scope);
        Conversation conversation = new() { Subject = "Hi", DateCreated = DateTime.UtcNow };
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        db.ConversationParticipants.AddRange(
            new ConversationParticipant { ConversationId = conversation.ConversationId, UserId = senderId },
            new ConversationParticipant { ConversationId = conversation.ConversationId, UserId = recipientId });
        PrivateMessage message = new()
        {
            ConversationId = conversation.ConversationId, SenderUserId = senderId,
            MessageText = "<p>hello</p>", DateSent = DateTime.UtcNow,
        };
        db.PrivateMessages.Add(message);
        await db.SaveChangesAsync();
        return message.MessageId;
    }
}
