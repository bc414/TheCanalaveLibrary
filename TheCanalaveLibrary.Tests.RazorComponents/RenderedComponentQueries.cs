using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Element lookups many component tests share. Button text isn't a CSS selector, so a button is
/// found by its exact trimmed text rather than a brittle <c>:contains()</c> compound selector.
/// </summary>
public static class RenderedComponentQueries
{
    public static IElement FindButton<TComponent>(this IRenderedComponent<TComponent> cut, string text)
        where TComponent : IComponent =>
        cut.FindAll("button").First(b => b.TextContent.Trim() == text);

    /// <summary>How many "Sign in" links the render shows, such as the one ErrorAlert offers.</summary>
    public static int SignInLinks<TComponent>(this IRenderedComponent<TComponent> cut)
        where TComponent : IComponent =>
        cut.FindAll("a").Count(a => a.TextContent.Trim() == "Sign in");
}
