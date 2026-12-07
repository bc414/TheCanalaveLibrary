using System.Net.Http.Json;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Client;

/// <summary>
/// WASM-side <see cref="IStoryReadService"/>: HttpClient wrapper over
/// Server/Stories/StoryEndpoints.cs. Same DTOs, same method contracts — only the transport differs
/// (the Layer-5 body-swap). <see cref="GetListingsAsync"/> translates through
/// <see cref="PagedResult{T}"/> at the HTTP boundary only (layer5-wasm.md §"Paged results") — the
/// tuple shape the interface expects is unchanged.
/// </summary>
public class ClientStoryReadService(HttpClient http) : IStoryReadService
{
    /// <summary>Exposed to the write subclass — primary-ctor params can't be shared directly.</summary>
    protected HttpClient Http { get; } = http;

    public async Task<StoryDetailsDTO?> GetStoryByIdAsync(int storyId) =>
        await Http.GetNullableFromJsonAsync<StoryDetailsDTO?>($"api/stories/{storyId}");

    public async Task<GatedMetadataDto?> GetStoryGateAsync(int storyId) =>
        await Http.GetNullableFromJsonAsync<GatedMetadataDto?>($"api/stories/{storyId}/gate");

    public async Task<StoryEditDTO?> GetStoryForEditAsync(int storyId)
    {
        // 401 → SessionExpiredException, 403 → UnauthorizedAccessException (the server's author
        // gate — StoryEditorPage's forbidden handling works identically under both render modes),
        // delegated to the shared read translator (WU-ErrorHandling2, 2026-07-30 — previously
        // collapsed both statuses into one UnauthorizedAccessException, predating the session/
        // permission distinction).
        using HttpResponseMessage response = await Http.GetAsync($"api/stories/{storyId}/edit");
        await ClientHttpHelpers.ThrowIfReadFailedAsync(response);
        return await ClientHttpHelpers.ReadNullableFromJsonAsync<StoryEditDTO?>(response.Content);
    }

    public async Task<StoryListingDto[]> GetListingsByIdsAsync(IReadOnlyList<int> storyIds)
    {
        if (storyIds.Count == 0) return [];

        string query = string.Join('&', storyIds.Select(id => $"storyIds={id}"));
        return await Http.GetFromJsonAsync<StoryListingDto[]>($"api/stories/by-ids?{query}") ?? [];
    }

    public async Task<(StoryListingDto[] Items, int TotalCount)> GetListingsAsync(
        StoryFilterDto filter, IReadOnlyCollection<int>? restrictToStoryIds = null, bool personalScope = false)
    {
        // An empty restrict set narrows to nothing (the server service's contract), and the wire cannot
        // say it: the repeated-key form has no spelling for an empty set, and the endpoint reads an absent
        // key as "unrestricted". So it is answered here (WU-TrackerFixes browser pass, 2026-10-13).
        if (restrictToStoryIds is { Count: 0 }) return ([], 0);

        string url = "api/stories/query";
        List<string> queryParts = [];
        if (restrictToStoryIds is { Count: > 0 })
            queryParts.AddRange(restrictToStoryIds.Select(id => $"restrictToStoryIds={id}"));
        if (personalScope)
            queryParts.Add("personalScope=true");
        if (queryParts.Count > 0)
            url += "?" + string.Join('&', queryParts);

        HttpResponseMessage response = await Http.PostAsJsonAsync(url, filter);
        // ApplyFiltersAsync's ValidateShipShape can throw StoryValidationException for malformed
        // ship criteria, which StoryEndpoints' ExecuteAsync wrap answers 400 rather than 500; the
        // write-shaped translator is reused here (not ThrowIfReadFailedAsync) because the filter
        // reads have a genuine validation factory to reconstruct.
        await ThrowIfWriteFailedAsync(response);
        PagedResult<StoryListingDto> result =
            (await response.Content.ReadFromJsonAsync<PagedResult<StoryListingDto>>())!;
        return (result.Items, result.TotalCount);
    }

    public async Task<IReadOnlyList<GatedMetadataDto>> GetGatedCardsAsync(IReadOnlyCollection<int> storyIds)
    {
        if (storyIds.Count == 0) return []; // mirrors the server impl's short-circuit

        string query = string.Join('&', storyIds.Select(id => $"storyIds={id}"));
        return await Http.GetFromJsonAsync<List<GatedMetadataDto>>($"api/stories/gated-cards?{query}") ?? [];
    }

    public async Task<IReadOnlyList<GatedMetadataDto>> GetGatedStoriesByAuthorAsync(int authorId) =>
        await Http.GetFromJsonAsync<List<GatedMetadataDto>>($"api/stories/gated-by-author/{authorId}") ?? [];

    public async Task<StoryListingDto[]> GetRandomBatchAsync(StoryFilterDto filter, int batchSize)
    {
        HttpResponseMessage response =
            await Http.PostAsJsonAsync($"api/stories/random-batch?batchSize={batchSize}", filter);
        await ThrowIfWriteFailedAsync(response);
        return await response.Content.ReadFromJsonAsync<StoryListingDto[]>() ?? [];
    }

    /// <summary>
    /// Server-internal — StoryEndpoints maps no route for it (only
    /// <c>ServerTreeSearchReadService.SearchAsync</c> calls it, in-process). Implemented only to
    /// satisfy the interface; reaching it over WASM is a bug — same pattern as
    /// <c>ClientBadgeWriteService.AwardAsync</c>.
    /// </summary>
    public Task<IReadOnlyList<int>> FilterCandidateIdsAsync(
        IReadOnlyCollection<int> candidateIds, StoryFilterDto filter) =>
        throw new NotSupportedException(
            "FilterCandidateIdsAsync is server-internal. StoryEndpoints maps no HTTP surface for it, " +
            "so it must never be reachable from a WASM component.");

    public async Task<IReadOnlyList<int>> GetStoryIdsByAuthorAsync(int authorId) =>
        await Http.GetFromJsonAsync<List<int>>($"api/stories/by-author/{authorId}") ?? [];

    public async Task<IReadOnlyList<ExternalPlatformDto>> GetExternalPlatformsAsync() =>
        await Http.GetFromJsonAsync<List<ExternalPlatformDto>>("api/stories/external-platforms") ?? [];

    public async Task<long> GetStoryTotalViewsAsync(int storyId) =>
        await Http.GetFromJsonAsync<long>($"api/stories/{storyId}/total-views");

    public async Task<IReadOnlyList<StoryTitleSearchDto>> SearchStoriesByTitleAsync(string term)
    {
        // Mirror the server impl's blank-term short-circuit — no round trip for a contractual no-op.
        if (string.IsNullOrWhiteSpace(term)) return [];

        return await Http.GetFromJsonAsync<List<StoryTitleSearchDto>>(
            $"api/stories/search-by-title?term={Uri.EscapeDataString(term)}") ?? [];
    }

    /// <summary>Status-code → contract-exception translation (inverse of StoryEndpoints') — the
    /// shared shape.</summary>
    protected static Task ThrowIfWriteFailedAsync(HttpResponseMessage response) =>
        ClientHttpHelpers.ThrowIfWriteFailedAsync(response, errs => new StoryValidationException([.. errs]));
}
