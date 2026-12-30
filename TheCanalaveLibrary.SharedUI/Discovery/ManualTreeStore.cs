using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// Typed wrapper over manual-tree-search.js (WU40) — the thin JS module that owns
/// per-frame gestures (pan/zoom, floating-panel drag), keeping them off the SignalR circuit
/// (layer3.5-structure.md §"The shared tree canvas"). Scoped. A tree itself is kept on the device
/// through <see cref="DeviceStore"/> under <see cref="TreeKey"/>.
/// </summary>
public sealed class ManualTreeStore(IJSRuntime js)
{
    /// <summary>localStorage key for one curated tree: one document per (mode, root entity, viewer), so that a shared
    /// device never shows one account's tree to the next.</summary>
    public static string TreeKey(string mode, bool rootIsStory, int rootEntityId, int? viewerId) =>
        $"canalave.tree.{mode}.{(rootIsStory ? "story" : "user")}.{rootEntityId}.{viewerId?.ToString() ?? "anon"}";

    /// <summary>The tree's root for the route's root story or user, its chip display put in
    /// <paramref name="displays"/>; null when the route resolved neither.</summary>
    public static ManualTreeNode? BuildRoot(StoryListingDto? story, UserCardDto? user,
        Dictionary<(bool IsStory, int EntityId), ManualTreeNodeDisplay> displays)
    {
        if (story is not null)
        {
            displays[(true, story.StoryId)] = new ManualTreeNodeDisplay(story.Title, story.CoverArtRelativeUrl);
            return new ManualTreeNode { EntityId = story.StoryId, IsStory = true };
        }
        if (user is not null)
        {
            displays[(false, user.UserId)] = new ManualTreeNodeDisplay(user.Username, user.AvatarUrl);
            return new ManualTreeNode { EntityId = user.UserId, IsStory = false };
        }
        return null;
    }

    /// <summary>
    /// The tree saved under <paramref name="key"/> when its root matches <paramref name="root"/>,
    /// else <paramref name="root"/> itself with nothing pruned. An adopted tree has its chip
    /// displays rehydrated into <paramref name="displays"/> and loses what the viewer can no longer
    /// see; the caller saves a pruned tree back once it shows it. On a circuit the device may take minutes to answer,
    /// and a tree shown before that would be saved over the kept one.
    /// </summary>
    public static async Task<(ManualTreeNode Root, int PrunedCount)> RestoreAsync(
        DeviceStore deviceStore, IManualTreeSearchReadService manualTree, string key, ManualTreeNode root,
        Dictionary<(bool IsStory, int EntityId), ManualTreeNodeDisplay> displays)
    {
        if (await deviceStore.LoadAsync<ManualTreeNode.Persisted>(key) is not { } saved) return (root, 0);
        ManualTreeNode restored = ManualTreeNode.FromPersisted(saved);
        // Only adopt a saved tree whose root matches this route's root.
        if (restored.EntityId != root.EntityId || restored.IsStory != root.IsStory) return (root, 0);

        // Rehydrate chip displays (IDs+edges only on disk) and prune what the viewer
        // can no longer see — vanished, taken down, or rating-gated since the save.
        List<ManualTreeNode> all = [.. restored.EnumerateAll()];
        ManualTreeNodeDisplaysDto fetched = await manualTree.GetNodeDisplaysAsync(
            [.. all.Where(x => x.IsStory).Select(x => x.EntityId).Distinct()],
            [.. all.Where(x => !x.IsStory).Select(x => x.EntityId).Distinct()]);
        foreach (ManualTreeNodeDisplayDto d in fetched.Stories) displays[(true, d.EntityId)] = new ManualTreeNodeDisplay(d.Title, d.ImageUrl);
        foreach (ManualTreeNodeDisplayDto d in fetched.Users) displays[(false, d.EntityId)] = new ManualTreeNodeDisplay(d.Title, d.ImageUrl);

        int pruned = restored.PruneMissing(
            new HashSet<int>(fetched.Stories.Select(d => d.EntityId)),
            new HashSet<int>(fetched.Users.Select(d => d.EntityId)));
        return (restored, pruned);
    }

    public Task AttachZoomAsync(ElementReference wrap, ElementReference canvas, double startX, double startY) =>
        js.InvokeUntilAnsweredAsync<IJSVoidResult>(() => true, "canalaveManualTree.attachZoom", wrap, canvas, startX, startY);

    public Task AttachPanelDragAsync(ElementReference panel, ElementReference handle) =>
        js.InvokeUntilAnsweredAsync<IJSVoidResult>(() => true, "canalaveManualTree.attachPanelDrag", panel, handle);

    // The three that move the view are let go when lost: it stays where it was and another press or drag moves it, while
    // one made again would move it twice where only the answer was lost.

    public async Task ZoomByAsync(ElementReference wrap, double factor) =>
        await js.InvokeVoidAsync("canalaveManualTree.zoomBy", wrap, factor);

    public async Task PanByAsync(ElementReference wrap, double dx) =>
        await js.InvokeVoidAsync("canalaveManualTree.panBy", wrap, dx);

    public async Task FitAsync(ElementReference wrap, ElementReference canvas) =>
        await js.InvokeVoidAsync("canalaveManualTree.fit", wrap, canvas);
}
