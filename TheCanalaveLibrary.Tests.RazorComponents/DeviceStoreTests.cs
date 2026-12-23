using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="DeviceStore"/> over bUnit's JSInterop stand-in for device-store.js: a payload the
/// device holds but cannot parse reads as nothing saved, never thrown, and a call the circuit gives up
/// on is a failure.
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
    public async Task ACallTheBrowserNeverAnswers_ThrowsTimeoutException_NeverACancellation()
    {
        Services.AddScoped<DeviceStore>();
        JSInterop.Setup<bool>("canalaveDeviceStore.save", _ => true).SetException(new TaskCanceledException());
        JSInterop.Setup<string?>("canalaveDeviceStore.load", _ => true).SetException(new TaskCanceledException());
        JSInterop.SetupVoid("canalaveDeviceStore.clear", _ => true).SetException(new TaskCanceledException());
        DeviceStore store = Services.GetRequiredService<DeviceStore>();

        foreach (Func<Task> call in new Func<Task>[]
                 { () => store.SaveAsync("key", "value"), () => store.LoadAsync<string>("key"), () => store.ClearAsync("key") })
            await call.Should().ThrowExactlyAsync<TimeoutException>("Blazor drops a cancelled load or press without a word");
    }
}
