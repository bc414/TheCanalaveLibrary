using System.Text.Json;
using Microsoft.JSInterop;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// Typed wrapper over device-store.js (localStorage): the one device-local store. What it keeps
/// lives in the browser, never in circuit or server state, so it outlives a circuit teardown and
/// behaves the same under InteractiveServer and WASM. Scoped. It holds the mechanism only: each
/// caller owns its key, when it saves, and what a refused save means.
/// </summary>
public sealed class DeviceStore(IJSRuntime js)
{
    private static readonly JsonSerializerOptions Options = JsonSerializerOptions.Web;

    /// <summary>Returns false when the device refused the write (private mode, quota).</summary>
    public async Task<bool> SaveAsync<T>(string key, T value) =>
        await js.InvokeAsync<bool>("canalaveDeviceStore.save", key, JsonSerializer.Serialize(value, Options));

    /// <summary>Null when nothing is stored, and when the payload is corrupt or legacy: never thrown.</summary>
    public async Task<T?> LoadAsync<T>(string key) where T : class
    {
        string? raw = await js.InvokeAsync<string?>("canalaveDeviceStore.load", key);
        if (string.IsNullOrEmpty(raw)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(raw, Options);
        }
        catch (JsonException)
        {
            return null; // corrupt/legacy payload — treat as nothing saved
        }
    }

    public async Task ClearAsync(string key) =>
        await js.InvokeVoidAsync("canalaveDeviceStore.clear", key);
}
