using System.Net.Http.Json;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Client;

/// <summary>
/// WASM-side <see cref="ISeriesWriteService"/>. Inherits the read impl (CQRS-lite), mirroring
/// ServerSeriesWriteService : ServerSeriesReadService. Auth rides the same-origin Identity cookie —
/// WASM's fetch-backed HttpClient sends it automatically for same-origin requests.
/// <para>
/// Translates SeriesEndpoints' status codes back into the service contract's typed exceptions so
/// components behave identically on either side of the interface — the shared shape
/// (<see cref="ClientHttpHelpers.ThrowIfWriteFailedAsync"/>); 400 reconstructs
/// <see cref="SeriesValidationException"/>.
/// </para>
/// </summary>
public sealed class ClientSeriesWriteService(HttpClient http)
    : ClientSeriesReadService(http), ISeriesWriteService
{
    public async Task<int> CreateSeriesAsync(CreateSeriesDto dto)
    {
        HttpResponseMessage response = await Http.PostCreateAsJsonAsync("api/series", dto);
        await ThrowIfWriteFailedAsync(response);
        return await response.Content.ReadFromJsonAsync<int>();
    }

    public async Task UpdateSeriesAsync(UpdateSeriesDto dto)
    {
        HttpResponseMessage response = await Http.PutAsJsonAsync($"api/series/{dto.SeriesId}", dto);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task DeleteSeriesAsync(int seriesId)
    {
        HttpResponseMessage response = await Http.DeleteAsync($"api/series/{seriesId}");
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task AddStoryAsync(int seriesId, int storyId)
    {
        HttpResponseMessage response = await Http.PostCreateAsync($"api/series/{seriesId}/stories/{storyId}", null);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task RemoveStoryAsync(int seriesId, int storyId)
    {
        HttpResponseMessage response = await Http.DeleteAsync($"api/series/{seriesId}/stories/{storyId}");
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task SwapStoriesAsync(int seriesId, int upperStoryId, int lowerStoryId)
    {
        HttpResponseMessage response = await Http.PutAsync(
            $"api/series/{seriesId}/stories/swap?upperStoryId={upperStoryId}&lowerStoryId={lowerStoryId}", content: null);
        await ThrowIfWriteFailedAsync(response);
    }

    /// <summary>Status-code → contract-exception translation (inverse of SeriesEndpoints') — the
    /// shared shape.</summary>
    private static Task ThrowIfWriteFailedAsync(HttpResponseMessage response) =>
        ClientHttpHelpers.ThrowIfWriteFailedAsync(response, errs => new SeriesValidationException([.. errs]));
}
