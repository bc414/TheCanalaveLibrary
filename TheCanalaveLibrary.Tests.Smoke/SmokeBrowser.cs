using System.Text.Json;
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

    // The installed Google Chrome: no browser download, the same browser the Playwright MCP servers drive.
    public static Task<IBrowser> LaunchAsync(IPlaywright playwright) =>
        playwright.Chromium.LaunchAsync(new() { Channel = "chrome" });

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
        await page.GotoAsync(Host.BaseUrl + "/");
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
