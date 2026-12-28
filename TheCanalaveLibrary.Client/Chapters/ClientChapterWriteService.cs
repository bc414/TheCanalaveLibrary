using System.Net.Http.Json;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Client;

/// <summary>
/// WASM-side <see cref="IChapterWriteService"/>. Inherits the read impl (CQRS-lite), mirroring
/// ServerChapterWriteService : ServerChapterReadService. Auth rides the same-origin Identity
/// cookie — WASM's fetch-backed HttpClient sends it automatically for same-origin requests.
/// <para>
/// Translates ChapterEndpoints' status codes back into the service contract's typed exceptions —
/// the shared shape (<see cref="ClientHttpHelpers.ThrowIfWriteFailedAsync"/>); 400
/// reconstructs <see cref="ChapterValidationException"/>.
/// </para>
/// </summary>
public sealed class ClientChapterWriteService(HttpClient http)
    : ClientChapterReadService(http), IChapterWriteService
{
    public async Task<int> CreateChapterAsync(CreateChapterDto dto)
    {
        HttpResponseMessage response = await Http.PostCreateAsJsonAsync("api/chapters", dto);
        await ThrowIfWriteFailedAsync(response);
        return await response.Content.ReadFromJsonAsync<int>();
    }

    public async Task<int> CreateImportedChaptersAsync(ImportChaptersDto dto)
    {
        // Weighed before it is sent: the server's refusal closes the connection on a browser still sending the
        // body, and the page then learns of a failure alone, which no retry of the same drafts gets past.
        using JsonContent body = JsonContent.Create(dto);
        await body.LoadIntoBufferAsync();
        if (body.Headers.ContentLength > ImportLimits.MaxCommitBytes)
            throw new ChapterValidationException(
                ["This import is too large to send at once. Import it in smaller parts: remove some of its chapters from the list, and import those on their own afterwards."]);

        HttpResponseMessage response = await Http.PostCreateAsync("api/chapters/import", body);
        await ThrowIfWriteFailedAsync(response);
        return await response.Content.ReadFromJsonAsync<int>();
    }

    public async Task<long> AddAlternateVersionAsync(int chapterId, CreateChapterDto dto)
    {
        HttpResponseMessage response =
            await Http.PostCreateAsJsonAsync($"api/chapters/{chapterId}/versions", dto);
        await ThrowIfWriteFailedAsync(response);
        return await response.Content.ReadFromJsonAsync<long>();
    }

    public async Task UpdateChapterContentAsync(UpdateChapterContentDto dto)
    {
        HttpResponseMessage response =
            await Http.PutAsJsonAsync($"api/chapters/content/{dto.ChapterContentId}", dto);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task SetPrimaryVersionAsync(int chapterId, long chapterContentId)
    {
        HttpResponseMessage response = await Http.PutAsync(
            $"api/chapters/{chapterId}/primary/{chapterContentId}", content: null);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task SetPublishedAsync(int chapterId, bool isPublished)
    {
        HttpResponseMessage response = await Http.PutAsync(
            $"api/chapters/{chapterId}/published?isPublished={isPublished}", content: null);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task MoveChapterAsync(int chapterId, int fromNumber, int toChapterId, int toNumber)
    {
        HttpResponseMessage response = await Http.PutAsync(
            $"api/chapters/{chapterId}/move?fromNumber={fromNumber}&toChapterId={toChapterId}&toNumber={toNumber}",
            content: null);
        await ThrowIfWriteFailedAsync(response);
    }

    public async Task DeleteChapterAsync(int chapterId)
    {
        HttpResponseMessage response = await Http.DeleteAsync($"api/chapters/{chapterId}");
        await ThrowIfWriteFailedAsync(response);
    }

    /// <summary>Status-code → contract-exception translation (inverse of ChapterEndpoints') — the
    /// shared shape.</summary>
    private static Task ThrowIfWriteFailedAsync(HttpResponseMessage response) =>
        ClientHttpHelpers.ThrowIfWriteFailedAsync(response, errs => new ChapterValidationException([.. errs]));
}
