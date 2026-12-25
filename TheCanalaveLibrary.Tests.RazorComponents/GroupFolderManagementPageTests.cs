using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="GroupFolderManagementPage"/> (WU-GroupsL5, 2026-07-24) —
/// the deferred group folder-management page, the only UI consumer of
/// <see cref="IGroupWriteService"/>'s four folder-write methods
/// (<c>CreateFolderAsync</c>/<c>RenameFolderAsync</c>/<c>DeleteFolderAsync</c>/<c>SwapFoldersAsync</c>).
/// Pins: the admin gate, folder-write dispatch shapes (incl. nested creation), the two-step delete
/// guard, and the pair a move names + boundary-disabled state. Semantic output and service-call
/// correctness only — no CSS class assertions (testing.md §"What belongs in RazorComponents").
/// Tier: RazorComponents (bUnit, no host or DB).
/// </summary>
public class GroupFolderManagementPageTests : BunitContext
{
    private const int TestGroupId = 7;
    private readonly FakeGroupWriteService _fakeService = new();

    public GroupFolderManagementPageTests()
    {
        Services.AddScoped<IGroupWriteService>(_ => _fakeService);

        // AuthorizeView needs bUnit's authorization test double, not a bare cascaded
        // AuthenticationState (SeriesCreateEditPageTests, AccountStatusBannerTests — same pattern).
        // The page never resolves its own user id (see the page's "no AuthState cascade" note), so
        // no claims are needed — admin/non-admin is driven entirely by FakeGroupWriteService.Role.
        this.AddAuthorization().SetAuthorized("some-user");
    }

    private static GroupDetailDto NewGroupDetail(IReadOnlyList<GroupFolderDto> folderTree) => new(
        TestGroupId, "Test Group", "A description.", GroupAudienceType.Standard, Rating.M,
        CreatorId: 1, CreatorDisplayName: "Creator", MemberCount: 3,
        DateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        FolderTree: folderTree, Stories: [], AdminCount: 1);

    private static GroupFolderDto NewFolder(int id, string name, int sortOrder, Rating rating = Rating.M,
        int? parentId = null, IReadOnlyList<GroupFolderDto>? children = null) =>
        new(id, TestGroupId, parentId, name, rating, sortOrder, Stories: [], children ?? []);

    // ── Admin gate ───────────────────────────────────────────────────────────────

    [Fact]
    public void Admin_SeesFolderTreeAndCreateForm()
    {
        _fakeService.Role = GroupRole.Admin;
        _fakeService.GroupDetail = NewGroupDetail([
            NewFolder(1, "Alpha", 0),
            NewFolder(2, "Beta", 1),
            NewFolder(3, "Gamma", 2),
        ]);

        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));

        cut.FindAll("li").Should().HaveCount(3, "one row per top-level folder");
        cut.Find("#new-folder-name").Should().NotBeNull("admins get the create form");
        cut.Markup.Should().NotContain("must be an admin");
    }

    [Theory]
    [InlineData(GroupRole.Member)]
    [InlineData(null)]
    public void NonAdmin_IsGated_NoCreateFormOrTree(GroupRole? role)
    {
        _fakeService.Role = role;
        _fakeService.GroupDetail = NewGroupDetail([NewFolder(1, "Alpha", 0)]);

        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));

        cut.Markup.Should().Contain("must be an admin",
            "a non-admin (member or non-member) must see the forbidden message");
        cut.FindAll("#new-folder-name").Should().BeEmpty("non-admins never see the create form");
        cut.FindAll("li").Should().BeEmpty("non-admins never see the folder tree");
    }

    // ── Create ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Create_RootFolder_DispatchesCorrectDto()
    {
        _fakeService.Role = GroupRole.Admin;
        _fakeService.GroupDetail = NewGroupDetail([NewFolder(1, "Existing", 0)]);

        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));

        cut.Find("#new-folder-name").Input("New Folder");
        cut.Find("#new-folder-rating").Change("T");
        cut.FindButton("Create Folder").Click();

        cut.WaitForState(() => _fakeService.CreateFolderCalls.Count > 0, TimeSpan.FromSeconds(2));

        CreateFolderDto dto = _fakeService.CreateFolderCalls.Single();
        dto.GroupId.Should().Be(TestGroupId);
        dto.Name.Should().Be("New Folder");
        dto.MaxRating.Should().Be(Rating.T);
        dto.ParentFolderId.Should().BeNull("no parent selected ⇒ root folder");    }

    [Fact]
    public async Task Create_WithParentSelected_DispatchesNestedDto()
    {
        _fakeService.Role = GroupRole.Admin;
        _fakeService.GroupDetail = NewGroupDetail([NewFolder(1, "Parent", 0)]);

        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));

        cut.Find("#new-folder-name").Input("Child");
        cut.Find("#new-folder-parent").Change("1");
        cut.FindButton("Create Folder").Click();

        cut.WaitForState(() => _fakeService.CreateFolderCalls.Count > 0, TimeSpan.FromSeconds(2));

        CreateFolderDto dto = _fakeService.CreateFolderCalls.Single();
        dto.ParentFolderId.Should().Be(1, "the selected parent must be carried through");    }

    [Fact]
    public async Task Create_ValidationFailure_SurfacesViaInlineAlert()
    {
        _fakeService.Role = GroupRole.Admin;
        _fakeService.GroupDetail = NewGroupDetail([]);
        _fakeService.CreateFolderException = new GroupValidationException(["Name taken"]);

        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));

        cut.Find("#new-folder-name").Input("Dup");
        cut.FindButton("Create Folder").Click();

        cut.WaitForState(() => cut.Markup.Contains("Name taken"), TimeSpan.FromSeconds(2));

        cut.Find("[role='alert']").TextContent.Should().Contain("Name taken");
    }

    // ── Rename ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Rename_DispatchesCorrectIdAndName()
    {
        _fakeService.Role = GroupRole.Admin;
        _fakeService.GroupDetail = NewGroupDetail([NewFolder(1, "Old Name", 0)]);

        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));

        cut.FindButton("Rename").Click();
        IElement renameInput = cut.Find("input[aria-label='Rename Old Name']");
        renameInput.Input("New Name");
        cut.FindButton("Save").Click();

        cut.WaitForState(() => _fakeService.RenameFolderCalls.Count > 0, TimeSpan.FromSeconds(2));

        (int folderId, string newName) = _fakeService.RenameFolderCalls.Single();
        folderId.Should().Be(1);
        newName.Should().Be("New Name");
    }

    // ── Delete (two-step) ────────────────────────────────────────────────────────

    [Fact]
    public void DeleteTrigger_OpensConfirmDialog_WithoutCallingService()
    {
        _fakeService.Role = GroupRole.Admin;
        _fakeService.GroupDetail = NewGroupDetail([NewFolder(1, "Doomed", 0)]);

        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));

        cut.FindButton("Delete").Click();

        _fakeService.DeleteFolderCalls.Should().BeEmpty(
            "the trash button must only open the confirm dialog, never delete directly");
        cut.Markup.Should().Contain("Delete folder?", "the confirm dialog must be open");
        cut.Markup.Should().Contain("Doomed", "the dialog names the folder being deleted");
    }

    [Fact]
    public async Task DeleteConfirmed_CallsDeleteFolderAsync()
    {
        _fakeService.Role = GroupRole.Admin;
        _fakeService.GroupDetail = NewGroupDetail([NewFolder(1, "Doomed", 0)]);

        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));

        cut.FindButton("Delete").Click();
        cut.FindButton("Delete folder").Click();

        cut.WaitForState(() => _fakeService.DeleteFolderCalls.Count > 0, TimeSpan.FromSeconds(2));

        _fakeService.DeleteFolderCalls.Should().ContainSingle().Which.Should().Be(1);
    }

    // ── Folder integrity refusals (WU-SchemaHardening) ───────────────────────────

    [Fact]
    public void DeleteDialog_SaysSubFoldersMoveToTheTopLevel()
    {
        _fakeService.Role = GroupRole.Admin;
        _fakeService.GroupDetail = NewGroupDetail([
            NewFolder(1, "Parent", 0, children: [NewFolder(2, "Child", 0, parentId: 1)]),
        ]);

        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));

        cut.FindButton("Delete").Click();

        cut.Markup.Should().Contain("Any sub-folders move to the top level.",
            "a delete no longer takes the sub-folders out of sight; the admin is told where they go");
    }

    [Fact]
    public async Task DeleteConfirmed_ValidationFailure_SurfacesViaInlineAlert()
    {
        // The service refuses a delete whose sub-folder would duplicate a top-level name and deletes
        // nothing. Its message must reach the admin, not the generic "unexpected error".
        const string refusal = "Can't delete \"Parent\": its sub-folder \"Child\" would move to the top level, " +
                               "where a folder named \"Child\" already exists. Rename one of them first.";
        _fakeService.Role = GroupRole.Admin;
        _fakeService.GroupDetail = NewGroupDetail([NewFolder(1, "Parent", 0)]);
        _fakeService.DeleteFolderException = new GroupValidationException([refusal]);

        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));

        cut.FindButton("Delete").Click();
        cut.FindButton("Delete folder").Click();

        cut.WaitForState(() => cut.FindAll("[role='alert']").Count > 0, TimeSpan.FromSeconds(2));

        string alert = cut.Find("[role='alert']").TextContent;
        alert.Should().Contain("would move to the top level");
        alert.Should().NotContain("unexpected error");
    }

    [Fact]
    public async Task Create_ParentGone_ShowsNotFoundMessage_AndReloadsTheTree()
    {
        // Another admin deleted the chosen parent after this page loaded: the server answers 404.
        _fakeService.Role = GroupRole.Admin;
        _fakeService.GroupDetail = NewGroupDetail([NewFolder(1, "Gone Soon", 0)]);
        _fakeService.CreateFolderException = new KeyNotFoundException("Folder 1 not found.");

        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));
        int loadsBefore = _fakeService.GetByIdCalls;

        cut.Find("#new-folder-name").Input("Child");
        cut.Find("#new-folder-parent").Change("1");
        _fakeService.GroupDetail = NewGroupDetail([]); // the parent is gone server-side
        cut.FindButton("Create Folder").Click();

        cut.WaitForState(() => cut.FindAll("[role='alert']").Count > 0, TimeSpan.FromSeconds(2));

        cut.Find("[role='alert']").TextContent.Should().Contain("That parent folder no longer exists.");
        _fakeService.GetByIdCalls.Should().BeGreaterThan(loadsBefore,
            "the refusal means the tree moved under the page, so it reloads (error-handling.md)");
        cut.Markup.Should().Contain("No folders yet.", "the reloaded tree no longer shows the deleted parent");
    }

    [Fact]
    public async Task DeleteConfirmed_FolderAlreadyGone_KeepsTheMessage_AndReloadsTheTree()
    {
        _fakeService.Role = GroupRole.Admin;
        _fakeService.GroupDetail = NewGroupDetail([NewFolder(1, "Doomed", 0)]);
        _fakeService.DeleteFolderException = new KeyNotFoundException("Folder 1 not found.");

        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));

        cut.FindButton("Delete").Click();
        _fakeService.GroupDetail = NewGroupDetail([]); // another tab deleted it first
        cut.FindButton("Delete folder").Click();

        cut.WaitForState(() => cut.FindAll("[role='alert']").Count > 0, TimeSpan.FromSeconds(2));

        cut.Find("[role='alert']").TextContent.Should().Contain("That folder no longer exists.");
        cut.Markup.Should().Contain("No folders yet.", "the stale row is gone after the reload");
    }

    [Fact]
    public void Rename_FolderGone_KeepsTheMessage_ClosesTheEditor_AndReloadsTheTree()
    {
        // The reload still returns the folder (a read that lags the write, or a failed reload leaving
        // the old tree up), so the closed editor is observable on its own, apart from the reload.
        _fakeService.Role = GroupRole.Admin;
        _fakeService.GroupDetail = NewGroupDetail([NewFolder(1, "Old Name", 0)]);
        _fakeService.RenameFolderException = new KeyNotFoundException("Folder 1 not found.");

        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));
        int loadsBefore = _fakeService.GetByIdCalls;

        cut.FindButton("Rename").Click();
        cut.Find("input[aria-label='Rename Old Name']").Input("New Name");
        cut.FindButton("Save").Click();

        cut.WaitForState(() => cut.FindAll("[role='alert']").Count > 0, TimeSpan.FromSeconds(2));

        cut.Find("[role='alert']").TextContent.Should().Contain("That folder no longer exists.");
        _fakeService.GetByIdCalls.Should().BeGreaterThan(loadsBefore,
            "the refusal means the tree moved under the page, so it reloads (error-handling.md)");
        cut.FindAll("input[aria-label='Rename Old Name']").Should().BeEmpty(
            "the editor for a folder that no longer exists closes");
    }

    [Theory]
    [InlineData(true, "That folder no longer exists.")]
    [InlineData(false, "The folders were changed.")] // the server's refusal of a pair that no longer stands so
    public void Move_FolderGoneOrMovedMeanwhile_KeepsTheMessage_AndReloadsTheTree(bool gone, string shown)
    {
        _fakeService.Role = GroupRole.Admin;
        _fakeService.GroupDetail = NewGroupDetail([
            NewFolder(1, "First", 0),
            NewFolder(2, "Second", 1),
        ]);
        _fakeService.SwapFoldersException = gone
            ? new KeyNotFoundException("Folder 1 not found.") : new GroupValidationException([shown]);

        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));
        int loadsBefore = _fakeService.GetByIdCalls;

        _fakeService.GroupDetail = NewGroupDetail([NewFolder(2, "Second", 1)]); // another admin deleted "First"
        cut.Find("[aria-label='Move First down']").Click();

        cut.WaitForState(() => cut.FindAll("[role='alert']").Count > 0, TimeSpan.FromSeconds(2));

        cut.Find("[role='alert']").TextContent.Should().Contain(shown);
        _fakeService.GetByIdCalls.Should().BeGreaterThan(loadsBefore,
            "the refusal means the tree moved under the page, so it reloads (error-handling.md)");
        cut.FindAll("[aria-label='Move First down']").Should().BeEmpty("the stale row is gone after the reload");
    }

    [Theory]
    [InlineData(Rating.M, Rating.T)]
    [InlineData(Rating.E, Rating.E)] // lowered in another tab, below what was picked
    public void TheRatingPickedForANewFolder_OutlastsAnotherFoldersRename_WhereTheGroupStillAllowsIt(Rating groupMax, Rating kept)
    {
        _fakeService.Role = GroupRole.Admin;
        _fakeService.GroupDetail = NewGroupDetail([NewFolder(1, "Old Name", 0)]);
        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));
        cut.Find("#new-folder-name").Input("Mild");
        cut.Find("#new-folder-rating").Change("T");

        _fakeService.GroupDetail = _fakeService.GroupDetail with { MaxContentRating = groupMax };
        cut.FindButton("Rename").Click();
        cut.FindButton("Save").Click();
        cut.FindButton("Create Folder").Click();

        _fakeService.CreateFolderCalls.Should().ContainSingle().Which.MaxRating.Should().Be(kept);
        cut.Find("#new-folder-rating").GetAttribute("value").Should().Be(groupMax.ToString(), "the next new folder starts at the group's");
    }

    [Theory]
    [InlineData(1, null)]
    [InlineData(2, 1)]
    public void TheParentPickedForANewFolder_OutlastsAnotherFoldersDelete_AndGoesWithItsOwn(int deleted, int? kept)
    {
        _fakeService.Role = GroupRole.Admin;
        GroupFolderDto[] folders = [NewFolder(1, "Mild", 0), NewFolder(2, "Other", 1)];
        _fakeService.GroupDetail = NewGroupDetail(folders);
        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));
        cut.Find("#new-folder-name").Input("Second");
        cut.Find("#new-folder-parent").Change("1");

        _fakeService.GroupDetail = NewGroupDetail([.. folders.Where(f => f.GroupFolderId != deleted)]);
        cut.FindAll("button").Where(b => b.TextContent.Trim() == "Delete").ElementAt(deleted - 1).Click();
        cut.FindButton("Delete folder").Click();
        cut.FindButton("Create Folder").Click();

        _fakeService.CreateFolderCalls.Should().ContainSingle().Which.ParentFolderId.Should().Be(kept);
    }

    [Fact]
    public void Create_RefusedForARatingTheGroupNoLongerAllows_OffersThoseItAllows_AndKeepsTheName()
    {
        _fakeService.Role = GroupRole.Admin;
        _fakeService.GroupDetail = NewGroupDetail([]);
        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));
        cut.Find("#new-folder-name").Input("Mild");
        _fakeService.GroupDetail = _fakeService.GroupDetail with { MaxContentRating = Rating.T };
        _fakeService.CreateFolderException = new GroupValidationException(["Too high"]);

        cut.FindButton("Create Folder").Click();

        cut.Markup.Should().Contain("Too high");
        cut.FindAll("#new-folder-rating option").Select(o => o.GetAttribute("value")).Should().Equal("E", "T");
        _fakeService.CreateFolderException = null;
        cut.FindButton("Create Folder").Click();
        CreateFolderDto dto = _fakeService.CreateFolderCalls.Last();
        (dto.Name, dto.MaxRating).Should().Be(("Mild", Rating.T));
    }

    // ── Reorder ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Move Second up", 1, 2)]
    [InlineData("Move Second down", 2, 3)]
    public void Move_NamesThePairThatChangesPlaces_UpperFirst(string button, int upper, int lower)
    {
        _fakeService.Role = GroupRole.Admin;
        _fakeService.GroupDetail = NewGroupDetail([
            NewFolder(1, "First", 0),
            NewFolder(2, "Second", 1),
            NewFolder(3, "Third", 2),
        ]);

        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));

        cut.Find($"[aria-label='{button}']").Click();

        cut.WaitForState(() => _fakeService.SwapFoldersCalls.Count > 0, TimeSpan.FromSeconds(2));

        _fakeService.SwapFoldersCalls.Should().Equal((upper, lower));
    }

    [Fact]
    public void BoundarySiblings_HaveCorrectMoveButtonsDisabled()
    {
        _fakeService.Role = GroupRole.Admin;
        _fakeService.GroupDetail = NewGroupDetail([
            NewFolder(1, "First", 0),
            NewFolder(2, "Second", 1),
        ]);

        IRenderedComponent<GroupFolderManagementPage> cut = Render<GroupFolderManagementPage>(p => p
            .Add(c => c.GroupId, TestGroupId));

        cut.Find("[aria-label='Move First up']").HasAttribute("disabled").Should().BeTrue(
            "the first sibling cannot move further up");
        cut.Find("[aria-label='Move First down']").HasAttribute("disabled").Should().BeFalse();
        cut.Find("[aria-label='Move Second up']").HasAttribute("disabled").Should().BeFalse();
        cut.Find("[aria-label='Move Second down']").HasAttribute("disabled").Should().BeTrue(
            "the last sibling cannot move further down");
    }
}

// ── Fakes ────────────────────────────────────────────────────────────────────────────────────

internal sealed class FakeGroupWriteService : IGroupWriteService
{
    public GroupDetailDto? GroupDetail { get; set; }
    public GroupRole? Role { get; set; }
    public Exception? CreateFolderException { get; set; }
    public Exception? RenameFolderException { get; set; }
    public Exception? DeleteFolderException { get; set; }
    public Exception? SwapFoldersException { get; set; }
    public int GetByIdCalls { get; private set; }

    // Group-page leave and the admin-less rescue panel (WU-UserDeletion, owner ruling).
    public GroupMemberDto[] Members { get; set; } = [];
    public int? MembersTotal { get; set; }
    public int GetMembersCalls { get; private set; }
    public int LeaveCalls { get; private set; }

    public List<CreateFolderDto> CreateFolderCalls { get; } = [];
    public List<(int FolderId, string NewName)> RenameFolderCalls { get; } = [];
    public List<int> DeleteFolderCalls { get; } = [];
    public List<(int UpperFolderId, int LowerFolderId)> SwapFoldersCalls { get; } = [];
    public List<int> RemoveStoryCalls { get; } = [];
    public List<(int GroupStoryId, int GroupFolderId, int? FromFolderId)> AssignStoryToFolderCalls { get; } = [];
    public List<(int GroupStoryId, int GroupFolderId)> UnassignStoryFromFolderCalls { get; } = [];

    // ── Reads (stubbed — not exercised by this page beyond GetByIdAsync/GetCurrentUserRoleAsync) ──

    public Task<(GroupCardDto[] Items, int TotalCount)> GetListingsAsync(int page, int pageSize) =>
        Task.FromResult((Array.Empty<GroupCardDto>(), 0));

    /// <summary>When set, the group read throws it (GroupPage's reload after a refusal).</summary>
    public Exception? GetByIdException { get; set; }

    public Task<GroupDetailDto?> GetByIdAsync(int groupId)
    {
        GetByIdCalls++;
        return GetByIdException is null ? Task.FromResult(GroupDetail) : Task.FromException<GroupDetailDto?>(GetByIdException);
    }

    public Task<GatedMetadataDto?> GetGroupGateAsync(int groupId) => Task.FromResult<GatedMetadataDto?>(null);

    public Task<GroupRole?> GetCurrentUserRoleAsync(int groupId) => Task.FromResult(Role);

    public Task<(GroupMemberDto[] Members, int TotalCount)> GetMembersAsync(int groupId, int page, int pageSize)
    {
        GetMembersCalls++;
        return Task.FromResult((Members, MembersTotal ?? Members.Length));
    }

    // ── Writes not exercised by this page ─────────────────────────────────────────

    public Task<int> CreateGroupAsync(CreateGroupDto dto) => Task.FromResult(0);
    public Task UpdateGroupAsync(UpdateGroupDto dto) => Task.CompletedTask;
    /// <summary>GroupPage's inline refusals (WU-TrackerFixes): thrown by JoinAsync / AddStoryAsync / RemoveStoryAsync when set.</summary>
    public Exception? JoinException { get; set; }
    public Exception? AddStoryException { get; set; }
    public Exception? RemoveStoryException { get; set; }
    /// <summary>GroupPage's file and folder-tree refusals (WU-TrackerFixes review fixes).</summary>
    public Exception? AssignStoryException { get; set; }
    public Exception? UnassignStoryException { get; set; }

    public Task JoinAsync(int groupId) => JoinException is null ? Task.CompletedTask : throw JoinException;
    public Task LeaveAsync(int groupId)
    {
        LeaveCalls++;
        return Task.CompletedTask;
    }
    public Task AddStoryAsync(AddGroupStoryDto dto) => AddStoryException is null ? Task.CompletedTask : throw AddStoryException;

    public Task RemoveStoryAsync(int groupStoryId)
    {
        RemoveStoryCalls.Add(groupStoryId);
        return RemoveStoryException is null ? Task.CompletedTask : throw RemoveStoryException;
    }

    public Task AssignStoryToFolderAsync(int groupStoryId, int groupFolderId, int? fromFolderId = null)
    {
        AssignStoryToFolderCalls.Add((groupStoryId, groupFolderId, fromFolderId));
        return AssignStoryException is null ? Task.CompletedTask : throw AssignStoryException;
    }

    public Task UnassignStoryFromFolderAsync(int groupStoryId, int groupFolderId)
    {
        UnassignStoryFromFolderCalls.Add((groupStoryId, groupFolderId));
        return UnassignStoryException is null ? Task.CompletedTask : throw UnassignStoryException;
    }

    // ── Folder writes (what this page actually exercises) ────────────────────────

    public Task<int> CreateFolderAsync(CreateFolderDto dto)
    {
        if (CreateFolderException is not null) throw CreateFolderException;
        CreateFolderCalls.Add(dto);
        return Task.FromResult(99);
    }

    public Task RenameFolderAsync(int groupFolderId, string newName)
    {
        if (RenameFolderException is not null) throw RenameFolderException;
        RenameFolderCalls.Add((groupFolderId, newName));
        return Task.CompletedTask;
    }

    public Task DeleteFolderAsync(int groupFolderId)
    {
        if (DeleteFolderException is not null) throw DeleteFolderException;
        DeleteFolderCalls.Add(groupFolderId);
        return Task.CompletedTask;
    }

    public Task SwapFoldersAsync(int upperFolderId, int lowerFolderId)
    {
        if (SwapFoldersException is not null) throw SwapFoldersException;
        SwapFoldersCalls.Add((upperFolderId, lowerFolderId));
        return Task.CompletedTask;
    }
}
