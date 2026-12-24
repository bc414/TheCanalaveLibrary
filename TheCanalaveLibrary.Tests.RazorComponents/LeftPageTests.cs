using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// A page's load that fails, through the real router and layout: while its page is shown the failure takes the
/// page's place, and once the reader has gone to another page it is logged and leaves that one as it is. A read
/// given up on after its time limit comes that late as a rule. Tier: RazorComponents (bUnit).
/// </summary>
public class LeftPageTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALoadThatTimesOut_ShowsOnItsOwnPageAlone(bool left)
    {
        await using AnswerDesk desk = new();
        desk.Renderer.SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true)); // the layout writes it
        desk.HoldNext(nameof(IFanonReadService.GetMyAdoptionIndexAsync), new TimeoutException());
        desk.Navigation.NavigateTo("/tag-adoptions");
        IRenderedComponent<Routes> cut = desk.Render<Routes>();
        await desk.SettleAsync();
        if (left)
        {
            desk.Navigation.NavigateTo("/welcome");
            await desk.SettleAsync();
        }

        await desk.ReleaseAsync();

        cut.FindAll("[data-error-boundary=page]").Should().HaveCount(left ? 0 : 1);
        cut.Find("article").TextContent.Contains("Your account is ready").Should().Be(left);
        desk.Log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Exception is TimeoutException);
    }
}
