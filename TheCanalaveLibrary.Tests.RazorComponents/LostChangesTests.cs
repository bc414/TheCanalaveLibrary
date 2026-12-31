using System.Text.Json;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// What was typed on a page whose circuit was gone when its connection came back went without a word (2026-12-27), and so did
/// what was typed on one that the browser threw out of a hidden tab to save memory (2026-12-30).
/// <see cref="LostChanges"/> says so on the page that took its place, and gives back the texts that the browser hands over;
/// which those are, <c>lost-changes.test.mjs</c> of the unit tests has. Tier: RazorComponents (bUnit).
/// </summary>
public class LostChangesTests : BunitContext
{
    public LostChangesTests()
    {
        Services.AddSingleton<IToastService>(new ToastService());
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public async Task EachTextIsGivenBack_AndABlankOneIsNot()
    {
        IRenderedComponent<LostChanges> cut = Render<LostChanges>();

        await GiveBackAsync(cut, ["<p><br></p>", "<p>A <em>comment</em></p>"], [" ", "A note\nof two lines"]);

        string dialog = cut.Find("[role=dialog]").InnerHtml;
        dialog.Should().Contain("<p>A <em>comment</em></p>").And.Contain("A note\nof two lines")
            .And.Contain("connection was away for too long, or your browser had closed the page");
        cut.FindAll("[role=alert]").Should().HaveCount(2, "one for each text");
        cut.FindAll("[data-only-here]").Should().BeEmpty("the tab keeps them until the dialog is closed");
    }

    [Fact]
    public async Task WhereNoTextComesWithIt_TheMemberIsToldAllTheSame()
    {
        IRenderedComponent<LostChanges> cut = Render<LostChanges>();

        await GiveBackAsync(cut, ["<p><br></p>"], []);

        cut.Find("[role=dialog] [role=alert]").TextContent.Should().Contain("connection was away for too long");
    }

    [Fact]
    public async Task TheBrowserLetsGoOfThem_OnlyOnceTheyAreClosed()
    {
        IRenderedComponent<LostChanges> cut = Render<LostChanges>();
        await GiveBackAsync(cut, [], ["A note"]);
        await GiveBackAsync(cut, [], ["A note"]); // where the answer to the start was lost, and it was made again
        cut.FindAll("[role=alert]").Should().ContainSingle();
        JSInterop.VerifyNotInvoke("canalaveLostChanges.closed");

        await cut.Find("[role=dialog] button").ClickAsync(new());

        cut.FindAll("[role=dialog]").Should().BeEmpty();
        JSInterop.VerifyInvoke("canalaveLostChanges.closed");
    }

    [Fact]
    public void TheBrowserKeepsThem_UnderTheMember()
    {
        this.AddAuthorization().SignInAs(42);

        Render<LostChanges>();

        JSInterop.VerifyInvoke("canalaveLostChanges.start").Arguments[1].Should().Be("lost:42");
    }

    /// <summary>The script knows by the mark which texts of any other notice are nowhere else.</summary>
    [Fact]
    public async Task ATextThatANoticeAloneHas_IsMarked_InTheShapeTheScriptReads()
    {
        IRenderedComponent<NoticeDialog> cut = Render<NoticeDialog>(p => p.Add(n => n.Title, "Your comment"));

        await cut.InvokeAsync(() => cut.Instance.Show("It was not saved.", isSessionExpired: false, "<p>A comment</p>", "A reason"));

        cut.FindAll("[data-only-here]").Select(box => (box.LocalName, box.FirstElementChild?.InnerHtml.Trim() ?? box.TextContent))
            .Should().Equal(("div", "<p>A comment</p>"), ("p", "A reason"));
    }

    private static Task GiveBackAsync(IRenderedComponent<LostChanges> cut, string[] html, string[] text) =>
        cut.InvokeAsync(() => cut.Instance.GiveBack(new Kept(JsonSerializer.SerializeToUtf8Bytes(new { html, text }))));

    /// <summary>What the browser hands over, as the script wrote it.</summary>
    private sealed class Kept(byte[] json) : IJSStreamReference
    {
        public long Length => json.Length;

        public ValueTask<Stream> OpenReadStreamAsync(long maxAllowedSize = 512000, CancellationToken cancellationToken = default) =>
            new(new MemoryStream(json));

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => throw new NotSupportedException();

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new NotSupportedException();

        public ValueTask DisposeAsync() => default;
    }
}
