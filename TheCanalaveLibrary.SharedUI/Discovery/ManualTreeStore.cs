using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// Typed wrapper over manual-tree-search.js (WU40) — the thin JS module that owns
/// per-frame gestures (pan/zoom, floating-panel drag), keeping them off the SignalR circuit
/// (layer3.5-structure.md §"The shared tree canvas"). Scoped. A tree itself is kept on the device
/// through <see cref="DeviceStore"/> under <see cref="TreeKey"/>.
/// </summary>
public sealed class ManualTreeStore(IJSRuntime js)
{
    /// <summary>localStorage key for one curated tree: one document per (mode, root entity).</summary>
    public static string TreeKey(string mode, bool rootIsStory, int rootEntityId) =>
        $"canalave.tree.{mode}.{(rootIsStory ? "story" : "user")}.{rootEntityId}";

    public async Task AttachPanAsync(ElementReference wrap, ElementReference canvas, double startX, double startY) =>
        await js.InvokeVoidAsync("canalaveManualTree.attachPan", wrap, canvas, startX, startY);

    public async Task ZoomAsync(ElementReference canvas, double delta) =>
        await js.InvokeVoidAsync("canalaveManualTree.zoom", canvas, delta);

    public async Task ResetPanAsync(ElementReference canvas, double x, double y) =>
        await js.InvokeVoidAsync("canalaveManualTree.resetPan", canvas, x, y);

    public async Task AttachPanelDragAsync(ElementReference panel, ElementReference handle) =>
        await js.InvokeVoidAsync("canalaveManualTree.attachPanelDrag", panel, handle);
}
