using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Rendering;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="ChapterPropertiesForm"/> (WU6). ChapterPropertiesForm has no
/// @inject (presentational) — no DI setup needed except EditorView JS interop (Loose mode).
/// Tier: RazorComponents (bUnit).
/// </summary>
public class ChapterPropertiesFormTests : BunitContext
{
    public ChapterPropertiesFormTests()
    {
        // EditorView (Blazored.TextEditor / Quill.js) makes JS calls on render. Loose mode
        // accepts any JS invocation without throwing (no JS interpreter in bUnit).
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private static ChapterEditorViewModel MakeValidViewModel() => new()
    {
        Title = "Chapter One",
        ChapterText = "<p>Once upon a time.</p>"
    };

    [Fact]
    public void Form_Renders_TitleInput()
    {
        IRenderedComponent<ChapterPropertiesForm> cut = Render<ChapterPropertiesForm>(p => p
            .Add(f => f.ViewModel, MakeValidViewModel())
            .Add(f => f.OnValidSubmit, () => { }));

        cut.Find("input[placeholder='Chapter title']").Should().NotBeNull();
    }

    // Every EditorView (Top/Bottom Author's Note, Chapter Text) renders its own Quill toolbar,
    // which includes a real <select class="ql-header"> — present regardless of IsPrimary. These
    // two tests care about the Rating picker specifically, so they exclude Quill's own selects.
    private static IEnumerable<IElement> NonQuillSelects(IRenderedComponent<ChapterPropertiesForm> cut) =>
        cut.FindAll("select").Where(s => !(s.GetAttribute("class") ?? "").Contains("ql-header"));

    [Fact]
    public void Form_IsPrimary_ShowsInheritedRatingText_NoSelect()
    {
        IRenderedComponent<ChapterPropertiesForm> cut = Render<ChapterPropertiesForm>(p => p
            .Add(f => f.ViewModel, MakeValidViewModel())
            .Add(f => f.OnValidSubmit, () => { })
            .Add(f => f.IsPrimary, true));

        cut.Markup.Should().Contain("primary invariant");
        NonQuillSelects(cut).Should().BeEmpty("the primary version inherits the story's rating - no picker");
    }

    // Such a default version keeps its story from being rated lower, and only the picker takes its rating away. A rating the
    // story was raised past since is shown too, where the select was blank.
    [Theory]
    [InlineData(true, Rating.T, new[] { "", "T" })]
    [InlineData(true, Rating.M, new[] { "", "T", "M" })]
    [InlineData(true, Rating.E, new[] { "", "E", "T" })]
    [InlineData(false, Rating.M, new[] { "", "T", "M" })]
    public void Form_WithARatingOfItsOwn_ShowsIt_OffersTheStorysInstead_AndStaysOnceItIsTaken(bool isPrimary, Rating storyRating, string[] offered)
    {
        ChapterEditorViewModel viewModel = MakeValidViewModel();
        viewModel.Rating = Rating.T;
        IRenderedComponent<ChapterPropertiesForm> cut = Render<ChapterPropertiesForm>(p => p
            .Add(f => f.ViewModel, viewModel)
            .Add(f => f.OnValidSubmit, () => { })
            .Add(f => f.StoryRating, storyRating)
            .Add(f => f.IsPrimary, isPrimary));

        IElement picker = NonQuillSelects(cut).Should().ContainSingle().Which;
        picker.GetAttribute("value").Should().Be("T");
        picker.QuerySelectorAll("option").Select(o => o.GetAttribute("value")).Should().Equal(offered);

        NonQuillSelects(cut).Single().Change("");
        cut.Render();
        viewModel.Rating.Should().BeNull();
        NonQuillSelects(cut).Should().ContainSingle();
    }

    // A choice can change the list, and without keys the browser's selection keeps its place in it, where another rating then
    // stands: the author chose T and saw M. bUnit's select has no such selection to lose, so this looks for the keys.
    [Fact]
    public void RatingOptions_AreKeyed_SoTheChosenOneStaysSelected_WhenTheListChanges()
    {
        ChapterEditorViewModel viewModel = MakeValidViewModel();
        viewModel.Rating = Rating.E;
        IRenderedComponent<ChapterPropertiesForm> cut = Render<ChapterPropertiesForm>(p => p
            .Add(f => f.ViewModel, viewModel)
            .Add(f => f.OnValidSubmit, () => { })
            .Add(f => f.StoryRating, Rating.T)
            .Add(f => f.IsPrimary, false));

        RenderTreeBuilder options = new();
        cut.FindComponent<InputSelect<Rating?>>().Instance.ChildContent!(options);

#pragma warning disable BL0006 // the framework's own render tree: nothing else in this tier shows a key
        options.GetFrames().Array.Where(f => f.ElementName == "option").Select(f => f.ElementKey)
            .Should().Equal(null, Rating.E, Rating.T, Rating.M);
#pragma warning restore BL0006
    }

    [Fact]
    public void Form_NotPrimary_ShowsRatingSelect()
    {
        IRenderedComponent<ChapterPropertiesForm> cut = Render<ChapterPropertiesForm>(p => p
            .Add(f => f.ViewModel, MakeValidViewModel())
            .Add(f => f.OnValidSubmit, () => { })
            .Add(f => f.IsPrimary, false));

        NonQuillSelects(cut).Should().NotBeEmpty();
    }

    [Fact]
    public void Form_VersionCountGreaterThanOne_ShowsVersionNameInput()
    {
        IRenderedComponent<ChapterPropertiesForm> cut = Render<ChapterPropertiesForm>(p => p
            .Add(f => f.ViewModel, MakeValidViewModel())
            .Add(f => f.OnValidSubmit, () => { })
            .Add(f => f.VersionCount, 2));

        cut.Markup.Should().Contain("Version Name");
    }

    [Fact]
    public void AllFields_HaveAccessibleNames()
    {
        // WU-A11y (Structure), 2026-07-31 — the second-densest orphan-label file in the pre-fix
        // survey (6 of 43), and the one that established the role="group"/aria-labelledby
        // composite pattern (Top/Bottom Author's Note, Chapter Text, Version Rating all wrap
        // EditorView or a conditionally-absent control). IsPrimary=false + VersionCount=2 render
        // every optional field. See AccessibleNameAssertions for what this catches beyond
        // check-a11y.ps1's static gates.
        IRenderedComponent<ChapterPropertiesForm> cut = Render<ChapterPropertiesForm>(p => p
            .Add(f => f.ViewModel, MakeValidViewModel())
            .Add(f => f.OnValidSubmit, () => { })
            .Add(f => f.IsPrimary, false)
            .Add(f => f.VersionCount, 2));

        AccessibleNameAssertions.AllFieldsHaveAccessibleNames(cut);
    }

    // ── ErrorAlert's Sign in (the WU-ErrorHandling2 follow-up; test added by the WU-TrackerFixes review fixes) ──

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void ServerError_OffersSignIn_OnlyForAnExpiredSession(bool sessionExpired, int signInLinks)
    {
        ChapterEditorViewModel vm = MakeValidViewModel();
        vm.ShowServerError(sessionExpired ? new SessionExpiredException() : new UnauthorizedAccessException());

        IRenderedComponent<ChapterPropertiesForm> cut = Render<ChapterPropertiesForm>(p => p
            .Add(f => f.ViewModel, vm)
            .Add(f => f.OnValidSubmit, () => { }));

        cut.FindAll("[role='alert']").Should().ContainSingle("the refusal renders through one ErrorAlert");
        cut.SignInLinks().Should().Be(signInLinks);
    }
}
