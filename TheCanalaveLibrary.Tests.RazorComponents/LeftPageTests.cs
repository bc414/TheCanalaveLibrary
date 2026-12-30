using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// A page that is left, through the real router and layout. A load that fails takes the page's place while its page
/// is shown, and once the reader has gone to another page it is logged and leaves that one as it is; a read
/// given up on after its time limit comes that late as a rule. An editor left for another of its own addresses goes
/// with all that was in it, and stays where its own is followed again. Tier: RazorComponents (bUnit).
/// </summary>
public class LeftPageTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALoadThatTimesOut_ShowsOnItsOwnPageAlone(bool left)
    {
        await using AnswerDesk desk = new();
        desk.HoldNext(nameof(IFanonReadService.GetMyAdoptionIndexAsync), new TimeoutException());
        IRenderedComponent<Routes> cut = await OpenAsync(desk, "/tag-adoptions");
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

    // The router keeps one page's instance for all its addresses: the New form showed the story edited before, and its save
    // made a copy (2026-10-13).
    [Theory]
    [InlineData("/story/7/edit", "/story/new")]
    [InlineData("/story/7/edit", "/story/8/edit")]
    [InlineData("/story/new", "/story/8/edit")]
    [InlineData("/story/7/chapter/new", "/story/7/chapter/1/edit")]
    [InlineData("/story/7/chapter/1/1/edit", "/story/7/chapter/1/2/edit")]
    [InlineData("/story/7/chapter/1/1/edit", "/story/8/chapter/1/1/edit")]
    [InlineData("/blog/7/edit", "/blog/new")]
    [InlineData("/news/7/edit", "/news/new")]
    [InlineData("/group/7/blog/new", "/group/8/blog/new")]
    public async Task AnEditorLeftForAnotherOfItsAddresses_IsMadeAnew_AndTheHeaderStays(string left, string shown)
    {
        await using AnswerDesk desk = new(), visit = new();
        IRenderedComponent<Routes> direct = await OpenAsync(visit, shown), cut = await OpenAsync(desk, left);
        NotificationBellInner bell = cut.FindComponent<NotificationBellInner>().Instance;
        cut.Find("article form input").Change("Typed for the one that is left");

        desk.Navigation.NavigateTo(shown);
        await desk.SettleAsync();

        AnswerDesk.Shows(cut).Should().Be(AnswerDesk.Shows(direct));
        cut.FindComponent<NotificationBellInner>().Instance.Should().BeSameAs(bell, "a press in it may still wait for its answer");
        desk.Navigation.History.Should().NotContain(move => move.Options.ForceLoad);
    }

    // As New Story in the Write menu, followed on the form of a new story: nothing has saved what is typed there.
    [Theory]
    [InlineData("/story/new")]
    [InlineData("/story/7/chapter/1/1/edit")]
    [InlineData("/blog/7/edit")]
    [InlineData("/news/7/edit")]
    [InlineData("/group/7/blog/new")]
    public async Task AnEditorWhoseOwnAddressIsFollowedAgain_StaysWithWhatIsTyped(string address)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<Routes> cut = await OpenAsync(desk, address);
        EditorView editor = cut.FindComponent<EditorView>().Instance;
        cut.Find("article form input").Change("Typed and not saved");

        desk.Navigation.NavigateTo(address);
        await desk.SettleAsync();

        cut.FindComponent<EditorView>().Instance.Should().BeSameAs(editor, "its text is in the browser alone");
        cut.Find("article form input").GetAttribute("value").Should().Be("Typed and not saved");
    }

    private static async Task<IRenderedComponent<Routes>> OpenAsync(AnswerDesk desk, string address)
    {
        desk.Renderer.SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true)); // the layout writes it
        desk.Navigation.NavigateTo(address);
        IRenderedComponent<Routes> cut = desk.Render<Routes>();
        await desk.SettleAsync();
        return cut;
    }
}
