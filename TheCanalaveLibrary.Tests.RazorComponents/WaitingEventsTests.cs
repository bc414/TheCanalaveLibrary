using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// The tests' own guard against asserting on a page that has not been drawn yet, which made a component test fail now and
/// then in a run of the whole tier (2026-12-24). Tier: RazorComponents (bUnit).
/// </summary>
public class WaitingEventsTests : BunitContext
{
    private static readonly Dictionary<string, Action<IRenderedComponent<IComponent>, Func<Task>>> Raising = new()
    {
        ["Click"] = (cut, _) => cut.Find("button").Click(),
        ["InvokeAsync"] = (cut, handler) => cut.InvokeAsync(handler),
        ["InvokeAsync, of what has no task"] = (cut, handler) => cut.InvokeAsync(() => { _ = handler(); }),
    };

    public static TheoryData<string> Ways() => [.. Raising.Keys];

    [Theory]
    [MemberData(nameof(Ways))]
    public async Task AnEventRaisedWhileTheDispatcherIsBusy_IsHandledUpToItsFirstWait_BeforeTheTestGoesOn(string way)
    {
        TaskCompletionSource answer = new();
        bool handled = false;
        Task handler()
        {
            handled = true;
            return answer.Task;
        }
        IRenderedComponent<IComponent> cut = Render(b =>
        {
            b.OpenElement(0, "button");
            b.AddAttribute(1, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, handler));
            b.CloseElement();
        });
        await KeepTheDispatcherBusyAsync();

        Raising[way](cut, handler);

        handled.Should().BeTrue();
        answer.SetResult();
    }

    private sealed class Page : ComponentBase, IDisposable
    {
        [Parameter] public Action OnLeft { get; set; } = null!;

        public void Dispose() => OnLeft();
    }

    [Fact]
    public async Task LeavingWhileTheDispatcherIsBusy_DisposesThePage()
    {
        bool left = false;
        Render<Page>(p => p.Add(c => c.OnLeft, () => left = true));
        await KeepTheDispatcherBusyAsync();

        await this.LeaveAsync();

        left.Should().BeTrue();
    }

    private async Task KeepTheDispatcherBusyAsync()
    {
        TaskCompletionSource busy = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(() => Renderer.Dispatcher.InvokeAsync(() =>
        {
            busy.SetResult();
            Thread.Sleep(300);
        }));
        await busy.Task;
    }

    // The compiler takes bUnit's method for an event that WaitingEvents does not name, and says nothing.
    [Fact]
    public void NoTestRaisesAnEvent_PastWaitingEvents()
    {
        using PEReader file = new(File.OpenRead(typeof(WaitingEvents).Assembly.Location));
        MetadataReader assembly = file.GetMetadataReader();
        string[] bUnits = [typeof(EventHandlerDispatchExtensions).Name, typeof(TriggerEventDispatchExtensions).Name];

        assembly.MemberReferences.Select(assembly.GetMemberReference)
            .Where(m => m.Parent.Kind == HandleKind.TypeReference
                && bUnits.Contains(assembly.GetString(assembly.GetTypeReference((TypeReferenceHandle)m.Parent).Name)))
            .Select(m => assembly.GetString(m.Name)).Distinct()
            .Should().BeEquivalentTo(["TriggerEventAsync", "ChangeAsync", "InputAsync"], "WaitingEvents calls these, and a test's event is added there");
    }
}
