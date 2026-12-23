using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="EditorView"/>'s content contract: <c>Html</c> is the INITIAL content only. Quill takes
/// over the rendered markup on the first render; if a later render changed it, Blazor would diff
/// nodes Quill already detached and the renderer would die (TypeError removeChild of null — the
/// WU-StoryLifecycle browser pass, 2026-09-30, hit it on the circuit after a refused story save). bUnit
/// can't run Quill, so this pins the half it can see: the rendered markup never changes after the
/// first render, whatever the consumer does with <c>Html</c>. Rule: <c>layer5-wasm.md</c>
/// §"WASM renderer vs third-party DOM", rule 3. And its read for a press: a text the browser does not
/// hand over, which a circuit ends as a cancellation, is said under the editor, and no form sends it.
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
    public async Task SetHtmlAsync_LoadsThroughQuillsConversion_NeverTheRawLoad()
    {
        IRenderedComponent<EditorView> cut = Render<EditorView>();
        const string imported = "<blockquote>\n<p>quoted</p>\n</blockquote>\n";

        await cut.InvokeAsync(() => cut.Instance.SetHtmlAsync(imported));

        JSInterop.Invocations.Should().Contain(i => i.Identifier == "canalaveEditor.loadHtml"
                                                    && Equals(i.Arguments[1], imported));
        JSInterop.Invocations.Should().NotContain(i => i.Identifier == "QuillFunctions.loadQuillHTMLContent",
            "Blazored's load assigns the HTML raw: a blockquote holding a paragraph splits and the newlines between blocks become empty paragraphs");
    }

    private const string Read = "QuillFunctions.getQuillHTML";

    private void LeaveReadsUnanswered() =>
        JSInterop.Setup<string>(Read, _ => true).SetException(new TaskCanceledException());

    [Fact]
    public async Task APreviewWhoseTextCannotBeRead_SaysSo_AndOpensNothing()
    {
        LeaveReadsUnanswered();
        IRenderedComponent<EditorView> cut = Render<EditorView>();

        await cut.FindAll("button").Single(b => b.TextContent.Trim() == "Preview").ClickAsync(new());

        cut.Find("[role='alert']").TextContent.Should().Contain(ExceptionPresenter.GenericMessage);
        cut.FindAll("[role='dialog']").Should().BeEmpty();
    }

    [Fact]
    public async Task AReadGivenUpOnAfterALaterOneWentThrough_SaysNothing()
    {
        JSRuntimeInvocationHandler<string> lost = JSInterop.Setup<string>(Read, _ => true);
        IRenderedComponent<EditorView> cut = Render<EditorView>();
        Task<string?> first = cut.InvokeAsync(cut.Instance.TryGetHtmlAsync);
        JSInterop.Setup<string>(Read, _ => true).SetResult("<p>typed</p>");
        (await cut.InvokeAsync(cut.Instance.TryGetHtmlAsync)).Should().Be("<p>typed</p>");

        lost.SetException(new TaskCanceledException());

        (await first).Should().BeNull();
        cut.FindAll("[role='alert']").Should().BeEmpty("the later press sent the text: another would send it twice");
    }

    [Fact]
    public async Task AFormWhoseTextCannotBeRead_SaysSo_AndSendsNothing()
    {
        int sent = 0;
        void Send() => sent++;
        EventCallback<string> onText = EventCallback.Factory.Create<string>(this, _ => Send());
        JSInterop.Setup<string>(Read, _ => true)
            .SetResult($"<p>{new string('a', RecommendationConstants.MinLength)}</p>"); // which opens the recommendation's save
        (string Save, IRenderedComponent<IComponent> Form)[] forms =
        [
            ("Save", Render<CommentEditor>(p => p.Add(c => c.OnSave, onText))),
            ("Send", Render<MessageComposer>(p => p.Add(c => c.OnSend, onText))),
            ("Submit Recommendation", Render<RecommendationEditor>(p => p.Add(c => c.OnSave, onText))),
            ("Save profile", Render<ProfileSettingsForm>(p => p
                .Add(c => c.OnSaveProfile, EventCallback.Factory.Create<UpdateProfileDto>(this, _ => Send())))),
        ];
        foreach ((string save, IRenderedComponent<IComponent> form) in forms)
            form.WaitForAssertion(() => form.Find($"[aria-label='{save}']").HasAttribute("disabled").Should().BeFalse(), TimeSpan.FromSeconds(5));
        LeaveReadsUnanswered();

        foreach ((string save, IRenderedComponent<IComponent> form) in forms)
        {
            await form.Find($"[aria-label='{save}']").ClickAsync(new());
            form.Find("[role='alert']").TextContent.Should().Contain(ExceptionPresenter.GenericMessage, $"of {save}");
        }

        sent.Should().Be(0);
    }
}
