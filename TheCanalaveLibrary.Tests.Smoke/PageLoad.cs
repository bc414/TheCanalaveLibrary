using System.Collections.Concurrent;
using Microsoft.Playwright;

namespace TheCanalaveLibrary.Tests.Smoke;

/// <summary>The render mode, spelled as Blazor's <c>RendererInfo.Name</c> that <c>MainLayout</c> writes on <c>main</c>.</summary>
public enum Mode { Server, WebAssembly, Static }

/// <summary>
/// One full load of one page, and with <c>moveTo</c> an in-app move from it to another, checked for errors
/// only, never for what the page shows.
/// </summary>
public static class PageLoad
{
    private const string Interactive = "main[data-renderer]:not([data-renderer='Static'])";

    public static async Task AssertLoadsAsync(IBrowserContext context, string url, Mode mode, int expectedStatus, string? moveTo = null)
    {
        IPage page = await context.NewPageAsync();
        try
        {
            Watch watch = new(page);
            IResponse? response = await SmokeBrowser.GotoAsync(page, url);
            if (response?.Status != expectedStatus) watch.Add($"status {response?.Status}, expected {expectedStatus}");
            // The interactive render replaces a fallback a boundary showed in the prerender.
            if (response is not null && (await response.TextAsync()).Contains("data-error-boundary"))
                watch.Add("an error boundary caught a fault in the prerender");

            if (mode != Mode.Static)
            {
                Task<IElementHandle?> rendered = page.WaitForSelectorAsync(Interactive,
                    new() { State = WaitForSelectorState.Attached, Timeout = SmokeBrowser.StartTimeout });
                _ = rendered.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                // A fault before the first interactive render keeps the marker Static; its error ends the wait.
                if (await Task.WhenAny(rendered, watch.Faulted.Task) == rendered && rendered.IsCompletedSuccessfully)
                {
                    string? renderer = await rendered.Result!.GetAttributeAsync("data-renderer");
                    if (renderer != mode.ToString()) watch.Add($"rendered by {renderer}, expected {mode}");
                }
                else watch.Add("the page never rendered interactively");
            }

            await watch.SettleAsync();
            if (moveTo is not null)
            {
                await page.EvaluateAsync("url => Blazor.navigateTo(url)", moveTo);
                await watch.SettleAsync();
            }
            // A redirect may land on an interactive page; the page asked for must not be one.
            if (mode == Mode.Static && new Uri(page.Url).AbsolutePath == new Uri(url).AbsolutePath
                                    && await page.Locator(Interactive).CountAsync() > 0)
                watch.Add("a server-rendered page rendered interactively");
            if (await page.Locator("[data-error-boundary]").CountAsync() > 0) watch.Add("an error boundary is showing its fallback");
            if (await page.Locator("#blazor-error-ui").IsVisibleAsync()) watch.Add("the #blazor-error-ui bar is showing");

            Assert.True(watch.Errors.IsEmpty, $"{url}{(moveTo is null ? "" : $" then {moveTo}")} ({mode}):\n{string.Join("\n", watch.Errors)}");
        }
        finally
        {
            await page.CloseAsync();
        }
    }

    private sealed class Watch
    {
        private int _inFlight;
        private long _lastActivity = Environment.TickCount64;

        public Watch(IPage page)
        {
            page.PageError += (_, error) => Add($"uncaught script error: {error}");
            // A failed resource load is judged by its response below, where an image's 404 is ignored.
            page.Console += (_, message) =>
            {
                if (message.Type == "error" && !message.Text.StartsWith("Failed to load resource")) Add($"console error: {message.Text}");
            };
            page.Response += (_, response) =>
            {
                if (response.Status >= 500
                    || response.Status >= 400 && response.Request.ResourceType is "script" or "stylesheet" or "fetch" or "xhr")
                    Add($"{response.Status} from {response.Request.Method} {response.Url}");
            };
            page.Request += (_, _) => { Interlocked.Increment(ref _inFlight); Touch(); };
            page.RequestFinished += (_, _) => { Interlocked.Decrement(ref _inFlight); Touch(); };
            page.RequestFailed += (_, _) => { Interlocked.Decrement(ref _inFlight); Touch(); };
            page.WebSocket += (_, socket) =>
            {
                socket.FrameReceived += (_, _) => Touch();
                socket.FrameSent += (_, _) => Touch();
            };
        }

        public ConcurrentQueue<string> Errors { get; } = new();

        public TaskCompletionSource Faulted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Add(string error)
        {
            Errors.Enqueue(error);
            Faulted.TrySetResult();
        }

        /// <summary>
        /// Waits until nothing has moved on the network or the circuit for half a second, so the page's
        /// loads and their renders are done. Best effort: past its bound it returns, and the checks run.
        /// </summary>
        public async Task SettleAsync()
        {
            long bound = Environment.TickCount64 + 20_000;
            while (Environment.TickCount64 < bound
                   && (Volatile.Read(ref _inFlight) > 0 || Environment.TickCount64 - Interlocked.Read(ref _lastActivity) < 500))
                await Task.Delay(100);
        }

        private void Touch() => Interlocked.Exchange(ref _lastActivity, Environment.TickCount64);
    }
}
