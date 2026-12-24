using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.LateAnswerTests;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="VouchButton"/> (WU21). Covers: invisible when not following;
/// vouch-button renders when following and not yet vouched; disabled+tooltip when at the vouch
/// limit; "✓ Vouched" state when already vouched; dialog opens on click; a refused vouch keeps its
/// dialog and note until it is accepted or cancelled.
///
/// <b>What is NOT tested here:</b> EditorView interaction inside the dialog (Quill is JS-backed —
/// the rich-text note authoring path is manual/harness-verified per the bUnit JS limitation).
/// Service-persistence is covered by <c>FollowingWriteServiceTests</c> in the Integration tier.
///
/// JSInterop is set to <see cref="JSRuntimeMode.Loose"/> so that Quill-backed EditorView JS calls
/// when the dialog renders do not throw.
/// </summary>
public class VouchButtonTests : BunitContext
{
    private readonly FakeFollowingWriteService _fakeService = new();

    public VouchButtonTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddScoped<IFollowingWriteService>(_ => _fakeService);
    }

    // ── visibility gate ──────────────────────────────────────────────────────────

    [Fact]
    public void VouchButton_WhenNotFollowing_RendersNothing()
    {
        IRenderedComponent<VouchButton> cut = Render<VouchButton>(p => p
            .Add(c => c.TargetUserId, 42)
            .Add(c => c.IsFollowing, false)
            .Add(c => c.IsVouched, false)
            .Add(c => c.AtVouchLimit, false));

        cut.FindAll("button").Should().BeEmpty("VouchButton must render nothing when not following");
    }

    // ── normal vouch state ─────────────────────────────────────────────────────────

    [Fact]
    public void VouchButton_WhenFollowingAndNotVouched_RendersVouchButton()
    {
        IRenderedComponent<VouchButton> cut = Render<VouchButton>(p => p
            .Add(c => c.TargetUserId, 42)
            .Add(c => c.IsFollowing, true)
            .Add(c => c.IsVouched, false)
            .Add(c => c.AtVouchLimit, false));

        IElement button = cut.Find("button");
        button.TextContent.Trim().Should().Be("Vouch");
        button.HasAttribute("disabled").Should().BeFalse("the vouch button must be enabled");
    }

    // ── at-limit state ────────────────────────────────────────────────────────────

    [Fact]
    public void VouchButton_WhenAtVouchLimit_RendersDisabledButton()
    {
        IRenderedComponent<VouchButton> cut = Render<VouchButton>(p => p
            .Add(c => c.TargetUserId, 42)
            .Add(c => c.IsFollowing, true)
            .Add(c => c.IsVouched, false)
            .Add(c => c.AtVouchLimit, true));

        IElement button = cut.Find("button");
        button.HasAttribute("disabled").Should().BeTrue(
            "VouchButton must be disabled when at the vouch limit");
    }

    [Fact]
    public void VouchButton_WhenAtVouchLimit_HasExplanatoryTooltip()
    {
        IRenderedComponent<VouchButton> cut = Render<VouchButton>(p => p
            .Add(c => c.TargetUserId, 42)
            .Add(c => c.IsFollowing, true)
            .Add(c => c.IsVouched, false)
            .Add(c => c.AtVouchLimit, true));

        // The disabled button is wrapped in a <span title="..."> tooltip.
        IElement? tooltipSpan = cut.FindAll("span[title]").FirstOrDefault();
        tooltipSpan.Should().NotBeNull("the disabled button must have an explanatory tooltip span");
        tooltipSpan!.GetAttribute("title").Should().Contain("5 vouches",
            "the tooltip must explain the limit");
    }

    // ── already-vouched state ─────────────────────────────────────────────────────

    [Fact]
    public void VouchButton_WhenAlreadyVouched_RendersVouchedButton()
    {
        IRenderedComponent<VouchButton> cut = Render<VouchButton>(p => p
            .Add(c => c.TargetUserId, 42)
            .Add(c => c.IsFollowing, true)
            .Add(c => c.IsVouched, true)
            .Add(c => c.AtVouchLimit, false));

        cut.Find("button").TextContent.Trim().Should().Contain("Vouched",
            "the button must show a 'Vouched' state when IsVouched is true");
    }

    // ── dialog opens ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task VouchButton_ClickVouch_OpensDialog()
    {
        IRenderedComponent<VouchButton> cut = Render<VouchButton>(p => p
            .Add(c => c.TargetUserId, 42)
            .Add(c => c.IsFollowing, true)
            .Add(c => c.IsVouched, false)
            .Add(c => c.AtVouchLimit, false));

        await cut.Find("button").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        // ConfirmDialog renders its overlay div when IsOpen = true.
        cut.FindAll("div.fixed").Should().NotBeEmpty("clicking Vouch must open the ConfirmDialog overlay");
    }

    // ── refused write (WU-AccessGateSweep2 browser pass) ──────────────────────────

    [Fact]
    public async Task VouchButton_RefusedRemove_ShowsTheRefusal_AndStaysVouched()
    {
        // Before the fix a refusal escaped the handler and tripped the page error boundary.
        _fakeService.WriteThrows = new WriteRateLimitExceededException(WriteActionKind.ContentCreate, TimeSpan.FromSeconds(5));
        IRenderedComponent<VouchButton> cut = Render<VouchButton>(p => p
            .Add(c => c.TargetUserId, 42)
            .Add(c => c.IsFollowing, true)
            .Add(c => c.IsVouched, true)
            .Add(c => c.AtVouchLimit, false));

        Func<Task> click = () => cut.Find("button")
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        await click.Should().NotThrowAsync();

        cut.Find("button").TextContent.Trim().Should().Contain("Vouched");
        cut.Find("[role=alert]").TextContent.Should().Contain("too fast");
    }

    public static TheoryData<Exception, bool> VouchRefusals() => new()
    {
        { new VouchLimitException(), true }, // another tab gave the last vouch
        { new FollowingValidationException(["This is more than the site takes in one request."]), false },
    };

    [Theory]
    [MemberData(nameof(VouchRefusals))]
    public async Task VouchButton_RefusedVouch_KeepsTheNote_AndShowsTheRefusal_AndTheLimitOnlyWhenThatIsIt(Exception refusal, bool atLimit)
    {
        _fakeService.WriteThrows = refusal;
        IRenderedComponent<VouchButton> cut = Render<VouchButton>(p => p
            .Add(c => c.TargetUserId, 42)
            .Add(c => c.IsFollowing, true)
            .Add(c => c.OutgoingVouchCount, 4));

        await cut.Find("button").ClickAsync(new());
        EditorView note = cut.FindComponent<EditorView>().Instance;
        await cut.FindButton("Submit vouch").ClickAsync(new());

        cut.FindComponent<EditorView>().Instance.Should().BeSameAs(note, "a new one would have lost the note");
        cut.FindAll("[role=alert]").Should().ContainSingle().Which.TextContent.Should().Contain(refusal.Message);
        cut.Find("[role=dialog]").TextContent.Should().Contain(refusal.Message)
            .And.Contain(atLimit ? "You have 0 vouch slots" : "You have 1 vouch slot ");
        cut.FindButton("Vouch").HasAttribute("disabled").Should().Be(atLimit);

        _fakeService.WriteThrows = null;
        await cut.FindButton("Submit vouch").ClickAsync(new());

        cut.FindButton("✓ Vouched").Should().NotBeNull();
        cut.FindAll("[role=dialog], [role=alert]").Should().BeEmpty("the vouch was accepted");
    }

    [Fact]
    public async Task VouchButton_CancelAfterARefusal_TakesTheDialogItsNoteAndTheMessageAway()
    {
        _fakeService.WriteThrows = new SessionExpiredException();
        IRenderedComponent<VouchButton> cut = Render<VouchButton>(p => p
            .Add(c => c.TargetUserId, 42)
            .Add(c => c.IsFollowing, true));
        await cut.FindButton("Vouch").ClickAsync(new());
        EditorView note = cut.FindComponent<EditorView>().Instance;
        await cut.FindButton("Submit vouch").ClickAsync(new());
        cut.SignInLinks().Should().Be(1);

        await cut.FindButton("Cancel").ClickAsync(new());

        cut.FindAll("[role=dialog], [role=alert]").Should().BeEmpty();
        await cut.FindButton("Vouch").ClickAsync(new());
        cut.FindComponent<EditorView>().Instance.Should().NotBeSameAs(note, "a cancelled note is gone");
    }

    [Fact]
    public async Task VouchButton_NoteThatAnEarlierVouchKeptOut_StaysInTheDialog_AndSaysSo_BesideTheVouch()
    {
        _fakeService.Answer = false; // another tab had vouched, with another note
        IRenderedComponent<VouchButton> cut = Render<VouchButton>(p => p
            .Add(c => c.TargetUserId, 42)
            .Add(c => c.IsFollowing, true));
        await cut.FindButton("Vouch").ClickAsync(new());
        EditorView note = cut.FindComponent<EditorView>().Instance;

        await cut.FindButton("Submit vouch").ClickAsync(new());

        cut.FindComponent<EditorView>().Instance.Should().BeSameAs(note, "a new one would have lost the note");
        cut.Find("[role=dialog] [role=alert]").TextContent.Should().Contain("this note was not saved");
        cut.FindButton("✓ Vouched").Should().NotBeNull();

        await cut.FindButton("Cancel").ClickAsync(new());

        cut.FindAll("[role=dialog], [role=alert]").Should().BeEmpty();
        cut.FindButton("✓ Vouched").Should().NotBeNull();
    }

    // ── a vouch still on its way ──────────────────────────────────────────────────

    private static readonly Route Followed = new() { ["TargetUserId"] = 7, ["IsFollowing"] = true };

    [Fact]
    public async Task VouchButton_SubmitPressedAgain_SendsNothingMore_AndKeepsTheDialogUntilTheAnswer()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(VouchButton), Followed);
        Press("Vouch")(cut);
        desk.HoldNext("VouchAsync", new SessionExpiredException());

        Press("Submit vouch")(cut);
        Press("Submit vouch")(cut);

        desk.Calls.Should().ContainSingle();
        await desk.ReleaseAsync();
        cut.FindAll("[role=alert]").Should().ContainSingle();
        cut.Find("[role=dialog] [role=alert]").TextContent.Should().Contain(new SessionExpiredException().Message);
    }

    [Fact]
    public async Task VouchButton_RefusedAfterItsDialogWasCancelled_SaysInANoticeThatTheVouchWasNotSaved()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(VouchButton), Followed);
        Press("Vouch")(cut);
        desk.HoldNext("VouchAsync", new SessionExpiredException());
        Press("Submit vouch")(cut);

        Press("Cancel")(cut);
        cut.FindAll("[role=dialog]").Should().BeEmpty();
        await desk.ReleaseAsync();

        cut.FindAll("[role=dialog]").Should().ContainSingle("the vouch's own stays closed");
        cut.FindAll("[role=alert]").Should().ContainSingle();
        cut.FindComponent<NoticeDialog>().Find("[role=alert]").TextContent.Should()
            .Contain("Your vouch was not saved.").And.Contain(new SessionExpiredException().Message);
        cut.SignInLinks().Should().Be(1);
        Press("Close")(cut);
        Press("Vouch")(cut);
        cut.FindAll("[role=alert]").Should().BeEmpty("a new note has not been refused");
    }

    [Fact]
    public async Task VouchButton_NoteThatAnEarlierVouchKeptOut_AfterItsDialogWasCancelled_IsToldInANotice()
    {
        await using AnswerDesk desk = new(); // it answers a vouch false
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(VouchButton), Followed);
        Press("Vouch")(cut);
        desk.HoldNext("VouchAsync");
        Press("Submit vouch")(cut);
        Press("Cancel")(cut);

        await desk.ReleaseAsync();

        cut.FindAll("[role=alert]").Should().ContainSingle().Which.TextContent.Should()
            .Contain("Your note was not saved.").And.NotContain("copy it", "the note went with its dialog");
        cut.FindComponent<NoticeDialog>().FindAll("[role=alert]").Should().ContainSingle();
        cut.FindButton("✓ Vouched").Should().NotBeNull();
    }

    [Fact]
    public async Task VouchButton_CancelledWhileItsNoteIsRead_SendsNothing_AndLeavesTheNextNoteOpen()
    {
        await using AnswerDesk desk = new();
        JSRuntimeInvocationHandler<string> first = desk.JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true);
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(VouchButton), Followed);
        Press("Vouch")(cut);
        Press("Submit vouch")(cut);
        Press("Cancel")(cut);
        Press("Vouch")(cut);
        JSRuntimeInvocationHandler<string> second = desk.JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true);

        first.SetResult("First"); // bUnit hands it on from another thread
        Press("Submit vouch")(cut);
        cut.FindAll("[role=dialog]").Should().ContainSingle();
        second.SetResult("Second");

        cut.WaitForState(() => desk.Calls.Count > 0, TimeSpan.FromSeconds(10));
        desk.Calls.Should().Equal("VouchAsync(7, Second)");
    }
}
