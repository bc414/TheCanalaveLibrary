using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Hosts a page the way the app's router does for an in-place navigation: a <see cref="HeadOutlet"/>
/// beside it, and the auth cascade re-supplied on every host render, so the page renders once with its
/// old parameters and gets its new ones two renders later. That puts the head outlet's render of the
/// page's <c>PageTitle</c> fragment after the page's <c>OnParametersSetAsync</c> has yielded and before
/// the page renders again, the order the app's layout produced when the title read a model the
/// reload had already nulled. Re-render with a new <see cref="Page"/> to navigate.
/// </summary>
internal sealed class InPlaceNavigationHost : ComponentBase
{
    [CascadingParameter] public Task<AuthenticationState> AuthState { get; set; } = default!;

    [Parameter] public RenderFragment Page { get; set; } = default!;

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenComponent<HeadOutlet>(0);
        builder.CloseComponent();

        // A Task value always counts as changed, so every host render notifies the page first.
        builder.OpenComponent<CascadingValue<Task<AuthenticationState>>>(1);
        builder.AddComponentParameter(2, nameof(CascadingValue<object>.Value), AuthState);
        builder.AddComponentParameter(3, nameof(CascadingValue<object>.ChildContent), (RenderFragment)(layer1 =>
        {
            layer1.OpenComponent<Layer>(0);
            layer1.AddComponentParameter(1, nameof(Layer.ChildContent), (RenderFragment)(layer2 =>
            {
                layer2.OpenComponent<Layer>(0);
                layer2.AddComponentParameter(1, nameof(Layer.ChildContent), Page);
                layer2.CloseComponent();
            }));
            layer1.CloseComponent();
        }));
        builder.CloseComponent();
    }

    // One queued render each, standing in for the app's layout and error boundaries.
    private sealed class Layer : ComponentBase
    {
        [Parameter] public RenderFragment ChildContent { get; set; } = default!;

        protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddContent(0, ChildContent);
    }
}
