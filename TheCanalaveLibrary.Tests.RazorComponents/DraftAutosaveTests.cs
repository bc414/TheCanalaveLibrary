using System.Text.Json;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Tests for <see cref="DraftAutosave"/> restore behaviour (error-handling.md §"Editor draft
/// safety") over bUnit's JSInterop stand-in for device-store.js:
/// a leftover localStorage draft that differs from the loaded content offers a restore banner;
/// Restore hands the fields back to the editor; Discard clears the device copy; a backup
/// identical to the loaded content is silently cleared (nothing unsaved to offer). A call the browser
/// never answers, which the circuit ends as a cancellation, costs neither the stored draft nor the
/// backups after it.
/// </summary>
public class DraftAutosaveTests : BunitContext
{
    private const string Key = "draft:test:1";

    public DraftAutosaveTests()
    {
        Services.AddScoped<DeviceStore>();
        Services.AddSingleton<IToastService>(new ToastService());
        Services.AddLogging();
    }

    private static string EnvelopeJson(Dictionary<string, string?> fields)
        => JsonSerializer.Serialize(new DraftEnvelope(DateTime.UtcNow.AddMinutes(-5), fields),
            JsonSerializerOptions.Web);

    private IRenderedComponent<DraftAutosave> RenderAutosave(
        Dictionary<string, string?> currentContent,
        List<IReadOnlyDictionary<string, string?>>? restored = null)
        => Render<DraftAutosave>(p => p
            .Add(a => a.DraftKey, Key)
            .Add(a => a.Interval, TimeSpan.FromMilliseconds(20))
            .Add(a => a.Capture, () => Task.FromResult<Dictionary<string, string?>?>(currentContent))
            .Add(a => a.OnRestore, fields => restored?.Add(fields)));

    [Fact]
    public void NoStoredDraft_ShowsNoBanner()
    {
        JSInterop.Setup<string?>("canalaveDeviceStore.load", Key).SetResult(null);

        IRenderedComponent<DraftAutosave> cut = RenderAutosave(new() { ["Title"] = "current" });

        cut.Markup.Should().NotContain("unsaved draft");
    }

    [Fact]
    public void StoredDraftDifferingFromLoadedContent_OffersRestore()
    {
        JSInterop.Setup<string?>("canalaveDeviceStore.load", Key)
            .SetResult(EnvelopeJson(new() { ["Title"] = "typed but never submitted" }));

        IRenderedComponent<DraftAutosave> cut = RenderAutosave(new() { ["Title"] = "persisted version" });

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("unsaved draft"));
        cut.Markup.Should().Contain("Restore it");
    }

    [Fact]
    public void Restore_HandsTheDraftFieldsBackToTheEditor()
    {
        JSInterop.Setup<string?>("canalaveDeviceStore.load", Key)
            .SetResult(EnvelopeJson(new() { ["Title"] = "recovered title" }));
        List<IReadOnlyDictionary<string, string?>> restored = [];

        IRenderedComponent<DraftAutosave> cut = RenderAutosave(new() { ["Title"] = "old" }, restored);
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Restore it"));

        cut.FindAll("button").First(b => b.TextContent.Contains("Restore")).Click();

        restored.Should().ContainSingle();
        restored[0]["Title"].Should().Be("recovered title");
        cut.Markup.Should().NotContain("unsaved draft"); // banner gone
    }

    [Fact]
    public void Discard_ClearsTheDeviceCopy()
    {
        JSInterop.Setup<string?>("canalaveDeviceStore.load", Key)
            .SetResult(EnvelopeJson(new() { ["Title"] = "abandoned" }));
        JSInterop.SetupVoid("canalaveDeviceStore.clear", Key).SetVoidResult();

        IRenderedComponent<DraftAutosave> cut = RenderAutosave(new() { ["Title"] = "current" });
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Discard"));

        cut.FindAll("button").First(b => b.TextContent.Contains("Discard")).Click();

        cut.WaitForAssertion(() => JSInterop.VerifyInvoke("canalaveDeviceStore.clear"));
        cut.Markup.Should().NotContain("unsaved draft");
    }

    [Fact]
    public async Task ClearAfterASubmit_WhoseCallFails_IsNoRefusalOfTheSubmit()
    {
        JSInterop.Setup<string?>("canalaveDeviceStore.load", Key).SetResult(null);
        JSInterop.SetupVoid("canalaveDeviceStore.clear", Key).SetException(new TaskCanceledException());
        IRenderedComponent<DraftAutosave> cut = RenderAutosave(new() { ["Title"] = "stored" });

        await cut.InvokeAsync(cut.Instance.ClearAsync);

        JSInterop.VerifyInvoke("canalaveDeviceStore.clear");
    }

    // A backup draws nothing, and bUnit's own waits look again only after a draw.
    private static async Task UntilAsync(Func<bool> done, string because)
    {
        for (int i = 0; i < 500 && !done(); i++) await Task.Delay(10);
        done().Should().BeTrue(because);
    }

    [Fact]
    public async Task AStoredDraftTheBrowserDidNotHandOver_IsNeverSavedOver_AndIsOfferedOnceRead()
    {
        JSRuntimeInvocationHandler<string?> unanswered = JSInterop.Setup<string?>("canalaveDeviceStore.load", Key);
        unanswered.SetException(new TaskCanceledException());
        JSRuntimeInvocationHandler<bool> save = JSInterop.Setup<bool>("canalaveDeviceStore.save", _ => true).SetResult(true);

        IRenderedComponent<DraftAutosave> cut = RenderAutosave(new() { ["Title"] = "typed while it waited" });

        await UntilAsync(() => unanswered.Invocations.Count > 2, "the read is tried again");
        save.Invocations.Should().BeEmpty("the backup would replace a draft nobody has seen");

        await cut.InvokeAsync(() => JSInterop.Setup<string?>("canalaveDeviceStore.load", Key)
            .SetResult(EnvelopeJson(new() { ["Title"] = "typed but never submitted" })));

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Restore it"));
        await UntilAsync(() => save.Invocations.Count == 1, "what was typed meanwhile is backed up too");
    }

    [Fact]
    public async Task ABackupTheBrowserNeverAnswered_IsMadeAgain()
    {
        JSInterop.Setup<string?>("canalaveDeviceStore.load", Key).SetResult(null);
        JSRuntimeInvocationHandler<bool> save = JSInterop.Setup<bool>("canalaveDeviceStore.save", _ => true);
        save.SetException(new TaskCanceledException());
        Dictionary<string, string?> form = new() { ["Title"] = "loaded" };
        IRenderedComponent<DraftAutosave> cut = RenderAutosave(form);

        await cut.InvokeAsync(() => form["Title"] = "typed");

        await UntilAsync(() => save.Invocations.Count > 1, "one lost call is no reason to stop");
    }

    [Fact]
    public void ARestoreTheBrowserNeverAnswered_SaysSo_AndKeepsTheOffer()
    {
        JSInterop.Setup<string?>("canalaveDeviceStore.load", Key)
            .SetResult(EnvelopeJson(new() { ["Title"] = "recovered title" }));
        IRenderedComponent<DraftAutosave> cut = Render<DraftAutosave>(p => p
            .Add(a => a.DraftKey, Key)
            .Add(a => a.Capture, () => Task.FromResult<Dictionary<string, string?>?>(null))
            .Add(a => a.OnRestore, _ => Task.FromException(new TaskCanceledException())));

        cut.FindAll("button").First(b => b.TextContent.Contains("Restore")).Click();

        cut.Markup.Should().Contain(ExceptionPresenter.GenericMessage).And.Contain("Restore it");
    }

    [Fact]
    public async Task WhileADraftGoesIntoTheForm_NoBackupReplacesIt()
    {
        JSInterop.Setup<string?>("canalaveDeviceStore.load", Key)
            .SetResult(EnvelopeJson(new() { ["Title"] = "recovered title", ["Text"] = "recovered text" }));
        JSRuntimeInvocationHandler<bool> save = JSInterop.Setup<bool>("canalaveDeviceStore.save", _ => true).SetResult(true);
        TaskCompletionSource textLoaded = new();
        Dictionary<string, string?> form = new() { ["Title"] = "old", ["Text"] = "old" };
        IRenderedComponent<DraftAutosave> cut = Render<DraftAutosave>(p => p
            .Add(a => a.DraftKey, Key)
            .Add(a => a.Interval, TimeSpan.FromMilliseconds(20))
            .Add(a => a.Capture, () => Task.FromResult<Dictionary<string, string?>?>(form))
            .Add(a => a.OnRestore, _ => { form["Title"] = "recovered title"; return textLoaded.Task; }));

        Task restore = cut.FindAll("button").First(b => b.TextContent.Contains("Restore")).ClickAsync(new());
        await Task.Delay(200);

        save.Invocations.Should().BeEmpty("the form holds only half of the draft");
        textLoaded.SetResult();
        await restore;
    }

    [Fact]
    public void StoredDraftIdenticalToLoadedContent_IsSilentlyCleared()
    {
        Dictionary<string, string?> same = new() { ["Title"] = "identical" };
        JSInterop.Setup<string?>("canalaveDeviceStore.load", Key).SetResult(EnvelopeJson(same));
        JSInterop.SetupVoid("canalaveDeviceStore.clear", Key).SetVoidResult();

        IRenderedComponent<DraftAutosave> cut = RenderAutosave(same);

        cut.WaitForAssertion(() => JSInterop.VerifyInvoke("canalaveDeviceStore.clear"));
        cut.Markup.Should().NotContain("unsaved draft");
    }
}
