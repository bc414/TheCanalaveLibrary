using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// A circuit's calls to the browser: the framework's own runtime, with the time limit that a circuit gives a call, a
/// minute there, cut short. A lost call is never answered, so it ends as the framework ends it, which is not at all for a
/// call given a CancellationToken. bUnit's stand-in throws whatever a test tells it, which once let a change pass that no
/// circuit would have. The browser behind it has a device store and one editor's text.
/// </summary>
internal sealed class CircuitJSRuntime : JSRuntime, IJSRuntime
{
    private readonly ConcurrentDictionary<string, bool> _losing = []; // true where the call arrives, and its answer alone is lost

    // As the framework's own does with its DefaultAsyncTimeout, but for a lost call alone: an answer comes before this call
    // returns, and one that a loaded machine kept waiting would have ended as lost.
    async ValueTask<T> IJSRuntime.InvokeAsync<T>(string identifier, object?[]? args)
    {
        using CancellationTokenSource limit = new();
        ValueTask<T> call = InvokeAsync<T>(identifier, limit.Token, args);
        if (!call.IsCompleted) limit.CancelAfter(100);
        return await call;
    }

    /// <summary>What the browser's localStorage holds.</summary>
    public ConcurrentDictionary<string, string> Device { get; } = [];

    /// <summary>Whether localStorage refuses what is saved, as a full one does.</summary>
    public bool DeviceRefuses { get; set; }

    /// <summary>The text in the editor.</summary>
    public string Html { get; set; } = "";

    /// <summary>The text the editor opened with.</summary>
    public string LoadedHtml { get; set; } = "";

    /// <summary>Whether the button beside an editor was pressed as the editor left the page.</summary>
    public bool PressedLate { get; set; }

    /// <summary>What Blazor hears as a form's page is let go: the text of a box still being typed in.</summary>
    public Action LettingGo { get; set; } = () => { };

    private readonly ConcurrentQueue<string> _calls = [];

    /// <summary>How often a function was called, the lost calls included.</summary>
    public int Calls(string function) => _calls.Count(c => c == function);

    /// <summary>Loses every call of a function, or only its answer, until <see cref="Answer"/>. A loss that ended by
    /// itself, after some calls, had a slow run look at the page too late.</summary>
    public void Lose(string function, bool answerAlone = false) => _losing[function] = answerAlone;

    /// <summary>Answers a function's calls from now on.</summary>
    public void Answer(string function) => _losing.TryRemove(function, out _);

    protected override void BeginInvokeJS(long taskId, string identifier, string? argsJson, JSCallResultType resultType, long targetInstanceId)
    {
        bool lost = _losing.TryGetValue(identifier, out bool answerAlone);
        _calls.Enqueue(identifier); // once a test sees the call, whether it is lost is settled
        if (lost && !answerAlone) return;

        object? answer = Run(identifier, JsonDocument.Parse(argsJson ?? "[]").RootElement);
        if (!lost) DotNetDispatcher.EndInvokeJS(this, $"[{taskId},true,{JsonSerializer.Serialize(answer)}]");
    }

    private object? Run(string function, JsonElement args)
    {
        switch (function)
        {
            case "canalaveDeviceStore.load": return Device.GetValueOrDefault(args[0].GetString()!);
            case "canalaveDeviceStore.save" when DeviceRefuses: return false;
            case "canalaveDeviceStore.save": Device[args[0].GetString()!] = args[1].GetString()!; return true;
            case "canalaveDeviceStore.clear": Device.TryRemove(args[0].GetString()!, out _); return null;
            case "canalaveEditor.getHtml": return Html;
            case "canalaveEditor.pressedLate": return PressedLate ? Html : null;
            case "canalaveEditor.getLoadedHtml": return LoadedHtml;
            case "canalaveEditor.loadHtml": Html = args[1].GetString()!; return null;
            case "canalaveDraftAutosave.letGo": LettingGo(); return null;
            default: return null;
        }
    }

    protected override void EndInvokeDotNet(DotNetInvocationInfo invocationInfo, in DotNetInvocationResult invocationResult) { }
}
