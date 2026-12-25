using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Integration tests for <see cref="IGroupWriteService"/> (WU32) — Groups feature cluster.
/// Covers: group CRUD, join/leave idempotency, creator-as-admin,
/// content-rating waterfall rejection (tiers 2 and 3), admin-only folder ops, group comments,
/// GroupAudience visibility filter, group blog posts, notification fan-out.
///
/// <b>Per-test seeding:</b> every test seeds users and stories via <c>SeedUserAsync</c> /
/// <c>SeedStoryAsync</c>. Group rows are seeded via <see cref="SeedGroupAsync"/> (inline helper)
/// where needed so FK parents always exist before the service is called. Respawn resets the DB
/// between every test — see testing.md.
///
/// Tier: Integration (real Testcontainers Postgres via <see cref="PostgresFixture"/>).
/// </summary>
[Collection("Postgres")]
public class GroupServiceTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    // ── Shared ids set in InitializeAsync ────────────────────────────────────────
    private int _userId;
    private int _otherUserId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _userId      = await SeedUserAsync("creator");
        _otherUserId = await SeedUserAsync("other");
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Group CRUD
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CreateGroup_Standard_InsertsGroupAndAddsCreatorAsAdmin()
    {
        SetActiveUser(_userId);

        int groupId = await CreateGroupAsync(new CreateGroupDto
        {
            GroupName    = "Test Group",
            AudienceType = GroupAudienceType.Standard
        });

        GroupDetailDto? detail = await GetGroupAsync(groupId);
        detail.Should().NotBeNull();
        detail!.GroupName.Should().Be("Test Group");
        detail.AudienceType.Should().Be(GroupAudienceType.Standard);
        detail.CreatorId.Should().Be(_userId);
        detail.MemberCount.Should().Be(1, "creator is added as Admin member");

        using IServiceScope scope = Factory.Services.CreateScope();
        GroupRole? role = await scope.ServiceProvider.GetRequiredService<IGroupReadService>()
            .GetCurrentUserRoleAsync(groupId);
        role.Should().Be(GroupRole.Admin, "creator is always Admin");
    }

    [Fact]
    public async Task CreateGroup_SfwOnly_PersistsCorrectRatingPair()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto
        {
            GroupName    = "SFW Group",
            AudienceType = GroupAudienceType.SfwOnly
        });

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Group? g = await db.Groups.FindAsync(groupId);
        g.Should().NotBeNull();
        g!.AudienceRating.Should().Be(Rating.E);
        g.MaxContentRating.Should().Be(Rating.T);
    }

    [Fact]
    public async Task CreateGroup_Mature_PersistsCorrectRatingPair()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto
        {
            GroupName    = "Mature Group",
            AudienceType = GroupAudienceType.Mature
        });

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        // IgnoreQueryFilters: bypass GroupAudience (hides M-rated groups when ShowMatureContent=false).
        // We're verifying internal persistence here, not public visibility.
        Group? g = await db.Groups.IgnoreQueryFilters(["GroupAudience"])
            .FirstOrDefaultAsync(x => x.GroupId == groupId);
        g.Should().NotBeNull();
        g!.AudienceRating.Should().Be(Rating.M);
        g.MaxContentRating.Should().Be(Rating.M);
    }

    [Fact]
    public async Task CreateGroup_Anonymous_ThrowsInvalidOperation()
    {
        SetActiveUser(FakeActiveUserContext.Anonymous());
        Func<Task> act = () => CreateGroupAsync(new CreateGroupDto { GroupName = "Anon Group" });
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task UpdateGroup_Admin_ChangesNameAndAudienceType()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto
        {
            GroupName    = "Original Name",
            AudienceType = GroupAudienceType.Standard
        });

        await UpdateGroupAsync(new UpdateGroupDto
        {
            GroupId      = groupId,
            GroupName    = "Updated Name",
            AudienceType = GroupAudienceType.SfwOnly
        });

        GroupDetailDto? detail = await GetGroupAsync(groupId);
        detail!.GroupName.Should().Be("Updated Name");
        detail.AudienceType.Should().Be(GroupAudienceType.SfwOnly);
    }

    [Fact]
    public async Task Description_IsStoredAsTyped_AndMeasuredAsTyped()
    {
        SetActiveUser(_userId);
        string typed = "Fire & Ice <3\n<b>bold</b> &amp; ".PadRight(GroupConstants.MaxDescriptionLength, '&');

        int created = await CreateGroupAsync(new CreateGroupDto { GroupName = "Created", Description = typed });
        int updated = await CreateGroupAsync(new CreateGroupDto { GroupName = "Updated" });
        await UpdateGroupAsync(new UpdateGroupDto { GroupId = updated, GroupName = "Updated", Description = typed });

        (await GetGroupAsync(created))!.Description.Should().Be(typed);
        (await GetGroupAsync(updated))!.Description.Should().Be(typed);
    }

    [Fact]
    public async Task UpdateGroup_NonAdmin_ThrowsUnauthorizedAccess()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Locked Group" });

        // _otherUserId joins as Member (not Admin).
        SetActiveUser(_otherUserId);
        await JoinGroupAsync(groupId);

        Func<Task> act = () => UpdateGroupAsync(new UpdateGroupDto
        {
            GroupId   = groupId,
            GroupName = "Hacked Name"
        });
        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task GetListings_ReturnsOnlyVisibleGroups_WhenMatureDisabled()
    {
        // Two groups: one Standard, one Mature.
        SetActiveUser(FakeActiveUserContext.AuthenticatedUser(_userId, showMatureContent: false));

        int stdGroupId  = await CreateGroupAsync(new CreateGroupDto
            { GroupName = "Standard", AudienceType = GroupAudienceType.Standard });
        int matureGroupId = await CreateGroupAsync(new CreateGroupDto
            { GroupName = "Mature",   AudienceType = GroupAudienceType.Mature });

        // Switch to a mature-disabled viewer.
        SetActiveUser(FakeActiveUserContext.AuthenticatedUser(_otherUserId, showMatureContent: false));
        (GroupCardDto[] items, int total) = await GetListingsAsync(page: 1, pageSize: 20);

        items.Should().Contain(c => c.GroupId == stdGroupId, "Standard group is visible");
        items.Should().NotContain(c => c.GroupId == matureGroupId, "Mature group hidden from mature-disabled user");
    }

    [Fact]
    public async Task GetListings_MatureGroupVisible_WhenShowMatureContentTrue()
    {
        SetActiveUser(FakeActiveUserContext.AuthenticatedUser(_userId, showMatureContent: true));
        int matureGroupId = await CreateGroupAsync(new CreateGroupDto
            { GroupName = "Mature", AudienceType = GroupAudienceType.Mature });

        SetActiveUser(FakeActiveUserContext.AuthenticatedUser(_otherUserId, showMatureContent: true));
        (GroupCardDto[] items, _) = await GetListingsAsync(page: 1, pageSize: 20);
        items.Should().Contain(c => c.GroupId == matureGroupId);
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Membership — join / leave
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task JoinGroup_NewMember_AddsMemberRow()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Open Group" });

        SetActiveUser(_otherUserId);
        await JoinGroupAsync(groupId);

        GroupDetailDto? detail = await GetGroupAsync(groupId);
        detail!.MemberCount.Should().Be(2, "creator + new member");
    }

    [Fact]
    public async Task JoinGroup_Idempotent_DoesNotDuplicateMember()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group" });

        SetActiveUser(_otherUserId);
        await JoinGroupAsync(groupId);
        await JoinGroupAsync(groupId); // second call — idempotent

        GroupDetailDto? detail = await GetGroupAsync(groupId);
        detail!.MemberCount.Should().Be(2, "still only creator + one member");
    }

    [Fact]
    public async Task LeaveGroup_Member_RemovesRow()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group" });

        SetActiveUser(_otherUserId);
        await JoinGroupAsync(groupId);
        await LeaveGroupAsync(groupId);

        GroupDetailDto? detail = await GetGroupAsync(groupId);
        detail!.MemberCount.Should().Be(1, "only creator remains");
    }

    [Fact]
    public async Task LeaveGroup_Idempotent_NonMember_NoThrow()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group" });

        SetActiveUser(_otherUserId);
        // _otherUserId never joined — Leave should be a no-op.
        Func<Task> act = () => LeaveGroupAsync(groupId);
        await act.Should().NotThrowAsync();
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // GroupsJoined — owner rulings (creating counts as joining; the join upsert).
    // Each test seeds UserStat rows for both users (SeedUserAsync never creates one, and the
    // post-commit ExecuteUpdateAsync silently no-ops without it) and ends with the owner ruling's convergence
    // assertion: a recompute pass corrects nothing (testing.md §"Counter convergence").
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CreateGroup_CountsAsJoining_GroupsJoinedIsOne()
    {
        await SeedUserStatsAsync();
        SetActiveUser(_userId);
        await CreateGroupAsync(new CreateGroupDto { GroupName = "Counted" });

        (await GroupsJoinedAsync(_userId)).Should().Be(1, "the creator's member row is a membership");
        await AssertRecomputeAgreesAsync();
    }

    [Fact]
    public async Task CreateThenLeave_GroupsJoinedIsZero_NeverNegative()
    {
        await SeedUserStatsAsync();
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Left" });
        await LeaveGroupAsync(groupId);

        (await GroupsJoinedAsync(_userId)).Should().Be(0, "create +1, leave −1 — before the owner ruling this was −1");
        await AssertRecomputeAgreesAsync();
    }

    [Fact]
    public async Task CreateLeaveRejoin_GroupsJoinedIsOne()
    {
        await SeedUserStatsAsync();
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Back again" });
        await AssertRecomputeAgreesAsync();
        await LeaveGroupAsync(groupId);
        await AssertRecomputeAgreesAsync();
        await JoinGroupAsync(groupId);

        (await GroupsJoinedAsync(_userId)).Should().Be(1);
        await AssertRecomputeAgreesAsync();
    }

    [Fact]
    public async Task JoinTwice_CountsOnce()
    {
        await SeedUserStatsAsync();
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Twice" });

        SetActiveUser(_otherUserId);
        await JoinGroupAsync(groupId);
        await JoinGroupAsync(groupId);

        (await GroupsJoinedAsync(_otherUserId)).Should().Be(1);
        await AssertRecomputeAgreesAsync();
    }

    [Fact]
    public async Task ConcurrentDoubleJoin_NeitherThrows_OneRow_CountsExactlyOnce()
    {
        await SeedUserStatsAsync();
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Race" });

        // Same joiner for both racers (the FakeActiveUserContext is factory-global), each call in its
        // own scope. Deterministic in outcome: the +1 is gated on the ON CONFLICT insert landing, so
        // exactly one racer counts. (CounterSymmetryTests pins the lost-race branch by interleaving.)
        SetActiveUser(_otherUserId);
        Task first = JoinGroupAsync(groupId);
        Task second = JoinGroupAsync(groupId);
        await FluentActions.Awaiting(() => Task.WhenAll(first, second)).Should().NotThrowAsync();

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.GroupMembers.CountAsync(m => m.GroupId == groupId && m.UserId == _otherUserId)).Should().Be(1);
        (await GroupsJoinedAsync(_otherUserId)).Should().Be(1);
        await AssertRecomputeAgreesAsync();
    }

    private async Task SeedUserStatsAsync()
    {
        await SeedUserStatAsync(_userId);
        await SeedUserStatAsync(_otherUserId);
    }

    private async Task<int> GroupsJoinedAsync(int userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.UserStats.Where(us => us.UserId == userId).Select(us => us.GroupsJoined).SingleAsync();
    }

    /// <summary>The owner ruling's convergence assertion: the wired GroupsJoined and the recompute agree, so a
    /// pass corrects nothing (and inserts no row — both users were seeded).</summary>
    private async Task AssertRecomputeAgreesAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        UserStatRecalcResult pass = await scope.ServiceProvider
            .GetRequiredService<UserStatRecalculator>().RecalculateAllAsync();
        pass.RowsInserted.Should().Be(0);
        pass.CountersCorrected.Should().Be(0, "a pass that changes groups_joined means the wired path diverged");
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Content-rating waterfall — tier 2 (story > group max) and tier 3 (story > folder max)
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AddStory_Tier2_StoryRatingExceedsGroupMax_Throws()
    {
        // SFW group (MaxContentRating = T) + M-rated story → tier-2 violation.
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto
            { GroupName = "SFW", AudienceType = GroupAudienceType.SfwOnly });
        int mStoryId = await SeedStoryAsync(authorId: _userId, rating: Rating.M);

        Func<Task> act = () => AddStoryAsync(new AddGroupStoryDto
            { GroupId = groupId, StoryId = mStoryId });
        await act.Should().ThrowAsync<ContentRatingExceededException>(
            "M-rated story exceeds SFW group MaxContentRating of T");
    }

    [Fact]
    public async Task AddStory_EStoryToSfwGroup_Succeeds()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto
            { GroupName = "SFW", AudienceType = GroupAudienceType.SfwOnly });
        int eStoryId = await SeedStoryAsync(authorId: _userId, rating: Rating.E);

        Func<Task> act = () => AddStoryAsync(new AddGroupStoryDto
            { GroupId = groupId, StoryId = eStoryId });
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task AddStory_Tier3_StoryRatingExceedsFolderMax_Throws()
    {
        // Standard group (MaxContentRating = M) + folder with MaxRating = E + T-rated story.
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto
            { GroupName = "Std", AudienceType = GroupAudienceType.Standard });
        int folderId = await CreateFolderAsync(new CreateFolderDto
            { GroupId = groupId, Name = "E-only folder", MaxRating = Rating.E });
        int tStoryId = await SeedStoryAsync(authorId: _userId, rating: Rating.T);

        Func<Task> act = () => AddStoryAsync(new AddGroupStoryDto
            { GroupId = groupId, StoryId = tStoryId, GroupFolderId = folderId });
        await act.Should().ThrowAsync<ContentRatingExceededException>(
            "T story exceeds folder MaxRating of E");
        (await GetGroupAsync(groupId))!.Stories.Should().BeEmpty("a refused add leaves the story out of the group too");
    }

    [Fact]
    public async Task AddStory_NonMember_ThrowsUnauthorizedAccess()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group" });
        int storyId = await SeedStoryAsync(authorId: _otherUserId);

        SetActiveUser(_otherUserId);
        // _otherUserId never joined.
        Func<Task> act = () => AddStoryAsync(new AddGroupStoryDto
            { GroupId = groupId, StoryId = storyId });
        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task AddStory_NamingAFolder_NonAdminMember_ThrowsUnauthorizedAccess_AndStoresNothing()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group" });
        int folderId = await CreateFolderAsync(new CreateFolderDto { GroupId = groupId, Name = "Folder" });
        int storyId = await SeedStoryAsync();

        SetActiveUser(_otherUserId);
        await JoinGroupAsync(groupId); // member, not admin

        Func<Task> act = () => AddStoryAsync(new AddGroupStoryDto
            { GroupId = groupId, StoryId = storyId, GroupFolderId = folderId });
        await act.Should().ThrowAsync<UnauthorizedAccessException>("filing a story is an admin's action");
        (await GetGroupAsync(groupId))!.Stories.Should().BeEmpty("a refused add leaves the story out of the group too");
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Folder management — admin-only
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CreateFolder_Admin_InsertsFolder()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group" });

        int folderId = await CreateFolderAsync(new CreateFolderDto
            { GroupId = groupId, Name = "Chapter Fics", MaxRating = Rating.M });

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        GroupFolder? folder = await db.GroupFolders.FindAsync(folderId);
        folder.Should().NotBeNull();
        folder!.Name.Should().Be("Chapter Fics");
        folder.MaxRating.Should().Be(Rating.M);
    }

    [Theory]
    [InlineData((Rating)(-1))] // below every group's ceiling, so the ceiling alone let it through
    [InlineData((Rating)7)]
    public async Task CreateFolder_UndefinedMaxRating_IsRefusedByName(Rating rating)
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group" });

        Func<Task> act = () => CreateFolderAsync(new CreateFolderDto { GroupId = groupId, Name = "Folder", MaxRating = rating });

        (await act.Should().ThrowAsync<GroupValidationException>())
            .Which.Errors.Should().Equal("Choose a valid max rating for the folder.");
    }

    [Fact]
    public async Task CreateFolder_NonAdmin_ThrowsUnauthorizedAccess()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group" });

        SetActiveUser(_otherUserId);
        await JoinGroupAsync(groupId); // member, not admin

        Func<Task> act = () => CreateFolderAsync(new CreateFolderDto
            { GroupId = groupId, Name = "Hacker Folder" });
        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task DeleteFolder_Admin_RemovesFolder()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group" });
        int folderId = await CreateFolderAsync(new CreateFolderDto
            { GroupId = groupId, Name = "TempFolder" });

        await DeleteFolderAsync(folderId);

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        GroupFolder? folder = await db.GroupFolders.FindAsync(folderId);
        folder.Should().BeNull("folder must be deleted");
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Story↔folder assignment (WU-GroupsL5b, 2026-07-24) — previously zero coverage; folds in
    // the cross-group-ownership fix.
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AssignStoryToFolder_Admin_AddsStoryToFolder()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group" });
        int storyId = await SeedStoryAsync();
        await AddStoryAsync(new AddGroupStoryDto { GroupId = groupId, StoryId = storyId });
        int folderId = await CreateFolderAsync(new CreateFolderDto { GroupId = groupId, Name = "Folder" });

        GroupDetailDto? before = await GetGroupAsync(groupId);
        int groupStoryId = before!.Stories.Single().GroupStoryId;

        await AssignStoryToFolderAsync(groupStoryId, folderId);

        GroupDetailDto? after = await GetGroupAsync(groupId);
        after!.FolderTree.Single(f => f.GroupFolderId == folderId).Stories
            .Should().ContainSingle(s => s.GroupStoryId == groupStoryId && s.StoryId == storyId);
    }

    [Fact]
    public async Task AssignStoryToFolder_FromAnother_MovesIt_OrLeavesItWhereItWas()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group" });
        int storyId = await SeedStoryAsync();
        int oldId = await CreateFolderAsync(new CreateFolderDto { GroupId = groupId, Name = "Old" });
        int newId = await CreateFolderAsync(new CreateFolderDto { GroupId = groupId, Name = "New" });
        await AddStoryAsync(new AddGroupStoryDto { GroupId = groupId, StoryId = storyId, GroupFolderId = oldId });
        int groupStoryId = (await GetGroupAsync(groupId))!.Stories.Single().GroupStoryId;
        async Task<int[]> foldersAsync() =>
            [.. (await GetGroupAsync(groupId))!.FolderTree.Where(f => f.Stories.Count > 0).Select(f => f.GroupFolderId)];

        await FluentActions.Awaiting(() => AssignStoryToFolderAsync(groupStoryId, 999_999, oldId)).Should().ThrowAsync<KeyNotFoundException>();
        (await foldersAsync()).Should().Equal(oldId);

        await AssignStoryToFolderAsync(groupStoryId, oldId, oldId);
        (await foldersAsync()).Should().Equal([oldId], "it is moved nowhere");

        // Over HTTP, as WebAssembly sends it.
        await new ClientGroupWriteService(Factory.CreateClient()).AssignStoryToFolderAsync(groupStoryId, newId, oldId);
        (await foldersAsync()).Should().Equal(newId);
    }

    /// <summary>A story filed in two folders and moved from each to the other at once: without the lock both moves took it
    /// out of the folder the other counted on, and it was left in none.</summary>
    [Fact]
    public async Task AssignStoryToFolder_WhileItIsMovedTheOtherWay_LeavesItInOneFolder()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group" });
        int storyId = await SeedStoryAsync();
        int oneId = await CreateFolderAsync(new CreateFolderDto { GroupId = groupId, Name = "One" });
        int otherId = await CreateFolderAsync(new CreateFolderDto { GroupId = groupId, Name = "Other" });
        await AddStoryAsync(new AddGroupStoryDto { GroupId = groupId, StoryId = storyId, GroupFolderId = oneId });
        int groupStoryId = (await GetGroupAsync(groupId))!.Stories.Single().GroupStoryId;
        await AssignStoryToFolderAsync(groupStoryId, otherId);

        await WhileUncommittedAsync($"""
            SELECT 1 FROM groups WHERE group_id = {groupId} FOR NO KEY UPDATE;
            DELETE FROM group_folder_group_story WHERE group_folders_group_folder_id = {oneId};
            """, () => AssignStoryToFolderAsync(groupStoryId, oneId, otherId));

        (await GetGroupAsync(groupId))!.FolderTree.Where(f => f.Stories.Count > 0).Should().ContainSingle()
            .Which.GroupFolderId.Should().Be(oneId);
    }

    /// <summary>One filing sent twice at once: without the lock the second met the key of the first's row, an internal error.</summary>
    [Fact]
    public async Task AssignStoryToFolder_WhileTheSameFilingIsStored_CountsAsDone()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group" });
        await AddStoryAsync(new AddGroupStoryDto { GroupId = groupId, StoryId = await SeedStoryAsync() });
        int folderId = await CreateFolderAsync(new CreateFolderDto { GroupId = groupId, Name = "Folder" });
        int groupStoryId = (await GetGroupAsync(groupId))!.Stories.Single().GroupStoryId;

        await WhileUncommittedAsync($"""
            SELECT 1 FROM groups WHERE group_id = {groupId} FOR NO KEY UPDATE;
            INSERT INTO group_folder_group_story (group_folders_group_folder_id, group_stories_group_story_id) VALUES ({folderId}, {groupStoryId});
            """, () => AssignStoryToFolderAsync(groupStoryId, folderId));

        (await GetGroupAsync(groupId))!.FolderTree.Single().Stories.Should().ContainSingle();
    }

    [Fact]
    public async Task UnassignStoryFromFolder_Admin_RemovesStoryFromFolder()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group" });
        int storyId = await SeedStoryAsync();
        int folderId = await CreateFolderAsync(new CreateFolderDto { GroupId = groupId, Name = "Folder" });
        await AddStoryAsync(new AddGroupStoryDto
            { GroupId = groupId, StoryId = storyId, GroupFolderId = folderId });

        GroupDetailDto? before = await GetGroupAsync(groupId);
        int groupStoryId = before!.Stories.Single().GroupStoryId;
        before.FolderTree.Single().Stories.Should().ContainSingle("sanity check on the add-time assignment");

        await UnassignStoryFromFolderAsync(groupStoryId, folderId);

        GroupDetailDto? after = await GetGroupAsync(groupId);
        after!.FolderTree.Single(f => f.GroupFolderId == folderId).Stories.Should().BeEmpty();
        after.Stories.Should().ContainSingle(
            "unassigning from a folder must not remove the story from the group itself");
    }

    [Fact]
    public async Task AssignStoryToFolder_CrossGroupFolder_ThrowsKeyNotFound()
    {
        // RequireFolderForStoryAsync must
        // reject a folder id that belongs to a DIFFERENT group — same exception as a genuinely
        // nonexistent folder, so the response never discloses that the id exists elsewhere.
        SetActiveUser(_userId);
        int groupAId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group A" });
        int groupBId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group B" });
        int folderBId = await CreateFolderAsync(new CreateFolderDto { GroupId = groupBId, Name = "B's Folder" });

        int storyId = await SeedStoryAsync();
        await AddStoryAsync(new AddGroupStoryDto { GroupId = groupAId, StoryId = storyId });
        GroupDetailDto? detail = await GetGroupAsync(groupAId);
        int groupStoryId = detail!.Stories.Single().GroupStoryId;

        Func<Task> act = () => AssignStoryToFolderAsync(groupStoryId, folderBId);

        (await act.Should().ThrowAsync<KeyNotFoundException>(
            "Group A's story must not be filable into Group B's folder even by an admin of both"))
            .WithMessage($"*{folderBId}*not found*");

        GroupDetailDto? unchanged = await GetGroupAsync(groupAId);
        unchanged!.FolderTree.Should().BeEmpty("Group A has no folders — the story must not have landed anywhere");
    }

    [Fact]
    public async Task AssignStoryToFolder_NonAdminMember_ThrowsUnauthorizedAccess()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group" });
        int folderId = await CreateFolderAsync(new CreateFolderDto { GroupId = groupId, Name = "Folder" });
        int storyId = await SeedStoryAsync();
        await AddStoryAsync(new AddGroupStoryDto { GroupId = groupId, StoryId = storyId });
        GroupDetailDto? detail = await GetGroupAsync(groupId);
        int groupStoryId = detail!.Stories.Single().GroupStoryId;

        SetActiveUser(_otherUserId);
        await JoinGroupAsync(groupId); // member, not admin

        Func<Task> act = () => AssignStoryToFolderAsync(groupStoryId, folderId);
        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task GetById_Stories_CarryCorrectGroupStoryId()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group" });
        int storyId = await SeedStoryAsync();
        await AddStoryAsync(new AddGroupStoryDto { GroupId = groupId, StoryId = storyId });

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        GroupStory entity = await db.GroupStories.SingleAsync(gs => gs.GroupId == groupId);

        GroupDetailDto? detail = await GetGroupAsync(groupId);
        detail!.Stories.Should().ContainSingle(s =>
            s.GroupStoryId == entity.GroupStoryId && s.StoryId == storyId);
    }

    // A story's row is written again once whoever added it has deleted their account, and then stands last in the table.
    [Fact]
    public async Task GetById_Stories_StayInTheOrderTheyWereAddedIn_OnceTheFirstIsWrittenAgain()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group" });
        int folderId = await CreateFolderAsync(new CreateFolderDto { GroupId = groupId, Name = "Folder" });
        int storyA = await SeedStoryAsync(), storyB = await SeedStoryAsync();
        int[] added = [storyB, storyA];
        foreach (int storyId in added)
            await AddStoryAsync(new AddGroupStoryDto { GroupId = groupId, StoryId = storyId, GroupFolderId = folderId });

        using IServiceScope scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().GroupStories.Where(gs => gs.StoryId == storyB)
            .ExecuteUpdateAsync(s => s.SetProperty(gs => gs.AddedByUserId, (int?)null));

        GroupDetailDto detail = (await GetGroupAsync(groupId))!;
        detail.Stories.Select(s => s.StoryId).Should().Equal(added);
        detail.FolderTree.Single().Stories.Select(s => s.StoryId).Should().Equal(added);
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Group comments
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task PostGroupComment_Member_InsertsCommentRow()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Commenting Group" });

        long commentId = await PostGroupCommentAsync(new PostGroupCommentDto
        {
            GroupId     = groupId,
            CommentText = "<p>Hello group!</p>"
        });

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        GroupComment? comment = await db.GroupComments.FindAsync(commentId);
        comment.Should().NotBeNull();
        comment!.GroupId.Should().Be(groupId);
        comment.UserId.Should().Be(_userId);
    }

    [Fact]
    public async Task GetGroupComments_ReturnsPaginatedComments()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Group" });

        await PostGroupCommentAsync(new PostGroupCommentDto { GroupId = groupId, CommentText = "<p>A</p>" });
        await PostGroupCommentAsync(new PostGroupCommentDto { GroupId = groupId, CommentText = "<p>B</p>" });

        SetActiveUser(_otherUserId);
        await JoinGroupAsync(groupId);
        await PostGroupCommentAsync(new PostGroupCommentDto { GroupId = groupId, CommentText = "<p>C</p>" });

        CommentPageDto page = await GetGroupCommentsAsync(groupId, page: 1, pageSize: 20);
        page.TotalRootCount.Should().Be(3);
        page.Comments.Should().HaveCount(3);
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Group blog posts
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CreateGroupBlogPost_Member_InsertsPost()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Blog Group" });

        int blogPostId = await CreateGroupBlogPostAsync(new CreateGroupBlogPostDto
        {
            GroupId = groupId,
            Title   = "Group Post",
            Content = "<p>Hello group blogosphere!</p>",
            Rating  = Rating.E
        });

        (BlogPostListingDto[] items, int total) = await GetGroupBlogPostsAsync(groupId, page: 1, pageSize: 10);
        total.Should().Be(1);
        items.Should().ContainSingle(p => p.BlogPostId == blogPostId && p.Title == "Group Post");
        // The group page hides Report on the viewer's own post by this.
        items.Single().AuthorId.Should().Be(_userId, "listing rows carry their author");
    }

    [Fact]
    public async Task CreateGroupBlogPost_NonMember_ThrowsUnauthorizedAccess()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Blog Group" });

        SetActiveUser(_otherUserId);
        // _otherUserId never joined.
        Func<Task> act = () => CreateGroupBlogPostAsync(new CreateGroupBlogPostDto
        {
            GroupId = groupId,
            Title   = "Hacked Post",
            Content = "<p>bad actor</p>"
        });
        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Notification fan-out
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AddStory_NotifiesMembers_WhenNotifyForNewStoryEnabled()
    {
        // Seed: creator (_userId) creates group; _otherUserId joins with NotifyForNewStory = true (default).
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Notif Group" });
        int storyId = await SeedStoryAsync(authorId: _userId, rating: Rating.E);

        SetActiveUser(_otherUserId);
        await JoinGroupAsync(groupId); // joins with NotifyForNewStory = true (GroupMember default)

        SetActiveUser(_userId);
        await AddStoryAsync(new AddGroupStoryDto { GroupId = groupId, StoryId = storyId });

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        // _otherUserId should receive NewGroupStory (type 60).
        bool hasNewGroupStoryNotif = await db.Notifications
            .AnyAsync(n => n.RecipientUserId == _otherUserId
                        && n.NotificationTypeId == NotificationTypeEnum.NewGroupStory);
        hasNewGroupStoryNotif.Should().BeTrue(
            "member with NotifyForNewStory=true should receive NewGroupStory notification");

        // Story author (_userId) should receive YourStoryAddedToGroup (type 25).
        // Drop-self: _userId is sourceUserId — so they should NOT receive it.
        bool selfNotified = await db.Notifications
            .AnyAsync(n => n.RecipientUserId == _userId
                        && n.NotificationTypeId == NotificationTypeEnum.YourStoryAddedToGroup);
        selfNotified.Should().BeFalse(
            "drop-self rule: adding your own story should not generate a self-notification");
    }

    [Fact]
    public async Task AddStory_YourStoryAddedToGroup_NotifiesStoryAuthor_WhenDifferentFromAdder()
    {
        // Creator (_userId) adds a story authored by _otherUserId.
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Notif Group" });

        // Seed the story with a different author.
        int storyId = await SeedStoryAsync(authorId: _otherUserId, rating: Rating.E);

        await AddStoryAsync(new AddGroupStoryDto { GroupId = groupId, StoryId = storyId });

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        bool authorNotified = await db.Notifications
            .AnyAsync(n => n.RecipientUserId == _otherUserId
                        && n.NotificationTypeId == NotificationTypeEnum.YourStoryAddedToGroup);
        authorNotified.Should().BeTrue(
            "story author should receive YourStoryAddedToGroup when someone else adds their story");
    }

    // ── Owner ruling: both group-story types anchor on the GroupStory row (WU-InertFeatures) ──

    [Fact]
    public async Task AddStory_BothTypesCarryTheGroupStoryId_AndEnrichToGroupAndStory()
    {
        int memberId = await SeedUserAsync("gs-member");
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Anchor Group" });
        int storyId = await SeedStoryAsync(authorId: _otherUserId, rating: Rating.E);
        SetActiveUser(memberId);
        await JoinGroupAsync(groupId);

        SetActiveUser(_userId);
        await AddStoryAsync(new AddGroupStoryDto { GroupId = groupId, StoryId = storyId });

        int groupStoryId;
        string storyTitle;
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            groupStoryId = await db.GroupStories
                .Where(gs => gs.GroupId == groupId && gs.StoryId == storyId)
                .Select(gs => gs.GroupStoryId).SingleAsync();
            storyTitle = await db.StoryListings.Where(s => s.StoryId == storyId)
                .Select(s => s.StoryTitle).SingleAsync();

            Notification toMember = await db.Notifications.SingleAsync(n =>
                n.RecipientUserId == memberId && n.NotificationTypeId == NotificationTypeEnum.NewGroupStory);
            toMember.RelatedEntityId.Should().Be(groupStoryId,
                "the junction row is the single most specific entity of the event");
            Notification toAuthor = await db.Notifications.SingleAsync(n =>
                n.RecipientUserId == _otherUserId && n.NotificationTypeId == NotificationTypeEnum.YourStoryAddedToGroup);
            toAuthor.RelatedEntityId.Should().Be(groupStoryId);
        }

        // Enrichment: one id yields the group (title + link) and the story (context title).
        SetActiveUser(memberId);
        NotificationDto dto = (await GetNotificationsAsync())
            .Single(n => n.NotificationTypeId == NotificationTypeEnum.NewGroupStory);
        dto.TargetTitle.Should().Be("Anchor Group");
        dto.TargetUrl.Should().Be($"/group/{groupId}");
        dto.TargetContextTitle.Should().Be(storyTitle);

        // Removing the GroupStory row leaves the notification title-less (accepted by the owner ruling).
        SetActiveUser(_userId);
        using (IServiceScope scope = Factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IGroupWriteService>().RemoveStoryAsync(groupStoryId);
        SetActiveUser(memberId);
        NotificationDto after = (await GetNotificationsAsync())
            .Single(n => n.NotificationTypeId == NotificationTypeEnum.NewGroupStory);
        after.TargetTitle.Should().BeNull();
        after.TargetUrl.Should().BeNull();
        after.TargetContextTitle.Should().BeNull();
    }

    [Fact]
    public async Task AddStory_AuthorWhoIsAlsoAMember_GetsOnlyTheMoreSpecificType()
    {
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Author Member Group" });
        int storyId = await SeedStoryAsync(authorId: _otherUserId, rating: Rating.E);
        SetActiveUser(_otherUserId);
        await JoinGroupAsync(groupId); // NotifyForNewStory = true

        SetActiveUser(_userId);
        await AddStoryAsync(new AddGroupStoryDto { GroupId = groupId, StoryId = storyId });

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        List<NotificationTypeEnum> types = await db.Notifications
            .Where(n => n.RecipientUserId == _otherUserId).Select(n => n.NotificationTypeId).ToListAsync();
        types.Should().Equal([NotificationTypeEnum.YourStoryAddedToGroup],
            "one event, one notification: the author is excluded from the 60 fan-out");
    }

    [Fact]
    public async Task AddStory_ReAddingTheSameStory_SendsNothingNew()
    {
        int memberId = await SeedUserAsync("re-add-member");
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Re-add Group" });
        int storyId = await SeedStoryAsync(authorId: _otherUserId, rating: Rating.E);
        SetActiveUser(memberId);
        await JoinGroupAsync(groupId);

        SetActiveUser(_userId);
        await AddStoryAsync(new AddGroupStoryDto { GroupId = groupId, StoryId = storyId });
        // Mark everything read so unread-dedup could not be what suppresses a second fan-out.
        using (IServiceScope scope = Factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Notifications
                .ExecuteUpdateAsync(u => u.SetProperty(n => n.IsRead, true));

        SetActiveUser(memberId);
        await AddStoryAsync(new AddGroupStoryDto { GroupId = groupId, StoryId = storyId });

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = verify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.Notifications.CountAsync()).Should().Be(2,
            "the idempotent re-add path must not re-fire the fan-out — it was a repeatable spam primitive");
    }

    [Fact]
    public async Task AddStory_AuthorlessStory_StillNotifiesMembers()
    {
        int memberId = await SeedUserAsync("authorless-member");
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Authorless Group" });
        int storyId = await SeedStoryAsync(authorId: null, rating: Rating.E);
        SetActiveUser(memberId);
        await JoinGroupAsync(groupId);

        SetActiveUser(_userId);
        await AddStoryAsync(new AddGroupStoryDto { GroupId = groupId, StoryId = storyId });

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.Notifications.AnyAsync(n => n.RecipientUserId == memberId
                && n.NotificationTypeId == NotificationTypeEnum.NewGroupStory))
            .Should().BeTrue("an authorless story used to silence the member fan-out along with type 25");
    }

    [Fact]
    public async Task AddStory_TwoDifferentStoriesWhileUnread_TwoNewGroupStoryRows()
    {
        int memberId = await SeedUserAsync("two-stories-member");
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Two Stories Group" });
        int storyA = await SeedStoryAsync(authorId: _otherUserId, rating: Rating.E);
        int storyB = await SeedStoryAsync(authorId: _otherUserId, rating: Rating.E);
        SetActiveUser(memberId);
        await JoinGroupAsync(groupId);

        SetActiveUser(_userId);
        await AddStoryAsync(new AddGroupStoryDto { GroupId = groupId, StoryId = storyA });
        await AddStoryAsync(new AddGroupStoryDto { GroupId = groupId, StoryId = storyB });

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.Notifications.CountAsync(n => n.RecipientUserId == memberId
                && n.NotificationTypeId == NotificationTypeEnum.NewGroupStory))
            .Should().Be(2, "with the group id as the anchor, the second story collapsed into the first while unread");
    }

    [Theory]
    [InlineData(StoryStatusEnum.Draft, false)]
    [InlineData(StoryStatusEnum.PendingApproval, false)]
    [InlineData(StoryStatusEnum.Rejected, false)]
    [InlineData(StoryStatusEnum.InProgress, true)]
    public async Task AddStory_AnotherUsersUnpublishedOrTakenDownStory_IsRefusedAsNotFound(StoryStatusEnum status, bool takenDown)
    {
        // The confidentiality guard (kind (g)) had no test (WU-DocCorrections). It refuses
        // a non-author; the author's own unpublished story is not pinned here.
        // The notification tests rely on this boundary: a non-author's 60 can only name a hidden
        // story that was public when it was filed.
        int memberId = await SeedUserAsync("guard-member");
        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Guard Group" });
        int storyId = await SeedStoryAsync(authorId: _otherUserId, rating: Rating.E, status: status);
        SetActiveUser(memberId);
        await JoinGroupAsync(groupId);
        if (takenDown)
        {
            using IServiceScope seed = Factory.Services.CreateScope();
            await seed.ServiceProvider.GetRequiredService<ApplicationDbContext>().Stories
                .Where(s => s.StoryId == storyId)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.IsTakenDown, true));
        }

        SetActiveUser(_userId);
        Func<Task> act = () => AddStoryAsync(new AddGroupStoryDto { GroupId = groupId, StoryId = storyId });

        await act.Should().ThrowAsync<KeyNotFoundException>("the same answer as a story that does not exist");
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.GroupStories.AnyAsync(gs => gs.StoryId == storyId)).Should().BeFalse();
        (await db.Notifications.AnyAsync(n => n.NotificationTypeId == NotificationTypeEnum.NewGroupStory
                                              || n.NotificationTypeId == NotificationTypeEnum.YourStoryAddedToGroup))
            .Should().BeFalse();
    }

    private async Task<NotificationDto[]> GetNotificationsAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<INotificationReadService>()
            .GetNotificationsAsync(1, 50);
    }

    [Fact]
    public async Task CreateGroupBlogPost_NotifiesMembers_WhenNotifyForBlogPostEnabled()
    {
        // Seed member with NotifyForNewBlogPost = true (requires direct DB seed since default is false).
        int thirdUserId = await SeedUserAsync("notif-member");

        SetActiveUser(_userId);
        int groupId = await CreateGroupAsync(new CreateGroupDto { GroupName = "Blog Notif Group" });

        // Seed thirdUser as member with NotifyForNewBlogPost = true.
        await SeedGroupMemberAsync(groupId, thirdUserId, GroupRole.Member, notifyBlogPost: true);

        await CreateGroupBlogPostAsync(new CreateGroupBlogPostDto
        {
            GroupId = groupId,
            Title   = "Notification Test Post",
            Content = "<p>Members should be notified.</p>",
            Rating  = Rating.E
        });

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        bool hasNotif = await db.Notifications
            .AnyAsync(n => n.RecipientUserId == thirdUserId
                        && n.NotificationTypeId == NotificationTypeEnum.NewGroupBlogPost);
        hasNotif.Should().BeTrue(
            "member with NotifyForNewBlogPost=true should receive NewGroupBlogPost notification");
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Private helpers — service calls
    // ─────────────────────────────────────────────────────────────────────────────

    private async Task<int> CreateGroupAsync(CreateGroupDto dto)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IGroupWriteService svc = scope.ServiceProvider.GetRequiredService<IGroupWriteService>();
        return await svc.CreateGroupAsync(dto);
    }

    private async Task UpdateGroupAsync(UpdateGroupDto dto)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IGroupWriteService svc = scope.ServiceProvider.GetRequiredService<IGroupWriteService>();
        await svc.UpdateGroupAsync(dto);
    }

    private async Task<GroupDetailDto?> GetGroupAsync(int groupId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IGroupReadService svc = scope.ServiceProvider.GetRequiredService<IGroupReadService>();
        return await svc.GetByIdAsync(groupId);
    }

    private async Task<(GroupCardDto[] Items, int TotalCount)> GetListingsAsync(int page, int pageSize)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IGroupReadService svc = scope.ServiceProvider.GetRequiredService<IGroupReadService>();
        return await svc.GetListingsAsync(page, pageSize);
    }

    private async Task JoinGroupAsync(int groupId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IGroupWriteService svc = scope.ServiceProvider.GetRequiredService<IGroupWriteService>();
        await svc.JoinAsync(groupId);
    }

    private async Task LeaveGroupAsync(int groupId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IGroupWriteService svc = scope.ServiceProvider.GetRequiredService<IGroupWriteService>();
        await svc.LeaveAsync(groupId);
    }

    private async Task AddStoryAsync(AddGroupStoryDto dto)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IGroupWriteService svc = scope.ServiceProvider.GetRequiredService<IGroupWriteService>();
        await svc.AddStoryAsync(dto);
    }

    private async Task<int> CreateFolderAsync(CreateFolderDto dto)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IGroupWriteService svc = scope.ServiceProvider.GetRequiredService<IGroupWriteService>();
        return await svc.CreateFolderAsync(dto);
    }

    private async Task DeleteFolderAsync(int folderId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IGroupWriteService svc = scope.ServiceProvider.GetRequiredService<IGroupWriteService>();
        await svc.DeleteFolderAsync(folderId);
    }

    private async Task AssignStoryToFolderAsync(int groupStoryId, int groupFolderId, int? fromFolderId = null)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IGroupWriteService svc = scope.ServiceProvider.GetRequiredService<IGroupWriteService>();
        await svc.AssignStoryToFolderAsync(groupStoryId, groupFolderId, fromFolderId);
    }

    private async Task UnassignStoryFromFolderAsync(int groupStoryId, int groupFolderId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IGroupWriteService svc = scope.ServiceProvider.GetRequiredService<IGroupWriteService>();
        await svc.UnassignStoryFromFolderAsync(groupStoryId, groupFolderId);
    }

    private async Task<long> PostGroupCommentAsync(PostGroupCommentDto dto)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ICommentWriteService svc = scope.ServiceProvider.GetRequiredService<ICommentWriteService>();
        return await svc.PostGroupCommentAsync(dto);
    }

    private async Task<CommentPageDto> GetGroupCommentsAsync(int groupId, int page, int pageSize)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ICommentReadService svc = scope.ServiceProvider.GetRequiredService<ICommentReadService>();
        return await svc.GetGroupCommentsAsync(groupId, page, pageSize);
    }

    private async Task<int> CreateGroupBlogPostAsync(CreateGroupBlogPostDto dto)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IBlogPostWriteService svc = scope.ServiceProvider.GetRequiredService<IBlogPostWriteService>();
        return await svc.CreateGroupBlogPostAsync(dto);
    }

    private async Task<(BlogPostListingDto[] Items, int TotalCount)> GetGroupBlogPostsAsync(
        int groupId, int page, int pageSize)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IBlogPostReadService svc = scope.ServiceProvider.GetRequiredService<IBlogPostReadService>();
        return await svc.GetByGroupAsync(groupId, page, pageSize);
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Inline seed helpers — group-specific FK parents
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Seeds a <see cref="GroupMember"/> row directly via <see cref="ApplicationDbContext"/> so
    /// tests can control <c>NotifyForNewBlogPost</c> (which defaults to <c>false</c> on the entity
    /// and is not exposed via <see cref="IGroupWriteService.JoinAsync"/>). The group must exist.
    /// </summary>
    private async Task SeedGroupMemberAsync(
        int groupId, int userId, GroupRole role, bool notifyBlogPost = false)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        bool alreadyMember = await db.GroupMembers.AnyAsync(m => m.GroupId == groupId && m.UserId == userId);
        if (!alreadyMember)
        {
            db.GroupMembers.Add(new GroupMember
            {
                GroupId              = groupId,
                UserId               = userId,
                Role                 = role,
                NotifyForNewBlogPost = notifyBlogPost,
                NotifyForNewStory    = false,
                DateJoined           = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }
    }
}
