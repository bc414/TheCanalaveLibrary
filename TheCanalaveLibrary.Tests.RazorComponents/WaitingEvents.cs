using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Takes the place of bUnit's methods of the same names in every test here, since the compiler finds this namespace's
/// first. Each comes back once the handler has run up to its first wait and the page is drawn. bUnit's own only queue the
/// event while the renderer's dispatcher is busy, as a timer's tick or an editor's disposal keeps it for a moment, a
/// longer one on a loaded machine, and the test then asserts on the page as it was before its click.
/// <see cref="WaitingEventsTests"/> finds a test that raises an event past these.
/// </summary>
internal static class WaitingEvents
{
    /// <summary>How long every wait of these tests lasts at most, and a browser call that a test leaves unanswered: bUnit's
    /// own second is too short for a loaded machine, and so were ten.</summary>
    [ModuleInitializer]
    internal static void SetWaitTimeout() => BunitContext.DefaultWaitTimeout = TimeSpan.FromMinutes(1);

    public static void Click(this IElement on, MouseEventArgs? args = null) => _ = on.ClickAsync(args);
    public static Task ClickAsync(this IElement on, MouseEventArgs? args = null) => on.TriggerEventAsync("onclick", args ?? new());

    public static void Submit(this IElement on) => _ = on.SubmitAsync();
    public static Task SubmitAsync(this IElement on) => on.TriggerEventAsync("onsubmit", EventArgs.Empty);

    public static void Change(this IElement on, ChangeEventArgs args) => _ = on.ChangeAsync(args);
    public static Task ChangeAsync(this IElement on, ChangeEventArgs args) => on.TriggerEventAsync("onchange", args);
    public static void Change<T>(this IElement on, T value) => _ = on.ChangeAsync(value);
    public static Task ChangeAsync<T>(this IElement on, T value) => Begun(on, () => EventHandlerDispatchExtensions.ChangeAsync(on, value));

    public static void Input(this IElement on, ChangeEventArgs args) => _ = on.InputAsync(args);
    public static Task InputAsync(this IElement on, ChangeEventArgs args) => on.TriggerEventAsync("oninput", args);
    public static void Input<T>(this IElement on, T value) => _ = on.InputAsync(value);
    public static Task InputAsync<T>(this IElement on, T value) => Begun(on, () => EventHandlerDispatchExtensions.InputAsync(on, value));

    public static void KeyDown(this IElement on, KeyboardEventArgs args) => _ = on.TriggerEventAsync("onkeydown", args);
    public static void FocusOut(this IElement on) => _ = on.TriggerEventAsync("onfocusout", new FocusEventArgs());
    public static void DragStart(this IElement on) => _ = on.TriggerEventAsync("ondragstart", new DragEventArgs());
    public static void Drop(this IElement on) => _ = on.TriggerEventAsync("ondrop", new DragEventArgs());

    public static void TriggerEvent(this IElement on, string name, EventArgs args) => _ = on.TriggerEventAsync(name, args);
    public static Task TriggerEventAsync(this IElement on, string name, EventArgs args) =>
        Begun(on, () => TriggerEventDispatchExtensions.TriggerEventAsync(on, name, args));

    /// <summary>Clicks the button as it is drawn now, whenever it is called: the browser of a circuit shows a button as it was
    /// for as long as an answer is on its way, and a press on it runs the handler it was drawn with, which bUnit lets go with
    /// the next render. Once the component that drew the button has left the page Blazor drops the press, and so does this.</summary>
    public static Func<Task> AsDrawn(this IElement button)
    {
        BunitContext context = button.Owner!.Context.GetService<BunitContext>()!;
        IDictionary renderers(string field) => (IDictionary)typeof(Renderer).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(context.Renderer)!;
        ITuple handler = (ITuple)renderers("_eventBindings")[ulong.Parse(button.GetAttribute("blazor:onclick")!)]!;
        (int drawnBy, EventCallback click) = ((int)handler[0]!, (EventCallback)handler[1]!);
        return () => Begun(context, context.Renderer.Dispatcher.InvokeAsync(() =>
            renderers("_componentStateById").Contains(drawnBy) ? click.InvokeAsync(new MouseEventArgs()) : Task.CompletedTask));
    }

    public static Task InvokeAsync<TComponent>(this IRenderedComponent<TComponent> cut, Action work) where TComponent : IComponent =>
        Begun(cut.Services.GetRequiredService<BunitContext>(), RenderedComponentInvokeAsyncExtensions.InvokeAsync(cut, work));

    public static Task<T> InvokeAsync<TComponent, T>(this IRenderedComponent<TComponent> cut, Func<T> work) where TComponent : IComponent =>
        Begun(cut.Services.GetRequiredService<BunitContext>(), RenderedComponentInvokeAsyncExtensions.InvokeAsync(cut, work));

    public static Task InvokeAsync<TComponent>(this IRenderedComponent<TComponent> cut, Func<Task> work) where TComponent : IComponent =>
        Begun(cut.Services.GetRequiredService<BunitContext>(), RenderedComponentInvokeAsyncExtensions.InvokeAsync(cut, work));

    public static Task<T> InvokeAsync<TComponent, T>(this IRenderedComponent<TComponent> cut, Func<Task<T>> work) where TComponent : IComponent =>
        Begun(cut.Services.GetRequiredService<BunitContext>(), RenderedComponentInvokeAsyncExtensions.InvokeAsync(cut, work));

    private const string NoTimeOfItsOwn = "A wait lasts for DefaultWaitTimeout: a shorter one fails on a loaded machine.";

    [Obsolete(NoTimeOfItsOwn, error: true)]
    public static void WaitForState<T>(this IRenderedComponent<T> cut, Func<bool> holds, TimeSpan timeout) where T : IComponent => throw new NotSupportedException();

    [Obsolete(NoTimeOfItsOwn, error: true)]
    public static void WaitForAssertion<T>(this IRenderedComponent<T> cut, Action assertion, TimeSpan timeout) where T : IComponent => throw new NotSupportedException();

    /// <summary>Disposes every component, as leaving the page does. bUnit's <c>DisposeComponentsAsync</c> alone disposes none
    /// while the dispatcher is busy, and says nothing.</summary>
    public static Task LeaveAsync(this BunitContext context) => context.Renderer.Dispatcher.InvokeAsync(context.DisposeComponentsAsync);

    private static Task Begun(IElement on, Func<Task> raise)
    {
        BunitContext context = on.Owner!.Context.GetService<BunitContext>()!; // the event may take the element off the page
        Task raised = Begun(context, raise());
        if (raised.IsFaulted) raised.GetAwaiter().GetResult();
        return raised;
    }

    private static TTask Begun<TTask>(BunitContext context, TTask raised) where TTask : Task
    {
        // The dispatcher takes its work in turn, so this has run only once the handler has.
        if (!raised.IsCompleted) context.Renderer.Dispatcher.InvokeAsync(() => { }).GetAwaiter().GetResult();
        return raised;
    }
}
