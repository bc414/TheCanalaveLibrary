using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="StoryTitlePicker"/> (WU42) — the reusable title-search typeahead
/// (Story Lineage's target picker; also retrofits Groups' add-story entry). Wraps
/// <c>CanalaveTypeahead</c> internally (in-house, Global Flip wave), same as <see cref="TagSelector"/>.
///
/// <b>What is NOT tested here:</b> picking a story via the typeahead (keyboard input → search →
/// selection → <see cref="StoryTitlePicker.OnStorySelected"/> firing) requires JavaScript
/// simulation that bUnit doesn't drive reliably — same documented limitation as
/// <c>TagSelectorTests</c>. The search itself (<c>ILike</c> substring, cap, content-rating filter)
/// is covered at the Integration tier (<c>StoryLineageServiceTests.SearchStoriesByTitle_*</c>); the
/// add-via-typeahead path is covered by manual/live-browser verification.
///
/// JSInterop is configured with <see cref="JSRuntimeMode.Loose"/> so any residual
/// JS focus calls don't cause the test to throw.
/// Tier: RazorComponents (bUnit, no host or DB).
/// </summary>
public class StoryTitlePickerTests : BunitContext
{
    public StoryTitlePickerTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddScoped<IStoryReadService>(_ => new FakeStoryReadService());
    }

    [Fact]
    public void StoryTitlePicker_Renders_WithPlaceholder()
    {
        IRenderedComponent<StoryTitlePicker> cut = Render<StoryTitlePicker>(p => p
            .Add(c => c.Placeholder, "Type to search for a story...")
            .Add(c => c.OnStorySelected, (StoryTitleSearchDto _) => { }));

        cut.Find("input").GetAttribute("placeholder").Should().Be("Type to search for a story...");
    }
}
