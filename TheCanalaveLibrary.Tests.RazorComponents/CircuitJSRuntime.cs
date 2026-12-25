using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// A circuit's calls to the browser: the framework's own runtime with its time limit, a minute on a real circuit, cut
/// short. A lost call is never answered, so it ends as the framework ends it, which is not at all for a call given a
/// CancellationToken. bUnit's stand-in throws whatever a test tells it, which once let a change pass that no circuit
/// would have. The browser behind it has a device store and one editor's text.
/// </summary>
internal sealed class CircuitJSRuntime : JSRuntime
{
    private readonly ConcurrentDictionary<string, (int Times, bool AnswerAlone)> _losing = [];

    public CircuitJSRuntime() => DefaultAsyncTimeout = TimeSpan.FromMilliseconds(100);

    /// <summary>What the browser's localStorage holds.</summary>
    public ConcurrentDictionary<string, string> Device { get; } = [];

    /// <summary>The text in the editor.</summary>
    public string Html { get; set; } = "";

    /// <summary>The text the editor opened with.</summary>
    public string LoadedHtml { get; set; } = "";

    private readonly ConcurrentQueue<string> _calls = [];

    /// <summary>How often a function was called, the lost calls included.</summary>
    public int Calls(string function) => _calls.Count(c => c == function);

    /// <summary>Loses the next calls of a function, or only their answers.</summary>
    public void Lose(string function, int times = 1, bool answerAlone = false) => _losing[function] = (times, answerAlone);

    protected override void BeginInvokeJS(long taskId, string identifier, string? argsJson, JSCallResultType resultType, long targetInstanceId)
    {
        _calls.Enqueue(identifier);
        (int times, bool answerAlone) = _losing.GetValueOrDefault(identifier);
        if (times > 0) _losing[identifier] = (times - 1, answerAlone);
        if (times > 0 && !answerAlone) return;

        object? answer = Run(identifier, JsonDocument.Parse(argsJson ?? "[]").RootElement);
        if (times == 0) DotNetDispatcher.EndInvokeJS(this, $"[{taskId},true,{JsonSerializer.Serialize(answer)}]");
    }

    private object? Run(string function, JsonElement args)
    {
        switch (function)
        {
            case "canalaveDeviceStore.load": return Device.GetValueOrDefault(args[0].GetString()!);
            case "canalaveDeviceStore.save": Device[args[0].GetString()!] = args[1].GetString()!; return true;
            case "canalaveDeviceStore.clear": Device.TryRemove(args[0].GetString()!, out _); return null;
            case "canalaveEditor.getHtml": return Html;
            case "canalaveEditor.getLoadedHtml": return LoadedHtml;
            case "canalaveEditor.loadHtml": Html = args[1].GetString()!; return null;
            default: return null;
        }
    }

    protected override void EndInvokeDotNet(DotNetInvocationInfo invocationInfo, in DotNetInvocationResult invocationResult) { }
}
