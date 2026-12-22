using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Recording fake for <see cref="ICustomListWriteService"/> (WU-CustomLists) — mirrors
/// <c>FakeSavedTagSelectionWriteService</c>'s shape: records the last call of the methods tests
/// check, returns configurable canned data, and throws a configurable exception for
/// validation-error test paths.
/// </summary>
internal sealed class FakeCustomListWriteService : ICustomListWriteService
{
    // ── Canned read data ──────────────────────────────────────────────────────
    public CustomListDetailDto? Detail { get; set; }
    public List<CustomListMembershipDto> Memberships { get; set; } = [];

    /// <summary>Refuse every GetMyListMembershipsAsync call, if set.</summary>
    public Exception? MembershipsFailure { get; set; }

    // ── Recorded calls ────────────────────────────────────────────────────────
    public (string ListName, bool IsPublic)? LastCreateCall { get; private set; }
    public (int ListId, int StoryId)? LastAddCall { get; private set; }
    public (int ListId, int StoryId)? LastRemoveCall { get; private set; }
    public int NextId { get; set; } = 1;

    /// <summary>Throw this on the next CreateListAsync call, if set (validation-error test path).</summary>
    public Exception? ThrowOnCreate { get; set; }

    // ── Reads ─────────────────────────────────────────────────────────────────

    public Task<List<CustomListSummaryDto>> GetMyListsAsync() => Task.FromResult(new List<CustomListSummaryDto>());

    /// <summary>Yield before answering the detail read, as a real read does (render-order tests).</summary>
    public bool DetailYields { get; set; }

    public async Task<CustomListDetailDto?> GetListDetailAsync(int listId)
    {
        if (DetailYields) await Task.Yield();
        return Detail;
    }

    public Task<IReadOnlyList<int>> GetListStoryIdsAsync(int listId, CustomListSortEnum sort) =>
        Task.FromResult<IReadOnlyList<int>>([]);

    public Task<IReadOnlyList<GatedMetadataDto>> GetListHiddenMatureAsync(int listId) =>
        Task.FromResult<IReadOnlyList<GatedMetadataDto>>([]);

    public Task<List<CustomListSummaryDto>> GetPublicListsByUserAsync(int userId) =>
        Task.FromResult(new List<CustomListSummaryDto>());

    public Task<List<CustomListMembershipDto>> GetMyListMembershipsAsync(int storyId) =>
        MembershipsFailure is null
            ? Task.FromResult(Memberships)
            : Task.FromException<List<CustomListMembershipDto>>(MembershipsFailure);

    // ── Writes ────────────────────────────────────────────────────────────────

    public Task<int> CreateListAsync(string listName, bool isPublic)
    {
        if (ThrowOnCreate is not null) throw ThrowOnCreate;
        LastCreateCall = (listName, isPublic);
        return Task.FromResult(NextId);
    }

    public Task RenameListAsync(int listId, string newListName) => Task.CompletedTask;

    public Task SetListVisibilityAsync(int listId, bool isPublic) => Task.CompletedTask;

    public Task DeleteListAsync(int listId) => Task.CompletedTask;

    /// <summary>What an AddStoryAsync call answers: a refusal, or a task the test holds back.</summary>
    public Task AddAnswer { get; set; } = Task.CompletedTask;

    public Task AddStoryAsync(int listId, int storyId)
    {
        LastAddCall = (listId, storyId);
        return AddAnswer;
    }

    public Task RemoveStoryAsync(int listId, int storyId)
    {
        LastRemoveCall = (listId, storyId);
        return Task.CompletedTask;
    }

    public Task<int> CloneListAsync(int sourceListId) => Task.FromResult(NextId);
}
