using Microsoft.Playwright;

namespace TheCanalaveLibrary.Tests.Smoke;

/// <summary>
/// An in-app move to a gated page by a viewer it denies, which a full load never makes: the interactive router
/// decides, not the server. A role-gated page once ran its moderator-only read on WASM, whose 403 reached the
/// error boundary.
/// </summary>
public sealed class InAppMove(SmokeBrowser browser) : IClassFixture<SmokeBrowser>
{
    public static TheoryData<string, string, Mode> DeniedMoves() => new()
    {
        { "/news/{announcement}/edit", "TestUser", Mode.Server },
        { "/news/{announcement}/edit", "TestUser", Mode.WebAssembly },
        { "/settings", SmokeHost.Anonymous, Mode.Server },
        { "/settings", SmokeHost.Anonymous, Mode.WebAssembly },
    };

    [Theory, MemberData(nameof(DeniedMoves))]
    public async Task ToADeniedPageLoads(string path, string viewer, Mode mode)
    {
        await using IBrowserContext context = await browser.FirstVisitContextAsync(viewer, mode);
        await PageLoad.AssertLoadsAsync(context, browser.Host.Url("/news"), mode, 200, browser.Host.Url(path));
    }
}
