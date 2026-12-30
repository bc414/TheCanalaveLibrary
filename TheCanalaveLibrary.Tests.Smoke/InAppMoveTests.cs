using Microsoft.Playwright;

namespace TheCanalaveLibrary.Tests.Smoke;

/// <summary>
/// In-app moves that no full load makes. To a gated page by a viewer it denies: the interactive router
/// decides, not the server. A role-gated page once ran its moderator-only read on WASM, whose 403 reached the
/// error boundary. And from one address of an editor's page to another: Blazor once changed in place what Quill had
/// taken over, which ended the WASM renderer (2026-07-13).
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

    [Theory]
    [InlineData("/story/new", "/story/{story}/edit", Mode.Server)]
    [InlineData("/story/new", "/story/{story}/edit", Mode.WebAssembly)]
    [InlineData("/story/{story}/chapter/1/edit", "/story/{story}/chapter/3/2/edit", Mode.Server)]
    [InlineData("/story/{story}/chapter/1/edit", "/story/{story}/chapter/3/2/edit", Mode.WebAssembly)]
    public async Task ToAnotherAddressOfAnEditorLoads(string from, string to, Mode mode)
    {
        await using IBrowserContext context = await browser.FirstVisitContextAsync("AuthorAlpha", mode);
        await PageLoad.AssertLoadsAsync(context, browser.Host.Url(from), mode, 200, browser.Host.Url(to));
    }
}
