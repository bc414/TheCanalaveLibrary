using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="DeviceStore"/> over bUnit's JSInterop stand-in for device-store.js: a payload the
/// device holds but cannot parse reads as nothing saved, never thrown.
/// </summary>
public class DeviceStoreTests : BunitContext
{
    [Fact]
    public async Task LoadAsync_CorruptPayload_ReturnsNull_NeverThrows()
    {
        Services.AddScoped<DeviceStore>();
        JSInterop.Setup<string?>("canalaveDeviceStore.load", "canalave.tree.explore.story.1").SetResult("{not json");

        ManualTreeNode.Persisted? saved = await Services.GetRequiredService<DeviceStore>()
            .LoadAsync<ManualTreeNode.Persisted>("canalave.tree.explore.story.1");

        saved.Should().BeNull();
    }

    [Fact]
    public async Task ACallLostOnTheWay_IsMadeAgain()
    {
        CircuitJSRuntime browser = new();
        DeviceStore store = new(browser);

        browser.Lose("canalaveDeviceStore.save");
        Task<bool> save = store.SaveAsync("key", "kept");
        browser.Answer("canalaveDeviceStore.save");
        (await save).Should().BeTrue();
        browser.Lose("canalaveDeviceStore.load");
        Task<string?> load = store.LoadAsync<string>("key");
        browser.Answer("canalaveDeviceStore.load");
        (await load).Should().Be("kept");
        browser.Lose("canalaveDeviceStore.clear");
        Task clear = store.ClearAsync("key");
        browser.Answer("canalaveDeviceStore.clear");
        await clear;

        browser.Device.Should().BeEmpty();
    }

    [Fact]
    public async Task ALostSave_IsNotMadeAgainOverALaterOne()
    {
        CircuitJSRuntime browser = new();
        DeviceStore store = new(browser);
        browser.Lose("canalaveDeviceStore.save");

        Task<bool> first = store.SaveAsync("key", "older");
        browser.Answer("canalaveDeviceStore.save");
        (await store.SaveAsync("key", "newer")).Should().BeTrue();

        (await first).Should().BeTrue("the device refused nothing");
        browser.Device["key"].Should().Contain("newer");
    }

    // A long form's text counted as kept, and went with its page without a word.
    [Fact]
    public async Task ARefusedSave_SaysSo_ThoughAnotherHasFollowedIt()
    {
        JSRuntimeInvocationHandler<bool> device = JSInterop.Setup<bool>("canalaveDeviceStore.save", _ => true);
        DeviceStore store = new(JSInterop.JSRuntime);

        Task<bool>[] saves = [store.SaveAsync("key", "older"), store.SaveAsync("key", "newer")];
        device.SetResult(false);

        (await Task.WhenAll(saves)).Should().Equal(false, false);
    }
}
