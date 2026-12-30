using System.Text.Json;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// Typed wrapper over device-store.js (localStorage): the one device-local store. What it keeps
/// lives in the browser, never in circuit or server state, so it outlives a circuit teardown and
/// behaves the same under InteractiveServer and WASM. Scoped. It holds the mechanism only: each
/// caller owns its key, when it saves, and what a refused save means. A call lost on its way is made
/// again until the browser answers, a minute or more, so a caller shows what it has before it awaits one.
/// </summary>
public sealed class DeviceStore(IJSRuntime js)
{
    private static readonly JsonSerializerOptions Options = JsonSerializerOptions.Web;

    // The last write sent for each key: a lost one that another has followed is not made again over it.
    private readonly Dictionary<string, Write> _lastWrites = [];

    private sealed class Write
    {
        public Task<bool> Answer = Task.FromResult(true); // a clear's, which no device refuses
    }

    /// <summary>Returns false when the device refused the write (private mode, quota). One that was refused or lost, and that
    /// another has followed meanwhile, answers as that one does.</summary>
    public Task<bool> SaveAsync<T>(string key, T value)
    {
        Write write = _lastWrites[key] = new();
        return write.Answer = sendAsync();

        async Task<bool> sendAsync() =>
            await js.InvokeUntilAnsweredAsync<bool>(() => _lastWrites[key] == write,
                "canalaveDeviceStore.save", key, JsonSerializer.Serialize(value, Options))
            || (_lastWrites[key] != write && await _lastWrites[key].Answer);
    }

    /// <summary>Null when nothing is stored, and when the payload is corrupt or legacy: never thrown.</summary>
    public async Task<T?> LoadAsync<T>(string key) where T : class
    {
        string? raw = await js.InvokeUntilAnsweredAsync<string?>(() => true, "canalaveDeviceStore.load", key);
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

    public async Task ClearAsync(string key)
    {
        Write write = _lastWrites[key] = new();
        await js.InvokeUntilAnsweredAsync<IJSVoidResult>(() => _lastWrites[key] == write, "canalaveDeviceStore.clear", key);
    }
}
