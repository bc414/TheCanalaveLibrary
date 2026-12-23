using System.Text.Json;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;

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
        await CallAsync<bool>("canalaveDeviceStore.save", key, JsonSerializer.Serialize(value, Options));

    /// <summary>Null when nothing is stored, and when the payload is corrupt or legacy: never thrown.</summary>
    public async Task<T?> LoadAsync<T>(string key) where T : class
    {
        string? raw = await CallAsync<string?>("canalaveDeviceStore.load", key);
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
        await CallAsync<IJSVoidResult>("canalaveDeviceStore.clear", key);

    /// <summary>
    /// A circuit cancels a call the browser has left unanswered for a minute, as when the connection drops with the
    /// call on its way, and Blazor drops a cancelled load or press without a word. No caller cancels one of these,
    /// so it throws <see cref="TimeoutException"/>, a failure like any other.
    /// </summary>
    private async Task<T> CallAsync<T>(string function, params object?[] args)
    {
        try
        {
            return await js.InvokeAsync<T>(function, args);
        }
        catch (TaskCanceledException ex)
        {
            throw new TimeoutException("The browser did not answer.", ex);
        }
    }
}
