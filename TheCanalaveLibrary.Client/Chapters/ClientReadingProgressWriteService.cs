using System.Globalization;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Client;

/// <summary>
/// WASM-side <see cref="IReadingProgressWriteService"/>. Buffered-signal ping (layer5-wasm.md
/// §"API Endpoint Organization" "Buffered-signal ping endpoints"): fire-and-forget, translated by
/// <see cref="ClientHttpHelpers.ThrowIfWriteFailedAsync"/> so the endpoint's one refusal, a progress
/// outside 0 to 1, surfaces as the <see cref="ArgumentOutOfRangeException"/> the server throws.
/// </summary>
public sealed class ClientReadingProgressWriteService(HttpClient http) : IReadingProgressWriteService
{
    public async Task RecordProgressAsync(int chapterId, float progress)
    {
        // Invariant-culture formatting for the float — browser locale must not affect the decimal
        // separator ASP.NET Core's query-string binder expects.
        string progressText = progress.ToString(CultureInfo.InvariantCulture);
        HttpResponseMessage response = await http.PostAsync(
            $"api/reading-progress?chapterId={chapterId}&progress={progressText}", content: null);
        await ClientHttpHelpers.ThrowIfWriteFailedAsync(
            response, errs => new ArgumentOutOfRangeException(null, string.Join(" ", errs)));
    }
}
