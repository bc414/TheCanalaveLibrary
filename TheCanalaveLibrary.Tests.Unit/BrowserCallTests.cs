using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A component's call to the browser goes through <c>BrowserCalls</c>, which fails or makes again a call a circuit has
/// lost. Made straight through <c>IJSRuntime</c> it ends as a cancellation, which Blazor drops without a word, and made
/// through Blazored's editor it never ends: <c>Post Comment</c> did nothing for good, a page stayed on <c>Saving…</c> and
/// a map did not move (2026-12-23). Tier: Unit (it reads the source).
/// </summary>
public class BrowserCallTests
{
    private static readonly Dictionary<string, string> LetGoWhenLost = new()
    {
        ["ChapterReadingPage.razor readingProgress.dispose"] = "the page is being left",
        ["StoryPage.razor viewPing.dispose"] = "the page is being left",
        ["EditorView.razor canalaveEditor.forget"] = "the editor has left the page; the browser keeps it until the page is loaded anew",
        ["MessagesPage.razor canalaveEditor.sending"] = "made again after the reply's answer it would leave the text as one on its way",
        ["ManualTreeStore.cs canalaveManualTree.zoomBy"] = "made twice it would zoom twice; the map stays as it was for another press",
        ["ManualTreeStore.cs canalaveManualTree.panBy"] = "made twice it would pan twice; the map stays as it was",
        ["ManualTreeStore.cs canalaveManualTree.fit"] = "the map stays as it was for another press",
    };

    [Fact]
    public void EveryCallToTheBrowserGoesThroughBrowserCalls() =>
        new[] { "*.razor", "*.cs" }
            .SelectMany(pattern => UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", pattern))
            .SelectMany(f => DirectCalls(f.Text).Select(function => $"{f.Name} {function}"))
            .Should().BeEquivalentTo(LetGoWhenLost.Keys);

    [Theory]
    [InlineData("await JS.InvokeVoidAsync(\"thing.start\", _ref);", "thing.start")]
    [InlineData("return await js.InvokeAsync<string?>(\n    \"thing.read\", key);", "thing.read")]
    [InlineData("int width = await JS.GetValueAsync<int>(\"window.innerWidth\");", "window.innerWidth")]
    [InlineData("await JS.InvokeConstructorAsync(\"Thing\", _ref);", "Thing")]
    [InlineData("string html = await _quill!.GetHTML();", "GetHTML")]
    [InlineData("await JS.InvokeOnceAsync<string>(\"thing.read\", _host);", null)]
    [InlineData("await OnSave.InvokeAsync(html); // JS.InvokeVoidAsync(\"thing.start\")", null)]
    public void TheScanSeesADirectCall(string source, string? found) =>
        DirectCalls(source).Should().Equal(found is null ? [] : [found]);

    private static IEnumerable<string> DirectCalls(string source) =>
        Regex.Matches(UncaughtRefusalTests.WithoutComments(source),
                @"\.(?:Invoke(?:Void|Constructor)?|GetValue|SetValue)Async(?:<[^>(]*>)?\(\s*""([\w.]+)""|\.(GetHTML|GetText|GetContent|LoadContent|LoadHTMLContent)\(")
            .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
}
