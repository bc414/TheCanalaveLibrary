using System.Net.Http.Json;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Client;

/// <summary>
/// WASM-side <see cref="ISpotlightWriteService"/>. Inherits the read impl (CQRS-lite), mirroring
/// ServerSpotlightWriteService : ServerSpotlightReadService. Auth rides the same-origin Identity
/// cookie — WASM's fetch-backed HttpClient sends it automatically for same-origin requests.
/// <para>
/// Translates SpotlightEndpoints' status codes back into the service contract's typed exceptions —
/// the shared shape (<see cref="ClientHttpHelpers.ThrowIfWriteFailedAsync"/>); 400
/// reconstructs <see cref="SpotlightValidationException"/> from the error lines.
/// </para>
/// </summary>
public sealed class ClientSpotlightWriteService(HttpClient http)
    : ClientSpotlightReadService(http), ISpotlightWriteService
{
    public async Task RedeemSlotAsync(RedeemSpotlightSlotDto dto)
    {
        HttpResponseMessage response = await Http.PostCreateAsJsonAsync("api/spotlight/redeem", dto);
        await ClientHttpHelpers.ThrowIfWriteFailedAsync(response, errs => new SpotlightValidationException([.. errs]));
    }
}
