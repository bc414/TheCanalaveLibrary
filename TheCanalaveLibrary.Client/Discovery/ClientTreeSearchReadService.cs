using System.Net.Http.Json;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Client;

/// <summary>
/// WASM-side <see cref="ITreeSearchReadService"/>: HttpClient wrapper over TreeSearchEndpoints
/// (Server/Discovery/TreeSearchEndpoints.cs). Same DTOs, same method contracts — only the
/// transport differs (the Layer-5 body-swap). Read-only, no matching write service — one client
/// class, no read/write inheritance split (layer5-wasm.md §"Client Service Implementations").
/// <see cref="SearchAsync"/> translates through <see cref="TreeSearchListingRequest"/> at the HTTP
/// boundary only (see that record's doc comment) — the two-parameter shape the interface expects
/// is unchanged.
///
/// <para>The interface's <c>CancellationToken ct = default</c> parameters are kept for contract
/// conformance but never threaded into the HttpClient calls — layer5-wasm.md §"CancellationToken
/// parameters are dropped at the client boundary".</para>
/// </summary>
public class ClientTreeSearchReadService(HttpClient http) : ITreeSearchReadService
{
    /// <summary>
    /// Server-internal — TreeSearchEndpoints maps no route for it (only the dev diagnostics endpoint
    /// calls it, in-process). Implemented only to satisfy the interface; reaching it over WASM is a
    /// bug — same pattern as <c>ClientBadgeWriteService.AwardAsync</c>.
    /// </summary>
    public Task<TreeSearchResultDto> TraverseAsync(TreeSearchRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "TraverseAsync is server-internal. TreeSearchEndpoints maps no HTTP surface for it, " +
            "so it must never be reachable from a WASM component.");

    public async Task<TreeSearchListingResultDto> SearchAsync(
        TreeSearchRequest request, StoryFilterDto filter, CancellationToken ct = default)
    {
        // Two independent 400 sources land on the same status code: Validate(request)'s
        // ArgumentException (malformed tree-search shape) and — since this calls through to
        // IStoryReadService.FilterCandidateIdsAsync internally — ApplyFiltersAsync's
        // ValidateShipShape StoryValidationException (malformed ship criteria, same as
        // StoryEndpoints' /query et al). Reconstructing as StoryValidationException either way
        // keeps the message user-facing via ExceptionPresenter rather than losing it to the
        // generic "unexpected error" path a plain InvalidOperationException would hit.
        HttpResponseMessage response = await http.PostAsJsonAsync(
            "api/tree-search/search", new TreeSearchListingRequest(request, filter));
        await ClientHttpHelpers.ThrowIfWriteFailedAsync(
            response, errs => new StoryValidationException([.. errs]));
        return (await response.Content.ReadFromJsonAsync<TreeSearchListingResultDto>())!;
    }
}
