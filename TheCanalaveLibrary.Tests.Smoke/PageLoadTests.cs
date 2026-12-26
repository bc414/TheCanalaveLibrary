using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.Playwright;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.Smoke;

public sealed class PageTable
{
    /// <summary>
    /// The tables hold exactly the routes the server serves, and an interactive one only where the
    /// interactive router can find its page: a Server-assembly page rendered interactively is replaced
    /// by Not Found, with no error to see.
    /// </summary>
    [Fact]
    public void AccountsForEveryRoute()
    {
        Assert.Equal(RoutesIn(typeof(Program), typeof(SharedUIAssemblyIdentifier), typeof(WasmClientAssemblyIdentifier)),
            SmokePages.Routes.Order());
        Assert.Empty(SmokePages.InteractiveRoutes.Except(RoutesIn(typeof(SharedUIAssemblyIdentifier), typeof(WasmClientAssemblyIdentifier))));
    }

    private static IEnumerable<string> RoutesIn(params Type[] assemblyMarkers) => assemblyMarkers
        .SelectMany(marker => marker.Assembly.GetTypes())
        .SelectMany(type => type.GetCustomAttributes<RouteAttribute>())
        .Select(route => route.Template)
        .Order();
}

// Every interactive page in each render mode, on a first visit and on a cached revisit, one class each.

public sealed class ServerFirstVisit(SmokeBrowser browser) : IClassFixture<SmokeBrowser>
{
    [Theory, MemberData(nameof(SmokePages.InteractiveVisits), MemberType = typeof(SmokePages))]
    public async Task PageLoads(string path, string viewer)
    {
        await using IBrowserContext context = await browser.FirstVisitContextAsync(viewer, Mode.Server);
        await PageLoad.AssertLoadsAsync(context, browser.Host.Url(path), Mode.Server, 200);
    }
}

public sealed class WebAssemblyFirstVisit(SmokeBrowser browser) : IClassFixture<SmokeBrowser>
{
    [Theory, MemberData(nameof(SmokePages.InteractiveVisits), MemberType = typeof(SmokePages))]
    public async Task PageLoads(string path, string viewer)
    {
        await using IBrowserContext context = await browser.FirstVisitContextAsync(viewer, Mode.WebAssembly);
        await PageLoad.AssertLoadsAsync(context, browser.Host.Url(path), Mode.WebAssembly, 200);
    }
}

public sealed class ServerRevisit(SmokeBrowser browser) : IClassFixture<SmokeBrowser>
{
    [Theory, MemberData(nameof(SmokePages.InteractiveVisits), MemberType = typeof(SmokePages))]
    public async Task PageLoads(string path, string viewer) =>
        await PageLoad.AssertLoadsAsync(await browser.RevisitContextAsync(viewer, Mode.Server), browser.Host.Url(path), Mode.Server, 200);
}

public sealed class WebAssemblyRevisit(SmokeBrowser browser) : IClassFixture<SmokeBrowser>
{
    [Theory, MemberData(nameof(SmokePages.InteractiveVisits), MemberType = typeof(SmokePages))]
    public async Task PageLoads(string path, string viewer) =>
        await PageLoad.AssertLoadsAsync(await browser.RevisitContextAsync(viewer, Mode.WebAssembly), browser.Host.Url(path), Mode.WebAssembly, 200);
}

// Pages with no render mode: one first visit each.
public sealed class ServerRenderedPages(SmokeBrowser browser) : IClassFixture<SmokeBrowser>
{
    [Theory, MemberData(nameof(SmokePages.StaticVisits), MemberType = typeof(SmokePages))]
    public async Task PageLoads(string path, string viewer, int status)
    {
        await using IBrowserContext context = await browser.FirstVisitContextAsync(viewer, Mode.Static);
        await PageLoad.AssertLoadsAsync(context, browser.Host.Url(path), Mode.Static, status);
    }

    public static TheoryData<string> TwoFactorSignIn() => new(SmokePages.TwoFactorSignIn);

    /// <summary>A two-factor sign-in's pages, reached the way a member reaches them: a password sign-in first.</summary>
    [Theory, MemberData(nameof(TwoFactorSignIn))]
    public async Task TwoFactorSignInPageLoads(string path)
    {
        await using IBrowserContext context = await browser.FirstVisitContextAsync(SmokeHost.Anonymous, Mode.Static);
        IPage login = await context.NewPageAsync();
        await SmokeBrowser.GotoAsync(login, browser.Host.Url("/Account/Login"));
        // The dev seeder's address and password for every account it makes.
        await login.GetByLabel("Email", new() { Exact = true }).FillAsync($"{SmokePages.TwoFactor.ToLowerInvariant()}@example.com");
        await login.GetByLabel("Password", new() { Exact = true }).FillAsync("Password123!");
        await login.GetByRole(AriaRole.Button, new() { Name = "Log in", Exact = true }).ClickAsync();
        // Not WaitForURLAsync, whose client-side wait can miss a load that ends as it starts listening.
        await Assertions.Expect(login).ToHaveURLAsync(new Regex("/Account/LoginWith2fa"), new() { Timeout = 30_000 });
        await login.CloseAsync();

        await PageLoad.AssertLoadsAsync(context, browser.Host.Url(path), Mode.Static, 200);
    }

    /// <summary>A load that Chrome gives up fails, never tried again, and says what else was open and what Chrome logged.</summary>
    [Fact]
    public async Task ALoadThatIsAborted_FailsWithWhatElseWasOpenAndWhatChromeLogged()
    {
        await using IBrowserContext context = await browser.FirstVisitContextAsync(SmokeHost.Anonymous, Mode.Static);
        IPage other = await context.NewPageAsync();
        await SmokeBrowser.GotoAsync(other, browser.Host.Url("/Account/Register"));
        // One console message is as many lines of Chrome's log as it has, and only the first says that it is a page's.
        await other.EvaluateAsync("() => console.log('said by a page\\n'.repeat(50))");
        int asked = 0;
        await context.RouteAsync("**/Account/Login", route => { asked++; return route.AbortAsync("aborted"); });

        Exception failure = await Assert.ThrowsAnyAsync<Exception>(
            () => PageLoad.AssertLoadsAsync(context, browser.Host.Url("/Account/Login"), Mode.Static, 200));

        Assert.Contains("never answered: net::ERR_ABORTED", failure.Message);
        Assert.Contains("/Account/Register, asked for at", failure.Message);
        Assert.Matches(@"\.cc:\d+\]", failure.Message); // each line of Chrome's own names its place in Chrome's code
        Assert.DoesNotContain("said by a page", failure.Message);
        Assert.Equal(1, asked);
    }
}
