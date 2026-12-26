using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// In-memory stand-in for <see cref="IUserStoryInteractionWriteService"/> used by
/// <see cref="UserStoryInteractionPanelTests"/>. Records each SetUserStoryInteractionStateAsync call so tests
/// can assert what the debounce flush dispatched without needing a host or database.
/// </summary>
public class FakeUserStoryInteractionWriteService : IUserStoryInteractionWriteService
{
    public List<(int StoryId, UserStoryInteractionStateUpdate Update)> SetStateCalls { get; } = [];

    /// <summary>Set to make every flush throw — the server refused the write (error-path tests).</summary>
    public Exception? SetStateThrows { get; set; }

    /// <summary>What the next flushes answer, in turn; once empty, <see cref="SetStateThrows"/> decides.</summary>
    public Queue<Task> SetStateWrites { get; } = new();

    public Task SetUserStoryInteractionStateAsync(int storyId, UserStoryInteractionStateUpdate update)
    {
        SetStateCalls.Add((storyId, update));
        if (SetStateWrites.TryDequeue(out Task? write)) return write;
        return SetStateThrows is { } ex ? Task.FromException(ex) : Task.CompletedTask;
    }

    // Read methods — serve whatever a test seeds into States (empty by default, so the panel render
    // tests see all-false). Hosts that batch-load state (the Spotlight display) or re-read it after a
    // recommendation card's Read It Later read through here.
    public Dictionary<int, UserStoryInteractionStateDto> States { get; } = [];
    public List<IReadOnlyList<int>> GetStatesCalls { get; } = [];

    /// <summary>Set to make both mark reads throw — a WASM tab whose session expired after the page
    /// loaded.</summary>
    public Exception? ReadThrows { get; set; }

    /// <summary>What the next single-story reads wait for, in turn; once empty, they answer at once.</summary>
    public Queue<Task> StateReads { get; } = new();

    public async Task<UserStoryInteractionStateDto> GetStateAsync(int storyId)
    {
        if (StateReads.TryDequeue(out Task? read)) await read;
        if (ReadThrows is { } ex) throw ex;
        return States.GetValueOrDefault(storyId) ?? UserStoryInteractionStateDto.AllFalse(storyId);
    }

    public Task<IReadOnlyDictionary<int, UserStoryInteractionStateDto>> GetStatesByStoryIdsAsync(
        IReadOnlyList<int> storyIds)
    {
        GetStatesCalls.Add(storyIds);
        if (ReadThrows is { } ex) return Task.FromException<IReadOnlyDictionary<int, UserStoryInteractionStateDto>>(ex);
        return Task.FromResult<IReadOnlyDictionary<int, UserStoryInteractionStateDto>>(
            storyIds.Where(States.ContainsKey).ToDictionary(id => id, id => States[id]));
    }

    public Task<IReadOnlyList<int>> GetBookshelfStoryIdsAsync(BookshelfTab tab) =>
        Task.FromResult<IReadOnlyList<int>>([]);

    public Task<IReadOnlyList<int>> GetFavoriteStoryIdsAsync(int userId) =>
        Task.FromResult<IReadOnlyList<int>>([]);

    // (storyId, direct-link recommendation id) — the second half is the ?rec= attribution carrier
    // (owner ruling), null when the reader arrived without one.
    public List<(int StoryId, int? RecommendationId)> MarkStartedCalls { get; } = [];
    public Task MarkStartedAsync(int storyId, int? attributedRecommendationId = null)
    {
        MarkStartedCalls.Add((storyId, attributedRecommendationId));
        return Task.CompletedTask;
    }

    public List<int> ReadItLaterFromRecommendationCalls { get; } = [];
    /// <summary>Set to make the next card Read It Later throw (error-path tests).</summary>
    public Exception? ReadItLaterFromRecommendationThrows { get; set; }
    public Task SetReadItLaterFromRecommendationAsync(int recommendationId)
    {
        if (ReadItLaterFromRecommendationThrows is { } ex) return Task.FromException(ex);
        ReadItLaterFromRecommendationCalls.Add(recommendationId);
        return Task.CompletedTask;
    }

    public List<(int StoryId, int ChapterId)> MarkCompletedCalls { get; } = [];
    /// <summary>False: a later chapter has been published since the page was read.</summary>
    public bool MarkCompletedAnswers { get; set; } = true;
    public Task<bool> MarkCompletedAsync(int storyId, int chapterId)
    {
        MarkCompletedCalls.Add((storyId, chapterId));
        return Task.FromResult(MarkCompletedAnswers);
    }
}
