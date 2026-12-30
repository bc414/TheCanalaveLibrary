using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="EditorView"/>'s content contract: <c>Html</c> is the INITIAL content only. Quill takes
/// over the rendered markup on the first render; if a later render changed it, Blazor would diff
/// nodes Quill already detached and the renderer would die (TypeError removeChild of null — the
/// WU-StoryLifecycle browser pass, 2026-09-30, hit it on the circuit after a refused story save). bUnit
/// can't run Quill, so this pins the half it can see: the rendered markup never changes after the
/// first render, whatever the consumer does with <c>Html</c>. Rule: <c>layer5-wasm.md</c>
/// §"WASM renderer vs third-party DOM".
/// Tier: RazorComponents (bUnit, loose JS interop).
/// </summary>
public class EditorViewTests : BunitContext
{
    public EditorViewTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public void Html_RendersAsTheInitialContent()
    {
        IRenderedComponent<EditorView> cut = Render<EditorView>(p => p.Add(c => c.Html, "<p>first draft</p>"));

        cut.Markup.Should().Contain("<p>first draft</p>");
    }

    [Fact]
    public void Html_ChangedAfterTheFirstRender_DoesNotReachTheQuillOwnedMarkup()
    {
        IRenderedComponent<EditorView> cut = Render<EditorView>(p => p.Add(c => c.Html, "<p>first draft</p>"));

        cut.Render(p => p.Add(c => c.Html, "<p>pulled back from the editor</p>"));

        cut.Markup.Should().Contain("<p>first draft</p>");
        cut.Markup.Should().NotContain("pulled back from the editor",
            "re-rendering the content Quill owns is the removeChild crash; SetHtmlAsync is the way to change it");
    }

    [Fact]
    public async Task SetHtmlAsync_HandsTheTextToTheEditorThereIs()
    {
        IRenderedComponent<EditorView> cut = Render<EditorView>();
        const string imported = "<blockquote>\n<p>quoted</p>\n</blockquote>\n";

        await cut.InvokeAsync(() => cut.Instance.SetHtmlAsync(imported));

        JSInterop.Invocations.Should().Contain(i => i.Identifier == "canalaveEditor.loadHtml"
                                                    && Equals(i.Arguments[1], imported));
    }

    [Fact]
    public void EachButtonOfTheToolbar_HasANameToHearAndToSee_AndSubmitsNoForm()
    {
        IRenderedComponent<EditorView> cut = Render<EditorView>();

        IReadOnlyList<IElement> buttons = cut.FindAll(".ql-formats button");
        buttons.Select(b => b.GetAttribute("aria-label")).Should().HaveCount(9).And.OnlyHaveUniqueItems().And.NotContainNulls();
        buttons.Should().OnlyContain(b => b.GetAttribute("title") == b.GetAttribute("aria-label") && b.GetAttribute("type") == "button");
    }

    // rich-text-editor.test.mjs holds when the browser answers so.
    [Fact]
    public async Task ATextThatMayHaveBeenSentAlready_IsSaidToBe_UntilTheBoxIsEmptied()
    {
        JSInterop.Setup<bool?>("canalaveEditor.start", _ => true).SetResult(true);
        IRenderedComponent<EditorView> cut = Render<EditorView>(p => p.Add(c => c.KeepAs, "reply:3:7"));

        cut.Find("[role=alert]").TextContent.Should().Contain("may have been sent already");

        await cut.InvokeAsync(() => cut.Instance.SetHtmlAsync(""));
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }
}
