using System.Net.Http.Json;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Client;

/// <summary>
/// WASM-side <see cref="IChapterReadMarkWriteService"/>. Write-only interface with no matching
/// <c>*ReadService</c> — same "one class, no base/subclass split" shape layer5-wasm.md's
/// §"Client Service Implementations" prescribes for read-only interfaces, mirrored here for the
/// write-only case (nothing to separate a read-only consumer from). Auth rides the same-origin
/// Identity cookie. Both methods can only ever 401/404/500 — the service never throws a
/// validation exception — so this delegates entirely to the shared
/// <see cref="ClientHttpHelpers.ThrowIfWriteFailedAsync"/> (WU-ErrorHandling2, 2026-07-30; the
/// unreachable 400 arm is never exercised).
/// </summary>
public sealed class ClientChapterReadMarkWriteService(HttpClient http) : IChapterReadMarkWriteService
{
    public async Task SetChapterReadAsync(int chapterId, bool isRead)
    {
        HttpResponseMessage response = await http.PutAsync(
            $"api/chapter-read-marks/{chapterId}?isRead={isRead}", content: null);
        await ClientHttpHelpers.ThrowIfWriteFailedAsync(
            response, errs => new InvalidOperationException(string.Join(" ", errs)));
    }

    public async Task SetAllChaptersReadAsync(int storyId, IReadOnlyList<int> listedChapterIds, bool isRead)
    {
        HttpResponseMessage response = await http.PutAsJsonAsync(
            $"api/chapter-read-marks/story/{storyId}?isRead={isRead}", listedChapterIds);
        await ClientHttpHelpers.ThrowIfWriteFailedAsync(
            response, errs => new InvalidOperationException(string.Join(" ", errs)));
    }
}
