using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace TheCanalaveLibrary.Tests.Smoke;

/// <summary>
/// One Chrome per test class, so the classes run in parallel without sharing a Playwright connection.
/// A first visit is a fresh context, its HTTP cache empty; a revisit reuses the viewer's warm one.
/// </summary>
public sealed class SmokeBrowser : IAsyncLifetime
{
    /// <summary>How long a page gets to start its runtime: a bound on a wait, never a check on speed.</summary>
    public const float StartTimeout = 120_000;

    private readonly Dictionary<string, IBrowserContext> _warm = [];
    private IPlaywright _playwright = null!;
    private IBrowser _browser = null!;

    public SmokeHost Host { get; private set; } = null!;

    private static readonly ConcurrentDictionary<IBrowser, string> Logs = new();
    private static readonly ConcurrentDictionary<IPage, string> OpenPages = new();
    private static int _launched;

    // The installed Google Chrome: no browser download, the same browser the Playwright MCP servers drive.
    public static async Task<IBrowser> LaunchAsync(IPlaywright playwright)
    {
        string log = Path.Combine(AppContext.BaseDirectory, $"chrome-{Interlocked.Increment(ref _launched)}.log");
        IBrowser browser = await playwright.Chromium.LaunchAsync(new()
        {
            Channel = "chrome",
            // A renderer process with no connection to its browser ends itself, after 15 seconds unless told otherwise,
            // and the load it was started for is aborted. It has run nothing of a page by then, so waiting longer hides
            // no fault of a page's. The wait stays within GotoAsync's, so Chrome's log still names a process that ended so.
            Args = ["--ipc-connection-timeout=60", "--enable-logging", $"--log-file={log}"],
        });
        Logs[browser] = log;
        return browser;
    }

    /// <summary>
    /// A full load of a page. One that Chrome gives up, or never ends, fails with when it was answered, which other pages
    /// the tier had open and what Chrome logged, since the error is the same whatever ended the page's process.
    /// </summary>
    public static async Task<IResponse?> GotoAsync(IPage page, string url)
    {
        Stopwatch clock = Stopwatch.StartNew();
        TimeSpan? answered = null;
        page.Response += (_, _) => answered ??= clock.Elapsed;
        OpenPages[page] = $"{url}, asked for at {DateTime.Now:HH:mm:ss.fff}";
        page.Close += (_, _) => OpenPages.TryRemove(page, out _);
        try
        {
            return await page.GotoAsync(url, new() { Timeout = StartTimeout });
        }
        // A load whose network process ends while the page's body comes is reported as one that took too long.
        catch (Exception e) when (e is PlaywrightException or TimeoutException)
        {
            string givenUp = $"{DateTime.Now:HH:mm:ss.fff}, {clock.Elapsed} after it was asked for";
            IEnumerable<string> others = OpenPages.Where(open => open.Key != page).Select(open => open.Value);
            string log = Logs[page.Context.Browser!];
            // Chrome still holds the file open for writing.
            using StreamReader reader = new(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            // Chrome's own lines name their place in its code; a page's console message names none, on any of its lines.
            IEnumerable<string> lines = (await reader.ReadToEndAsync()).Split('\n')
                .Where(line => Regex.IsMatch(line, @"^\[[^\]]+\.cc:\d+\]")).TakeLast(40);
            throw new InvalidOperationException(
                $"{url} was given up at {givenUp}, {(answered is null ? "never answered" : $"first answered after {answered}")}: {e.Message}\n"
                + $"The tier's other open pages:\n{string.Join("\n", others)}\n"
                + $"Chrome's own last lines in {log}:\n{string.Join("\n", lines)}", e);
        }
    }

    public async Task InitializeAsync()
    {
        Host = await SmokeHost.GetAsync();
        _playwright = await Playwright.CreateAsync();
        _browser = await LaunchAsync(_playwright);
    }

    public async Task DisposeAsync()
    {
        await _browser.CloseAsync();
        _playwright.Dispose();
    }

    public async Task<IBrowserContext> FirstVisitContextAsync(string viewer, Mode mode)
    {
        IBrowserContext context = await NewContextAsync(viewer);
        if (mode == Mode.WebAssembly) await context.AddInitScriptAsync(SetResourceHash());
        return context;
    }

    public async Task<IBrowserContext> RevisitContextAsync(string viewer, Mode mode)
    {
        if (_warm.TryGetValue(viewer, out IBrowserContext? warm)) return warm;

        IBrowserContext context = await NewContextAsync(viewer);
        if (mode == Mode.Server) await context.AddInitScriptAsync(ClearResourceHash);
        IPage page = await context.NewPageAsync();
        await GotoAsync(page, Host.BaseUrl + "/");
        await page.WaitForFunctionAsync($"() => localStorage.getItem({JsonSerializer.Serialize(Host.ResourceHash.Key)})",
            null, new() { Timeout = StartTimeout });
        await page.CloseAsync();
        return _warm[viewer] = context;
    }

    private async Task<IBrowserContext> NewContextAsync(string viewer)
    {
        IBrowserContext context = await _browser.NewContextAsync();
        await context.AddCookiesAsync(Host.Cookies[viewer]);
        await context.AddInitScriptAsync(ReportCspViolations);
        return context;
    }

    // Development only reports the CSP, which production enforces; a report reaches no console unless sent there.
    private const string ReportCspViolations =
        "document.addEventListener('securitypolicyviolation', e => console.error(`CSP violation: ${e.violatedDirective} blocked ${e.blockedURI}`));";

    // Init scripts run before any page script, including on about:blank, where localStorage throws.
    private string SetResourceHash() =>
        $"try {{ localStorage.setItem({JsonSerializer.Serialize(Host.ResourceHash.Key)}, {JsonSerializer.Serialize(Host.ResourceHash.Value)}); }} catch {{}}";

    private const string ClearResourceHash =
        "try { for (const k of Object.keys(localStorage)) if (k.startsWith('blazor-resource-hash:')) localStorage.removeItem(k); } catch {}";
}
