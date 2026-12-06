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
}
