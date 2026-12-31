using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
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
        OpensWith(new KeptText(Sent: true, Newer: false, Beside: null, BesideOf: null));
        IRenderedComponent<EditorView> cut = Render<EditorView>(p => p.Add(c => c.KeepAs, "reply:3:7"));

        cut.Find("[role=alert]").TextContent.Should().Contain("may have been sent already");

        await cut.InvokeAsync(() => cut.Instance.SetHtmlAsync(""));
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    [Fact]
    public void ANewTextThatWasNotSent_IsInItsBoxWithoutAWord()
    {
        OpensWith(new KeptText(Sent: false, Newer: false, Beside: null, BesideOf: null));

        Render<EditorView>(p => p.Add(c => c.KeepAs, "comment:3:Group:7")).FindAll("[role=alert]").Should().BeEmpty();
    }

    // It must never stand over what the site has without a word, nor be saved for that by who only came for another field.
    [Theory]
    [InlineData("<p>Stored</p>", false, "A tagline", false)]
    [InlineData("<p>Stored</p>", true, "A tagline", true)]
    [InlineData("<p>Stored</p>", false, "The tagline as it was begun on", true)]
    [InlineData("", false, "A tagline", false)]
    public void AnUnsavedEdit_IsSaidToBeOne_AndIsGivenUpOnlyOnceThatWasAskedAbout(string stored, bool newerText, string besideOf, bool newer)
    {
        OpensWith(new KeptText(Sent: false, newerText, "A new tagline", besideOf));
        IRenderedComponent<AboutMe> cut = OpenAboutMe(stored);
        string word = cut.Find("[role=alert]").TextContent;
        word.Should().Contain("This box and the tagline have changes").And.Contain("have not saved");
        word.Contains("has been changed since").Should().Be(newer);

        Press(cut, "Go back to the saved text");
        JSInterop.Invocations["canalaveEditor.loadHtml"].Should().BeEmpty();
        cut.Find("[role=dialog]").TextContent.Should().Contain("to the tagline");
        Press(cut, "Go back");

        JSInterop.Invocations["canalaveEditor.loadHtml"].Should().ContainSingle().Which.Arguments[1].Should().Be(stored);
        cut.FindAll("[role=alert]").Should().BeEmpty();
        cut.Instance.PutBack.Should().Equal("A new tagline", "A tagline");
        Told().Should().Equal((null, null));
    }

    [Fact]
    public void WhatWasTypedBesideAnUnsavedEditOnThisVisit_StaysOnceTheSavedTextIsBack()
    {
        OpensWith(new KeptText(Sent: false, Newer: false, "A new tagline", "A tagline"));
        IRenderedComponent<AboutMe> cut = OpenAboutMe("<p>Stored</p>");
        cut.Render(p => p.Add(c => c.Tagline, "Typed just now"));

        Press(cut, "Go back to the saved text");
        cut.Find("[role=dialog]").TextContent.Should().NotContain("the tagline");
        Press(cut, "Go back");

        cut.Instance.PutBack.Should().Equal("A new tagline");
    }

    // The site's own would else go under one that its member never touched.
    [Fact]
    public void WhatStandsBesideAnUnsavedEdit_AndIsAsTheSiteHasIt_IsNotSpokenOf()
    {
        OpensWith(new KeptText(Sent: false, Newer: false, "A tagline", "The tagline as it was begun on"));

        IRenderedComponent<AboutMe> cut = OpenAboutMe("<p>Stored</p>");

        cut.Find("[role=alert]").TextContent.Should().Contain("This box has changes").And.NotContain("changed since");
        cut.Instance.PutBack.Should().BeEmpty();
    }

    // Its own save, stored with a page that was gone before the answer, can have been taken for somebody's.
    [Fact]
    public void AnEditWhoseSaveGotNoAnswer_IsSaidToBePerhapsWhatIsSaved()
    {
        OpensWith(new KeptText(Sent: true, Newer: true, null, null));

        OpenAboutMe("<p>Stored</p>").Find("[role=alert]").TextContent.Should().Contain("perhaps by your own save");
    }

    [Fact]
    public void WhatTheHostHasBesideTheText_IsToldToTheBrowserOnceItIsChanged_AndAsNothingOnceItIsAsTheSiteHasIt()
    {
        IRenderedComponent<EditorView> cut = Render<EditorView>(p => p.Add(c => c.KeepAs, "comment:3:Chapter:7").Add(c => c.KeepBeside, "False"));

        foreach (string value in new[] { "False", "True", "True", "False" }) cut.Render(p => p.Add(c => c.KeepBeside, value));

        Told().Should().Equal(("True", "False"), (null, null));
    }

    // One changed back to what the page opened with counted as unchanged, and was gone (2026-12-31).
    [Fact]
    public async Task OnceAnEditIsSaved_WhatStandsBesideItIsAChangeOfWhatWasSaved()
    {
        IRenderedComponent<AboutMe> cut = OpenAboutMe("");
        cut.Render(p => p.Add(c => c.Tagline, "B"));
        cut.Render(p => p.Add(c => c.Tagline, "Typed while B was being saved"));

        await cut.InvokeAsync(() => cut.FindComponent<EditorView>().Instance.Rebase("B"));
        cut.Render(p => p.Add(c => c.Tagline, "A tagline"));
        cut.Render(p => p.Add(c => c.Tagline, "B"));

        Told().Should().Equal(("B", "A tagline"), ("Typed while B was being saved", "A tagline"), ("Typed while B was being saved", "B"),
            ("A tagline", "B"), (null, null));
    }

    /// <summary>A host that takes back what the editor hands it, as /settings does.</summary>
    private sealed class AboutMe : ComponentBase
    {
        [Parameter] public string Tagline { get; set; } = "A tagline";
        [Parameter] public string Stored { get; set; } = "";

        public List<string> PutBack { get; } = [];

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<EditorView>(0);
            builder.AddComponentParameter(1, nameof(EditorView.KeepAs), "about-me:3");
            builder.AddComponentParameter(2, nameof(EditorView.Html), Stored);
            builder.AddComponentParameter(3, nameof(EditorView.KeepBeside), Tagline);
            builder.AddComponentParameter(4, nameof(EditorView.BesideName), "the tagline");
            builder.AddComponentParameter(5, nameof(EditorView.OnKeptBeside), EventCallback.Factory.Create<string>(this, tagline => PutBack.Add(Tagline = tagline)));
            builder.CloseComponent();
        }
    }

    private IRenderedComponent<AboutMe> OpenAboutMe(string stored) => Render<AboutMe>(p => p.Add(c => c.Stored, stored));

    private IEnumerable<(string?, string?)> Told() =>
        JSInterop.Invocations["canalaveEditor.beside"].Select(i => ((string?)i.Arguments[1], (string?)i.Arguments[2]));

    private void OpensWith(KeptText kept) => JSInterop.Setup<KeptText>("canalaveEditor.start", _ => true).SetResult(kept);

    private static void Press(IRenderedComponent<AboutMe> cut, string button) =>
        cut.FindAll("button").Single(b => b.TextContent.Trim() == button).Click();
}
