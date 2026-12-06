using System.Net.Http.Json;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Client;

/// <summary>
/// WASM-side <see cref="IUserProfileReadService"/>: HttpClient wrapper over UserProfileEndpoints
/// (Server/Profiles/UserProfileEndpoints.cs). Read-only, no matching write service — one client
/// class, no read/write inheritance split (layer5-wasm.md §"Client Service Implementations").
/// </summary>
public class ClientUserProfileReadService(HttpClient http) : IUserProfileReadService
{
    // includePrivate is accepted for interface parity but ignored on the wire — the server derives
    // it from IActiveUserContext, never a client-supplied bool.
    public async Task<ProfileHeaderDto?> GetProfileHeaderAsync(int userId, bool includePrivate) =>
        await http.GetNullableFromJsonAsync<ProfileHeaderDto?>($"api/user-profiles/{userId}");

    public async Task<string?> GetProfileTextAsync(int userId) =>
        await http.GetNullableFromJsonAsync<string?>($"api/user-profiles/{userId}/bio");

    public async Task<ProfileAccessState> GetProfileAccessStateAsync(int userId) =>
        await http.GetFromJsonAsync<ProfileAccessState>($"api/user-profiles/{userId}/access-state");

    public async Task<IReadOnlyList<UserCardDto>> SearchUsersByNameAsync(string term) =>
        await http.GetFromJsonAsync<List<UserCardDto>>($"api/user-profiles/search?term={Uri.EscapeDataString(term)}") ?? [];
}
