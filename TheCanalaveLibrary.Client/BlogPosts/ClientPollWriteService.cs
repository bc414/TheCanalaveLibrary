using System.Net.Http.Json;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Client;

/// <summary>
/// WASM-side <see cref="IPollWriteService"/>. Inherits the read impl (CQRS-lite), mirroring
/// ServerPollWriteService : ServerPollReadService. Auth rides the same-origin Identity cookie —
/// WASM's fetch-backed HttpClient sends it automatically for same-origin requests.
/// <para>
/// Translates PollEndpoints' status codes back into the service contract's typed exceptions so
/// components behave identically on either side of the interface — the shared shape
/// (<see cref="ClientHttpHelpers.ThrowIfWriteFailedAsync"/>); 400 reconstructs
/// <see cref="PollValidationException"/>.
/// </para>
/// </summary>
public sealed class ClientPollWriteService(HttpClient http) : ClientPollReadService(http), IPollWriteService
{
    public async Task<int> CreateSitePollAsync(PollEditDto dto)
    {
        HttpResponseMessage response = await Http.PostAsJsonAsync("api/polls/site", dto);
        await ThrowIfWriteFailedAsync(response);
        return await response.Content.ReadFromJsonAsync<int>();
    }

    public async Task<int> CreateBlogPostPollAsync(int blogPostId, PollEditDto dto)
    {
        HttpResponseMessage response = await Http.PostAsJsonAsync($"api/polls/blog-post/{blogPostId}", dto);
        await ThrowIfWriteFailedAsync(response);
        return await response.Content.ReadFromJsonAsync<int>();
    }

    public async Task UpdatePollAsync(int pollId, PollEditDto dto)
    {
        HttpResponseMessage response = await Http.PutAsJsonAsync($"api/polls/{pollId}", dto);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task ClosePollAsync(int pollId)
    {
        HttpResponseMessage response = await Http.PostAsync($"api/polls/{pollId}/close", content: null);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task SetSitePollArchivedAsync(int pollId, bool archived)
    {
        HttpResponseMessage response =
            await Http.PostAsync($"api/polls/{pollId}/archive?archived={archived}", content: null);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task DeletePollAsync(int pollId)
    {
        HttpResponseMessage response = await Http.DeleteAsync($"api/polls/{pollId}");
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task<PollDto?> VoteAsync(int pollId, int[] optionIds, bool voteAnonymously, PollAnonymityMode anonymityShown)
    {
        // optionIds may be empty (retract all votes) — build the query without a stray leading
        // '&' in that case.
        string query = $"voteAnonymously={voteAnonymously}&anonymityShown={(short)anonymityShown}";
        if (optionIds.Length > 0) query = ClientHttpHelpers.IdsQuery("optionIds", optionIds) + "&" + query;
        HttpResponseMessage response = await Http.PostAsync($"api/polls/{pollId}/vote?{query}", content: null);
        await ThrowIfWriteFailedAsync(response);
        // Null after a withdrawal from a poll the caller can no longer see (owner ruling) — the server writes
        // an empty 200 body for a null result, which ReadFromJsonAsync would throw on.
        return await ClientHttpHelpers.ReadNullableFromJsonAsync<PollDto>(response.Content);
    }

    /// <summary>Status-code → contract-exception translation (inverse of PollEndpoints') — the
    /// shared shape.</summary>
    private static Task ThrowIfWriteFailedAsync(HttpResponseMessage response) =>
        ClientHttpHelpers.ThrowIfWriteFailedAsync(response, errs => new PollValidationException([.. errs]));
}
