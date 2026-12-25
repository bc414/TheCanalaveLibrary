using System.Reflection;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Element lookups many component tests share, and an editor's backup round and draft. Button text isn't a CSS selector, so a button is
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

    /// <summary>Has an editor's page back its form up now, where its timer would only ten seconds later.</summary>
    public static Task BackUpDraftAsync(this IRenderedComponent<IComponent> cut) =>
        cut.InvokeAsync(() => (Task)typeof(DraftAutosave).GetMethod("BackUpAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(cut.FindComponent<DraftAutosave>().Instance, null)!);

    /// <summary>The draft an editor's page would be backed up as now.</summary>
    public static Task<Dictionary<string, string?>> DraftAsync(this IRenderedComponent<IComponent> cut) => cut.InvokeAsync(async () =>
    {
        DraftAutosave autosave = cut.FindComponent<DraftAutosave>().Instance;
        Dictionary<string, string?> texts = await autosave.Texts(false);
        return new Dictionary<string, string?>(autosave.Fields().Concat(texts));
    });
}
