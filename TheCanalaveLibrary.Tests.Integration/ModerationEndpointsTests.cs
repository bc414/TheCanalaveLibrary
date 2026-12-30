using System.Linq.Expressions;
using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// HTTP-surface tests for the mod-only edge gates on <see cref="ModerationEndpoints"/> and
/// <see cref="SiteSettingsEndpoints"/> (endpoint-authz sweep 2026-07-18): moderator writes
/// now carry the named <c>AuthorizationPolicies.RequireModerator</c> policy at the endpoint, so an
/// authenticated non-mod caller is rejected 403 at the edge — before the service (and its own
/// <c>RequireModerator()</c> defense-in-depth gate) ever runs. No report/setting rows are seeded:
/// the edge rejection must fire without touching the database. Service-level gate behavior is
/// covered by <see cref="ModerationServiceTests"/>. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class ModerationEndpointsTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Fact]
    public async Task ClaimReport_AuthenticatedNonModerator_Returns403()
    {
        int userId = await SeedUserAsync("non-mod");
        SetActiveUser(userId); // authenticated, IsModerator = false

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsync("/api/moderation/reports/123/claim", null);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden,
            "the RequireModerator policy blocks non-mods at the edge — the handler (and its DB lookup) " +
            "must never run for a non-mod caller (endpoint-authz sweep 2026-07-18)");
    }

    // ── WU-StoryLifecycle (owner ruling) ────────────────────────────────────────

    [Fact]
    public async Task SetAutoApprove_AuthenticatedNonModerator_Returns403()
    {
        int userId = await SeedUserAsync("non-mod");
        SetActiveUser(userId);

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/moderation/users/123/auto-approve?enabled=false&reasonId=1", "x");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ApproveSubmission_NotPending_Returns400_NotTheOld401()
    {
        // Before WU-StoryLifecycle the "not pending approval" guard threw InvalidOperationException,
        // which EndpointHelpers maps to 401 (the auth safety net) — a moderator's WASM session saw
        // "session expired" for what was a business rule. It is now ModerationValidationException.
        int modId = await SeedUserAsync("mod");
        int storyId = await SeedStoryAsync(await SeedUserAsync("author"), status: StoryStatusEnum.InProgress);
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsync($"/api/moderation/submissions/{storyId}/approve", null);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("already handled");
    }

    [Fact]
    public async Task ApproveSubmission_UnknownStory_Returns404()
    {
        int modId = await SeedUserAsync("mod");
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsync("/api/moderation/submissions/999999/approve", null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SetSiteSetting_AuthenticatedNonModerator_Returns403()
    {
        int userId = await SeedUserAsync("non-mod");
        SetActiveUser(userId); // authenticated, IsModerator = false

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/site-settings", new Dictionary<string, int> { [SiteSettingKeys.SpotlightPositionCount] = 9 });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden,
            "site-setting writes carry the same edge RequireModerator policy — a non-mod must not " +
            "reach the write service (endpoint-authz sweep 2026-07-18)");
    }

    [Fact]
    public async Task SetSiteSetting_AKeyOutsideTheCatalog_Returns400_AndStoresNothing()
    {
        SetActiveUser(FakeActiveUserContext.Moderator(await SeedUserAsync("mod")));

        // One past the key column's 128 characters, which the insert answered with a 500.
        HttpResponseMessage response = await Factory.CreateClient()
            .PostAsJsonAsync("/api/site-settings", new Dictionary<string, int> { [SiteSettingKeys.SpotlightPositionCount] = 5, [new string('k', 129)] = 1 });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM site_settings")).Should().Be(0);
    }

    [Fact]
    public async Task SetSiteSetting_OutsideItsRange_Returns400NamingTheSetting_AndStoresNoneOfThoseSentWithIt()
    {
        SetActiveUser(FakeActiveUserContext.Moderator(await SeedUserAsync("mod")));
        HttpClient client = Factory.CreateClient();
        Dictionary<string, int> values = SiteSettingKeys.All.ToDictionary(s => s.Key, s => s.Default);

        foreach (SiteSettingDefinition setting in SiteSettingKeys.All)
        foreach (int value in new[] { setting.Min - 1, setting.Max + 1 })
        {
            HttpResponseMessage response = await client.PostAsJsonAsync("/api/site-settings",
                new Dictionary<string, int>(values) { [setting.Key] = value });

            response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "{0} is outside {1}", value, setting);
            (await response.Content.ReadAsStringAsync()).Should().Contain(setting.Name);
        }

        HttpResponseMessage allWrong = await client.PostAsJsonAsync("/api/site-settings", SiteSettingKeys.All.ToDictionary(s => s.Key, s => s.Max + 1));
        (await allWrong.Content.ReadAsStringAsync()).Should().ContainAll(SiteSettingKeys.All.Select(s => s.Name), "one refusal names each of them");

        (await CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM site_settings")).Should().Be(0);
    }

    [Fact]
    public async Task SetSiteSetting_AtEitherEndOfItsRange_IsStored()
    {
        SetActiveUser(FakeActiveUserContext.Moderator(await SeedUserAsync("mod")));
        HttpClient client = Factory.CreateClient();

        foreach (Func<SiteSettingDefinition, int> end in new Func<SiteSettingDefinition, int>[] { s => s.Min, s => s.Max })
        {
            await new ClientSiteSettingsWriteService(client).SetIntsAsync(SiteSettingKeys.All.ToDictionary(s => s.Key, end));
            foreach (SiteSettingDefinition setting in SiteSettingKeys.All)
                (await client.GetFromJsonAsync<int>($"/api/site-settings/{setting.Key}?fallback=-1")).Should().Be(end(setting));
        }
    }

    [Fact]
    public async Task SetSiteSettings_WhileAnotherModeratorsSaveIsStored_AreStoredWhole()
    {
        SetActiveUser(FakeActiveUserContext.Moderator(await SeedUserAsync("mod")));
        ClientSiteSettingsWriteService settings = new(Factory.CreateClient());
        Dictionary<string, int> mine = SiteSettingKeys.Spotlight.ToDictionary(s => s.Key, s => s.Default);
        await settings.SetIntsAsync(mine);

        // The second save finds most of its values stored as it sends them, until the other's lands.
        mine[SiteSettingKeys.SpotlightPositionCount]++;
        await WhileUncommittedAsync("UPDATE site_settings SET value = '1'", () => settings.SetIntsAsync(mine));

        foreach ((string key, int value) in mine)
            (await settings.GetIntAsync(key, -1)).Should().Be(value, key);
    }

    // ── WU-ModerationIntegrity (statuses fixed at the throw sites) ────────

    [Fact]
    public async Task ResolveNoAction_UnknownReport_Returns404_NotTheOld401()
    {
        // The resolve paths loaded the report with SingleAsync, whose InvalidOperationException the
        // shared EndpointHelpers maps to 401 — a moderator's WASM session saw "session expired".
        int modId = await SeedUserAsync("mod");
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsync("/api/moderation/reports/999999/resolve-no-action", null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SubmitReport_DisallowedTargetType_Returns400_WithTheMessage()
    {
        int userId = await SeedUserAsync("reporter");
        SetActiveUser(userId);

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/moderation/reports",
            new SubmitReportRequest((ReportedEntityType)99, 1, 1, null));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest,
            "a business rule, not an authentication failure — it was InvalidOperationException → 401");
        (await response.Content.ReadAsStringAsync()).Should().Contain("cannot be reported");
    }

    [Fact]
    public async Task Reinstate_AuthenticatedNonModerator_Returns403()
    {
        int userId = await SeedUserAsync("non-mod");
        SetActiveUser(userId);

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/moderation/users/123/reinstate", "x");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "the new route carries the edge RequireModerator policy");
    }

    [Fact]
    public async Task Reinstate_Moderator_BannedUser_Returns204_AndTheUserIsActive()
    {
        // L5: routing, the body-bound reason, and the handler reaching ReinstateUserAsync.
        int modId = await SeedUserAsync("mod");
        int target = await SeedUserAsync("banned");
        await SetAccountStatusAsync(target, AccountStatusEnum.Banned);
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/moderation/users/{target}/reinstate?shownStatus=Banned", FreeText);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await UserStatusAsync(target)).Should().Be(AccountStatusEnum.Active);
        (await ActionTakenAsync(r => r.ReportedUserId == target)).Should().Be(FreeText);
    }

    [Fact]
    public async Task Reinstate_ActiveUser_Returns400_WithTheMessage()
    {
        int modId = await SeedUserAsync("mod");
        int target = await SeedUserAsync("active");
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/moderation/users/{target}/reinstate?shownStatus=Banned", "x");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest,
            "a business rule is a 400 — never the 401 an InvalidOperationException would map to");
        (await response.Content.ReadAsStringAsync()).Should().Contain("already active");
    }

    // ── A moderator's free text binds from the JSON body: the real client over HTTP ──

    private const string FreeText = "Quoting the post: \"spam & more\", see #12?";

    private ClientModerationWriteService ModeratorClient() => new(Factory.CreateClient());

    [Theory]
    [InlineData(FreeText)]
    [InlineData(null)] // the page's empty notes box: the client sends a JSON null body
    public async Task ResolveNoAction_BindsTheNotesFromTheBody(string? notes)
    {
        int modId = await SeedUserAsync("mod");
        long reportId = await SeedReportAsync(ReportedEntityType.Story, await SeedStoryAsync(), await SeedUserAsync("reporter"));
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        await ModeratorClient().ResolveNoActionAsync(reportId, notes);

        (await ActionTakenAsync(r => r.ReportId == reportId)).Should().Be(notes);
    }

    [Fact]
    public async Task ResolveWithRemoval_BindsTheReasonFromTheBody()
    {
        int modId = await SeedUserAsync("mod");
        int storyId = await SeedStoryAsync(await SeedUserAsync("author"));
        long reportId = await SeedReportAsync(ReportedEntityType.Story, storyId, await SeedUserAsync("reporter"));
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        await ModeratorClient().ResolveWithRemovalAsync(reportId, FreeText);

        (await ActionTakenAsync(r => r.ReportId == reportId)).Should().Be(FreeText);
        (await StoryTakedownReasonAsync(storyId)).Should().Be(FreeText);
    }

    [Fact]
    public async Task ReportAccountAction_BindsTheReasonFromTheBody_AndTheEndDateFromTheQuery()
    {
        int modId = await SeedUserAsync("mod");
        int target = await SeedUserAsync("target");
        long reportId = await SeedReportAsync(ReportedEntityType.User, target, await SeedUserAsync("reporter"), target);
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        await ModeratorClient().ApplyAccountActionAsync(
            reportId, ModeratorActionType.SuspendUser, FreeText, DateTime.UtcNow.AddDays(7));

        (await UserStatusAsync(target)).Should().Be(AccountStatusEnum.Suspended);
        (await ActionTakenAsync(r => r.ReportId == reportId)).Should().Be(FreeText);
    }

    // The standing goes to the page and back as text, its end to the microsecond the database keeps.
    [Fact]
    public async Task AStandingReadOverHttp_IsRecognizedWhenItComesBack()
    {
        int modId = await SeedUserAsync("mod");
        int target = await SeedUserAsync("target");
        long reportId = await SeedReportAsync(ReportedEntityType.User, target, await SeedUserAsync("reporter"), target);
        SetActiveUser(FakeActiveUserContext.Moderator(modId));
        ClientModerationWriteService client = ModeratorClient();
        await client.ApplyAccountActionToUserAsync(target, 1, ModeratorActionType.SuspendUser, FreeText, DateTime.UtcNow.AddDays(7));

        AccountStatusDto shown = (await client.GetReportQueueAsync()).Single(r => r.ReportId == reportId).AccountStanding!;
        await client.ApplyAccountActionAsync(reportId, ModeratorActionType.SuspendUser, FreeText, shown, DateTime.UtcNow.AddDays(9));
        UserModerationHistoryDto account = (await client.GetUserModerationHistoryAsync(target))!;
        await client.ReinstateUserAsync(target, FreeText, new(account.AccountStatus, account.SuspendedUntilUtc));

        shown.Status.Should().Be(AccountStatusEnum.Suspended);
        (await UserStatusAsync(target)).Should().Be(AccountStatusEnum.Active);
    }

    [Fact]
    public async Task UserAccountAction_BindsTheReasonFromTheBody()
    {
        int modId = await SeedUserAsync("mod");
        int target = await SeedUserAsync("target");
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        await ModeratorClient().ApplyAccountActionToUserAsync(
            target, await FirstReportReasonIdAsync(), ModeratorActionType.WarnUser, FreeText);

        (await UserStatusAsync(target)).Should().Be(AccountStatusEnum.Warned);
        (await ActionTakenAsync(r => r.ReportedUserId == target)).Should().Be(FreeText);
    }

    [Fact]
    public async Task RejectSubmission_BindsTheReasonFromTheBody()
    {
        int modId = await SeedUserAsync("mod");
        int storyId = await SeedStoryAsync(await SeedUserAsync("author"), status: StoryStatusEnum.PendingApproval);
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        await ModeratorClient().RejectStoryAsync(storyId, FreeText);

        (await StoryTakedownReasonAsync(storyId)).Should().Be(FreeText);
    }

    // The submission's date goes to the page and back as text, to the microsecond the database keeps.
    [Fact]
    public async Task ApproveSubmission_NeedsTheDateTheQueueShowed()
    {
        int modId = await SeedUserAsync("mod");
        int storyId = await SeedStoryAsync(await SeedUserAsync("author"), status: StoryStatusEnum.PendingApproval);
        await SeedChapterAsync(storyId);
        SetActiveUser(FakeActiveUserContext.Moderator(modId));
        ClientModerationWriteService client = ModeratorClient();
        StorySubmissionQueueItemDto shown = (await client.GetPendingSubmissionsAsync()).Single(s => s.StoryId == storyId);

        await client.Invoking(c => c.ApproveStoryAsync(storyId, submittedShown: null))
            .Should().ThrowAsync<ModerationValidationException>().WithMessage("*submitted again*");
        await client.ApproveStoryAsync(storyId, shown.SubmittedDate);

        (await client.GetPendingSubmissionsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task SetAutoApprove_BindsTheReasonFromTheBody()
    {
        int modId = await SeedUserAsync("mod");
        int target = await SeedUserAsync("target");
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        await ModeratorClient().SetCanAutoApproveAsync(target, false, await FirstReportReasonIdAsync(), FreeText);

        (await ActionTakenAsync(r => r.ReportedUserId == target)).Should().Be(FreeText);
    }

    private async Task<string?> ActionTakenAsync(Expression<Func<Report, bool>> report)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Reports
            .Where(report).Select(r => r.ActionTaken).SingleAsync();
    }

    private async Task<string?> StoryTakedownReasonAsync(int storyId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Stories
            .Where(s => s.StoryId == storyId).Select(s => s.TakedownReason).SingleAsync();
    }

    private async Task<AccountStatusEnum> UserStatusAsync(int userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users
            .Where(u => u.Id == userId).Select(u => u.AccountStatus).SingleAsync();
    }

    private async Task<short> FirstReportReasonIdAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ReportReasons
            .OrderBy(r => r.ReportReasonId).Select(r => r.ReportReasonId).FirstAsync();
    }

    // ── Group rescue (owner ruling, WU-UserDeletion) ──────────────────────────────

    [Fact]
    public async Task AssignGroupAdmin_NonModerator_Returns403_AtTheEdge()
    {
        int userId = await SeedUserAsync("member");
        SetActiveUser(userId);

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/moderation/groups/1/assign-admin",
            new AssignGroupAdminRequest(userId, "x"));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "the route carries the edge RequireModerator policy");
    }

    [Fact]
    public async Task AssignGroupAdmin_Moderator_Returns204_AndBindsTheBody()
    {
        // L5: routing, the JSON body (target and notes) and the handler reaching AssignGroupAdminAsync.
        int modId = await SeedUserAsync("mod");
        int creator = await SeedUserAsync("creator");
        int member = await SeedUserAsync("member");
        int groupId = await SeedAdminlessGroupAsync(creator, member);
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/moderation/groups/{groupId}/assign-admin",
            new AssignGroupAdminRequest(member, "Requested in the group's comments."));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.GroupMembers.Where(m => m.GroupId == groupId && m.UserId == member).Select(m => m.Role).SingleAsync())
            .Should().Be(GroupRole.Admin);
        (await db.Reports.Where(r => r.ReportedEntityType == ReportedEntityType.Group && r.ReportedEntityId == groupId)
                .Select(r => r.ActionTaken).SingleAsync())
            .Should().Be("Requested in the group's comments.", "the notes bind from the JSON body");
    }

    [Fact]
    public async Task AssignGroupAdmin_GroupWithAnAdmin_Returns400_WithTheMessage()
    {
        int modId = await SeedUserAsync("mod");
        int creator = await SeedUserAsync("creator");
        SetActiveUser(creator);
        int groupId;
        using (IServiceScope scope = Factory.Services.CreateScope())
            groupId = await scope.ServiceProvider.GetRequiredService<IGroupWriteService>()
                .CreateGroupAsync(new CreateGroupDto { GroupName = $"G {Guid.NewGuid():N}" });
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/moderation/groups/{groupId}/assign-admin",
            new AssignGroupAdminRequest(creator, "x"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("still has an admin");
    }

    /// <summary>A group whose founder <paramref name="creator"/> left after <paramref name="member"/>
    /// joined: one member, no admin.</summary>
    private async Task<int> SeedAdminlessGroupAsync(int creator, int member)
    {
        int groupId;
        SetActiveUser(creator);
        using (IServiceScope scope = Factory.Services.CreateScope())
            groupId = await scope.ServiceProvider.GetRequiredService<IGroupWriteService>()
                .CreateGroupAsync(new CreateGroupDto { GroupName = $"G {Guid.NewGuid():N}" });
        SetActiveUser(member);
        using (IServiceScope scope = Factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IGroupWriteService>().JoinAsync(groupId);
        SetActiveUser(creator);
        using (IServiceScope scope = Factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IGroupWriteService>().LeaveAsync(groupId);
        return groupId;
    }

    [Fact]
    public async Task UserHistory_UnknownUser_StillReturns404_InsideTheWrapper()
    {
        int modId = await SeedUserAsync("mod");
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync("/api/moderation/users/999999/history");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "the history read now runs inside ExecuteAsync (its service can throw) and keeps its 404");
    }
}
