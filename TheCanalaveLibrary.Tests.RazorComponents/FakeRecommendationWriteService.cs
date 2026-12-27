using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// In-memory stand-in for <see cref="IRecommendationWriteService"/> used by
/// <see cref="RecommendationSectionTests"/> and related render tests. Records the calls tests
/// assert on, without needing a host or database.
/// </summary>
public class FakeRecommendationWriteService : IRecommendationWriteService
{
    // ── Read tracking ─────────────────────────────────────────────────────────────

    private List<RecommendationDto> _getForStoryResult = [];

    public void SetGetForStoryResult(List<RecommendationDto> result) => _getForStoryResult = result;

    public List<int> GetForStoryCalls { get; } = [];
    public Exception? GetForStoryThrows { get; set; }

    public Task<List<RecommendationDto>> GetForStoryAsync(int storyId)
    {
        GetForStoryCalls.Add(storyId);
        return GetForStoryThrows is null
            ? Task.FromResult(_getForStoryResult)
            : Task.FromException<List<RecommendationDto>>(GetForStoryThrows);
    }

    public Task<RecommendationDto?> GetByIdAsync(int recommendationId)
        => Task.FromResult(_getForStoryResult.FirstOrDefault(r => r.RecommendationId == recommendationId));

    public Task<IReadOnlyList<int>> GetRecommendedStoryIdsAsync() =>
        Task.FromResult<IReadOnlyList<int>>([]);

    public Task<IReadOnlyList<int>> GetHiddenGemStoryIdsAsync() =>
        Task.FromResult<IReadOnlyList<int>>([]);

    private RecommendationDto? _helpfulPrompt;
    public void SetHelpfulPrompt(RecommendationDto? prompt) => _helpfulPrompt = prompt;
    public List<int> GetHelpfulPromptCalls { get; } = [];
    public Task<RecommendationDto?> GetHelpfulPromptAsync(int storyId)
    {
        GetHelpfulPromptCalls.Add(storyId);
        return Task.FromResult(_helpfulPrompt);
    }

    public Task<IReadOnlyList<int>> GetRecommendedStoryIdsByUserAsync(int userId) =>
        Task.FromResult<IReadOnlyList<int>>([]);

    public Task<List<RecommendationDto>> GetMyRecommendationsNeedingAttentionAsync() =>
        Task.FromResult(new List<RecommendationDto>());

    // ── Write tracking ────────────────────────────────────────────────────────────

    public List<UpdateRecommendationDto> EditCalls { get; } = [];
    public List<int> DeleteCalls { get; } = [];
    public List<(int Id, bool IsLiked)> SetLikeCalls { get; } = [];
    public List<(int Id, bool IsHiddenGem)> SetHiddenGemCalls { get; } = [];
    public List<int> RecordSuccessCalls { get; } = [];
    public List<int> DismissHelpfulPromptCalls { get; } = [];
    public List<(int Id, string Note, string BodyShown)> RequestRevisionCalls { get; } = [];
    public List<(int Id, string BodyShown)> RemoveCalls { get; } = [];
    public List<int> UnblockCalls { get; } = [];

    private LikeResultDto _likeResult = new(0, false);

    public void SetLikeResult(LikeResultDto result) => _likeResult = result;

    /// <summary>What <see cref="SetLikeAsync"/> answers in place of the set result: pending to hold it, faulted to refuse it.</summary>
    public Task<LikeResultDto>? LikeWrite { get; set; }

    /// <summary>What <see cref="SetHiddenGemAsync"/> answers when set: pending to hold it.</summary>
    public Task? HiddenGemWrite { get; set; }

    public Exception? SubmitThrows { get; set; }
    public Exception? EditThrows { get; set; }
    public Exception? SetHiddenGemThrows { get; set; }
    public Exception? RequestRevisionThrows { get; set; }
    public Exception? RemoveThrows { get; set; }
    public Exception? UnblockThrows { get; set; }

    public Task<int> SubmitAsync(RecommendationSubmitDto dto) =>
        SubmitThrows is null ? Task.FromResult(1) : Task.FromException<int>(SubmitThrows);

    public Task EditAsync(UpdateRecommendationDto dto)
    {
        EditCalls.Add(dto);
        return EditThrows is null ? Task.CompletedTask : Task.FromException(EditThrows);
    }

    public Task DeleteAsync(int recommendationId)
    {
        DeleteCalls.Add(recommendationId);
        return Task.CompletedTask;
    }

    public Task<LikeResultDto> SetLikeAsync(int recommendationId, bool isLiked)
    {
        SetLikeCalls.Add((recommendationId, isLiked));
        return LikeWrite ?? Task.FromResult(_likeResult);
    }

    public Task SetHiddenGemAsync(int recommendationId, bool isHiddenGem)
    {
        SetHiddenGemCalls.Add((recommendationId, isHiddenGem));
        return SetHiddenGemThrows is null ? HiddenGemWrite ?? Task.CompletedTask : Task.FromException(SetHiddenGemThrows);
    }

    public Task SetHighlightedByAuthorAsync(int recommendationId, bool isHighlighted) => Task.CompletedTask;

    public Task RecordSuccessAsync(int recommendationId)
    {
        RecordSuccessCalls.Add(recommendationId);
        return Task.CompletedTask;
    }

    public Task DismissHelpfulPromptAsync(int recommendationId)
    {
        DismissHelpfulPromptCalls.Add(recommendationId);
        return Task.CompletedTask;
    }

    public Task RequestRevisionAsync(int recommendationId, string note, string bodyShown)
    {
        RequestRevisionCalls.Add((recommendationId, note, bodyShown));
        return RequestRevisionThrows is null ? Task.CompletedTask : Task.FromException(RequestRevisionThrows);
    }

    public Task RemoveAsync(int recommendationId, string bodyShown)
    {
        RemoveCalls.Add((recommendationId, bodyShown));
        return RemoveThrows is null ? Task.CompletedTask : Task.FromException(RemoveThrows);
    }

    public Task UnblockAsync(int recommendationId)
    {
        UnblockCalls.Add(recommendationId);
        return UnblockThrows is null ? Task.CompletedTask : Task.FromException(UnblockThrows);
    }
}
