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

        browser.Lose("canalaveDeviceStore.save", times: 2);
        (await store.SaveAsync("key", "kept")).Should().BeTrue();
        browser.Lose("canalaveDeviceStore.load");
        (await store.LoadAsync<string>("key")).Should().Be("kept");
        browser.Lose("canalaveDeviceStore.clear");
        await store.ClearAsync("key");

        browser.Device.Should().BeEmpty();
    }

    [Fact]
    public async Task ALostSave_IsNotMadeAgainOverALaterOne()
    {
        CircuitJSRuntime browser = new();
        DeviceStore store = new(browser);
        browser.Lose("canalaveDeviceStore.save");

        Task<bool> first = store.SaveAsync("key", "older");
        (await store.SaveAsync("key", "newer")).Should().BeTrue();

        (await first).Should().BeTrue("the device refused nothing");
        browser.Device["key"].Should().Contain("newer");
    }
}
