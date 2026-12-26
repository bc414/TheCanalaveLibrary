using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// A page's controls are let go once it is interactive: left held, every field and button of the site would be dead
/// without an error. Tier: RazorComponents (bUnit); which pages the server sends held is
/// <c>PrerenderedControlsTests</c>' of the integration tests.
/// </summary>
public class HeldControlsTests : BunitContext
{
    [Fact]
    public void AnInteractivePagesControls_AreNotHeld()
    {
        SetRendererInfo(new RendererInfo("Server", isInteractive: true));

        IRenderedComponent<HeldControls> cut = Render<HeldControls>(p =>
        {
            p.SetAssignedRenderMode(RenderMode.InteractiveAuto);
            p.AddChildContent("<button>Save</button>");
        });

        cut.Find("fieldset").HasAttribute("disabled").Should().BeFalse();
        cut.Markup.Should().NotContain("still loading");
    }
}
