using System.Security.Claims;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// A credit or lineage row whose story the viewer cannot open comes without that story's title (the server's
/// side is Integration's <c>HiddenStoryNamingTests</c>): the page says so in its place, links nothing there, and
/// the row can still be answered or removed. Tier: RazorComponents (bUnit).
/// </summary>
public class HiddenStoryRequestTests : BunitContext
{
    private const int HiddenId = 9;

    private object?[]? _sent;

    public HiddenStoryRequestTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        this.AddAuthorization().SetAuthorized("viewer").SetClaims(new Claim(ClaimTypes.NameIdentifier, "3"));
        Services.AddSingleton<IStoryReadService>(new FakeStoryReadService());
        Services.AddSingleton<IToastService>(new ToastService());
    }

    private Func<object?[], object?> Send() => args =>
    {
        _sent = args;
        return Task.CompletedTask;
    };

    [Fact]
    public async Task ACredit_IsAcceptedWithoutTheTitle()
    {
        StoryAcknowledgmentManageDto data = new([], [new(HiddenId, null, "Author", 1, "Beta Reader")]);
        Services.AddSingleton(ScriptedProxy.Create<IStoryAcknowledgmentWriteService>(out ScriptedProxy script));
        script.On(nameof(IStoryAcknowledgmentReadService.GetManageDataForUserAsync), _ => Task.FromResult(data))
            .On(nameof(IStoryAcknowledgmentReadService.GetAcknowledgmentRolesAsync), _ => Task.FromResult<IReadOnlyList<AcknowledgmentRoleDto>>([]))
            .On(nameof(IStoryAcknowledgmentWriteService.AcceptAsync), Send());
        IRenderedComponent<MyAcknowledgmentsPage> cut = Render<MyAcknowledgmentsPage>();

        AssertRow(cut, "Author credited you as Beta Reader on a story that isn't public");
        await cut.FindButton("Accept").ClickAsync(new());
        _sent.Should().Equal(HiddenId, (short)1);
    }

    [Fact]
    public async Task ALineageRequest_IsApprovedWithoutTheTitle()
    {
        IRenderedComponent<MyStoryLineagesPage> cut = RenderLineages(
            new([], [new(HiddenId, null, "Author", 4, "Mine", 1, "Inspired By")]), nameof(IStoryLineageWriteService.ApproveLineageAsync));

        AssertRow(cut, "A story that isn't public by Author wants: Inspired By of Mine");
        await cut.FindButton("Approve").ClickAsync(new());
        _sent.Should().Equal(HiddenId, 4, (short)1);
    }

    [Fact]
    public async Task ALineageLink_IsRemovedWithoutTheTitle()
    {
        IRenderedComponent<MyStoryLineagesPage> cut = RenderLineages(
            new([new(4, "Mine", HiddenId, null, 1, "Inspired By", StoryLineageStatus.Pending, DateTime.UtcNow)], []), nameof(IStoryLineageWriteService.DeleteLineageAsync));

        AssertRow(cut, "Mine — Inspired By of a story that isn't public");
        await cut.FindButton("Remove").ClickAsync(new());
        _sent.Should().Equal(4, HiddenId, (short)1);
    }

    private IRenderedComponent<MyStoryLineagesPage> RenderLineages(StoryLineageManageDto data, string write)
    {
        Services.AddSingleton(ScriptedProxy.Create<IStoryLineageWriteService>(out ScriptedProxy script));
        script.On(nameof(IStoryLineageReadService.GetManageDataForUserAsync), _ => Task.FromResult(data))
            .On(nameof(IStoryLineageReadService.GetLineageTypesAsync), _ => Task.FromResult<IReadOnlyList<StoryLineageTypeDto>>([]))
            .On(write, Send());
        return Render<MyStoryLineagesPage>();
    }

    private static void AssertRow<T>(IRenderedComponent<T> cut, string text) where T : IComponent
    {
        IElement row = cut.Find("li");
        Regex.Replace(row.FirstElementChild!.TextContent, @"\s+", " ").Trim().Should().Be(text);
        row.QuerySelectorAll($"a[href='/story/{HiddenId}']").Should().BeEmpty();
    }
}
