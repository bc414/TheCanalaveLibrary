using System.Net.Http.Json;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Client;

/// <summary>
/// WASM-side <see cref="IContentImportService"/>: HttpClient wrapper over ContentImportEndpoints
/// (Server/Import/ContentImportEndpoints.cs). One class implementing the whole interface directly —
/// single-purpose parsing service, no read/write split to mirror (same shape as
/// <c>ClientUserSettingsService</c>'s self-referential case). Auth rides the same-origin Identity
/// cookie — WASM's fetch-backed HttpClient sends it automatically for same-origin requests.
/// <para>
/// <b><c>ResplitAsync</c> is an HTTP round-trip like the other three methods</b> (see
/// <c>ContentImportEndpoints</c>' doc comment for why it cannot run client-side: it re-sanitizes every
/// draft, and the sanitizer is server-only). Until the WU-ParityAndRemaining browser pass (2026-10-13)
/// the interface method was synchronous and this class blocked on the request with
/// <c>SendAsync(...).GetAwaiter().GetResult()</c>, on the belief that the WASM HTTP handler falls back
/// to a synchronous request. It does not: the single-threaded WASM runtime refuses the wait with
/// <see cref="PlatformNotSupportedException"/> ("Cannot wait on monitors on this runtime"), and every
/// re-split crashed the story editor. A client method never blocks on a task (layer5-wasm.md
/// §"Client Service Implementations").
/// </para>
/// <para>
/// Every JSON read goes through <c>ClientHttpHelpers</c> (web JSON options). The re-split's earlier
/// hand-rolled read deserialized with the case-sensitive default options, so the server's camelCase
/// <c>title</c>/<c>html</c> never bound and every draft came back blank
/// (WU-ParityAndRemaining).
/// </para>
/// </summary>
public sealed class ClientContentImportService(HttpClient http) : IContentImportService
{
    public async Task<ImportedChapterDraft> ParseSingleAsync(Stream file, string fileName, ImportFormat format)
    {
        using MultipartFormDataContent form = ClientHttpHelpers.BuildFileForm(file, fileName);
        HttpResponseMessage response = await http.PostAsync(
            $"api/content-import/single?format={format}", form);
        await ThrowIfFailedAsync(response);
        return (await response.Content.ReadFromJsonAsync<ImportedChapterDraft>())!;
    }

    public async Task<ImportParseResult> ParseDocumentAsync(Stream file, string fileName, ImportFormat format)
    {
        using MultipartFormDataContent form = ClientHttpHelpers.BuildFileForm(file, fileName);
        HttpResponseMessage response = await http.PostAsync(
            $"api/content-import/document?format={format}", form);
        await ThrowIfFailedAsync(response);
        return (await response.Content.ReadFromJsonAsync<ImportParseResult>())!;
    }

    public async Task<ImportParseResult> ParseEpubAsync(Stream file)
    {
        using MultipartFormDataContent form = ClientHttpHelpers.BuildFileForm(file, "upload.epub");
        HttpResponseMessage response = await http.PostAsync("api/content-import/epub", form);
        await ThrowIfFailedAsync(response);
        return (await response.Content.ReadFromJsonAsync<ImportParseResult>())!;
    }

    /// <summary>
    /// Pure in-memory recompute per the interface's own doc comment ("no re-upload" — of the
    /// original file, not of a network call) — still crosses the HTTP boundary like every other
    /// Layer-5 body-swap, via the transport-only <see cref="ResplitRequest"/> envelope.
    /// </summary>
    public async Task<IReadOnlyList<ImportedChapterDraft>> ResplitAsync(ImportParseResult parsed, SplitStrategy strategy)
    {
        HttpResponseMessage response = await http.PostAsJsonAsync(
            "api/content-import/resplit", new ResplitRequest(parsed, strategy));
        await ThrowIfFailedAsync(response);
        return await ClientHttpHelpers.ReadNullableFromJsonAsync<List<ImportedChapterDraft>>(response.Content) ?? [];
    }

    private static Task ThrowIfFailedAsync(HttpResponseMessage response) =>
        ClientHttpHelpers.ThrowIfWriteFailedAsync(response, errs => new ImportException(string.Join(" ", errs)));
}
