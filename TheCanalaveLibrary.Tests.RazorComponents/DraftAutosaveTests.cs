using System.Text.Json;
using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Tests for <see cref="DraftAutosave"/> restore behaviour (error-handling.md §"Editor draft
/// safety") over bUnit's JSInterop stand-in for device-store.js:
/// a leftover localStorage draft that differs from the loaded content offers a restore banner;
/// Restore hands the fields back to the editor; Discard clears the device copy; a backup
/// identical to the loaded content is silently cleared (nothing unsaved to offer). The backups
/// themselves are <see cref="DraftBackupTests"/>'.
/// </summary>
public class DraftAutosaveTests : BunitContext
{
    private const string Form = "draft:test:1", Key = Form + ":anon"; // nobody is signed in

    public DraftAutosaveTests()
    {
        Services.AddScoped<DeviceStore>();
        Services.AddSingleton<IToastService>(new ToastService());
        Services.AddLogging();
        JSInterop.SetupVoid(call => call.Identifier.StartsWith("canalaveDraftAutosave.")).SetVoidResult();
    }

    private static string EnvelopeJson(Dictionary<string, string?> fields)
        => JsonSerializer.Serialize(new DraftEnvelope(DateTime.UtcNow.AddMinutes(-5), fields),
            JsonSerializerOptions.Web);

    private IRenderedComponent<DraftAutosave> RenderAutosave(
        Dictionary<string, string?> currentContent,
        List<IReadOnlyDictionary<string, string?>>? restored = null,
        params string[] leftOut)
        => Render<DraftAutosave>(p => p
            .Add(a => a.DraftKey, Form)
            .Add(a => a.Fields, () => new(currentContent))
            .Add(a => a.Texts, _ => Task.FromResult<Dictionary<string, string?>>([]))
            .Add(a => a.OnRestore, fields =>
            {
                restored?.Add(fields);
                return Task.FromResult<IReadOnlyList<string>>(leftOut);
            }));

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
        cut.FindAll("[role=alert]").Should().BeEmpty("all of it came back");
    }

    [Fact]
    public async Task ARestoreThatLeavesSomethingOut_SaysWhat_WhereTheDraftWasOffered_UntilTheFormIsSaved()
    {
        JSInterop.Setup<string?>("canalaveDeviceStore.load", Key).SetResult(EnvelopeJson(new() { ["Title"] = "recovered title" }));
        IRenderedComponent<DraftAutosave> cut = RenderAutosave(new() { ["Title"] = "old" }, leftOut: "Your draft came back without Drama.");
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Restore it"));

        cut.FindButton("Restore it").Click();

        cut.Find("[role=alert]").TextContent.Trim().Should().Be("Your draft came back without Drama.");

        await cut.InvokeAsync(() => cut.Instance.ClearAsync());
        cut.Render();
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    [Fact]
    public void Discard_AsksFirst_AndClearsTheDeviceCopy_OnlyOnceAgreedTo()
    {
        JSInterop.Setup<string?>("canalaveDeviceStore.load", Key)
            .SetResult(EnvelopeJson(new() { ["Title"] = "abandoned" }));
        JSInterop.SetupVoid("canalaveDeviceStore.clear", Key).SetVoidResult();

        IRenderedComponent<DraftAutosave> cut = RenderAutosave(new() { ["Title"] = "current" });
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Discard"));

        IRenderedComponent<ConfirmDialog> question() => cut.FindComponent<ConfirmDialog>(); // each draft's is its own
        cut.FindButton("Discard").Click();
        question().Find("p").TextContent.Should().Contain("text of your draft").And.Contain("gone for good");
        question().FindButton("Cancel").Click();
        question().FindAll("button").Should().BeEmpty();
        cut.Markup.Should().Contain("unsaved draft");
        JSInterop.Invocations.Should().NotContain(i => i.Identifier == "canalaveDeviceStore.clear");

        cut.FindButton("Discard").Click();
        question().FindButton("Discard").Click();

        cut.WaitForAssertion(() => JSInterop.VerifyInvoke("canalaveDeviceStore.clear"));
        cut.Markup.Should().NotContain("unsaved draft");
    }

    // On a circuit the browser shows the first question, and takes a press on it, until it has the answer to the click since.
    [Fact]
    public async Task AYesToTheQuestionAboutOneDraft_IsNoneToTheNextOnes()
    {
        DraftEnvelope older = new(DateTime.UtcNow.AddDays(-2), new() { ["Title"] = "older" });
        JSInterop.Setup<string?>("canalaveDeviceStore.load", Key).SetResult(JsonSerializer.Serialize(
            new DraftEnvelope(DateTime.UtcNow.AddMinutes(-5), new() { ["Title"] = "newer" }, [older]), JsonSerializerOptions.Web));
        JSInterop.Setup<bool>("canalaveDeviceStore.save", _ => true).SetResult(true);
        IRenderedComponent<DraftAutosave> cut = RenderAutosave(new() { ["Title"] = "current" });
        string[] offers() => [.. cut.FindAll("div[role=alert]").Select(o => o.TextContent)];
        void ask(int nth) => cut.FindAll("div[role=alert]")[nth].QuerySelectorAll("button")[1].Click();
        cut.WaitForAssertion(() => offers().Should().HaveCount(2));
        string[] both = offers();
        ask(0);
        Func<Task> press = cut.FindComponent<ConfirmDialog>().FindButton("Discard").AsDrawn();
        ask(1);

        await press();
        offers().Should().Equal(both);

        cut.FindComponent<ConfirmDialog>().FindButton("Discard").Click();
        cut.WaitForAssertion(() => offers().Should().Equal(both[0]));
    }

    [Fact]
    public async Task ClearAfterASubmit_WhoseCallFails_IsNoRefusalOfTheSubmit()
    {
        JSInterop.Setup<string?>("canalaveDeviceStore.load", Key).SetResult(null);
        JSInterop.SetupVoid("canalaveDeviceStore.clear", Key).SetException(new InvalidOperationException("A fault."));
        IRenderedComponent<DraftAutosave> cut = RenderAutosave(new() { ["Title"] = "stored" });

        await cut.InvokeAsync(() => cut.Instance.ClearAsync());

        JSInterop.VerifyInvoke("canalaveDeviceStore.clear");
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

    // The form stays open while its publish is answered, which clears the backup: one begun before that holds an older text.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABackupBegunBeforeASaveWasAnswered_IsMadeAgain_WithWhatWasTypedSince(bool onItsWayToTheDevice)
    {
        JSInterop.Setup<string?>("canalaveDeviceStore.load", Key).SetResult(null);
        JSInterop.SetupVoid("canalaveDeviceStore.clear", Key).SetVoidResult();
        JSRuntimeInvocationHandler<bool> device = JSInterop.Setup<bool>("canalaveDeviceStore.save", _ => true);
        Dictionary<string, string?> form(string text) => new() { ["Text"] = text };
        TaskCompletionSource<Dictionary<string, string?>> asked = new();
        Queue<Task<Dictionary<string, string?>>> answers = new([asked.Task, Task.FromResult(form("typed since"))]);
        IRenderedComponent<DraftAutosave> cut = Render<DraftAutosave>(p => p
            .Add(a => a.DraftKey, Form)
            .Add(a => a.Fields, () => [])
            .Add(a => a.Texts, asLoaded => asLoaded ? Task.FromResult(form("loaded")) : answers.Dequeue())
            .Add(a => a.OnRestore, _ => Task.FromResult<IReadOnlyList<string>>([])));

        Task<bool> kept = cut.InvokeAsync(() => cut.Instance.KeepAsync());
        if (onItsWayToTheDevice)
        {
            asked.SetResult(form("saved"));
            cut.WaitForAssertion(() => device.Invocations.Should().ContainSingle());
        }
        await cut.InvokeAsync(() => cut.Instance.ClearAsync(saved: form("saved")));
        asked.TrySetResult(form("saved"));
        device.SetResult(true);

        (await kept).Should().BeTrue();
        device.Invocations.Should().HaveCount(onItsWayToTheDevice ? 2 : 1);
        device.Invocations.Last().Arguments[1].Should().BeOfType<string>().Which.Should().Contain("typed since");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // its Discard is agreed to only then
    public async Task APress_WhileADraftIsBeingPutInTheForm_ChangesNothing(bool discardWasAsked)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.Setup<string?>("canalaveDeviceStore.load", Key).SetResult(EnvelopeJson(new() { ["Title"] = "recovered" }));
        TaskCompletionSource<IReadOnlyList<string>> filled = new();
        int fills = 0;
        IRenderedComponent<DraftAutosave> cut = Render<DraftAutosave>(p => p
            .Add(a => a.DraftKey, Form)
            .Add(a => a.Fields, () => new() { ["Title"] = "old" })
            .Add(a => a.Texts, _ => Task.FromResult<Dictionary<string, string?>>([]))
            .Add(a => a.OnRestore, _ => { fills++; return filled.Task; }));

        if (discardWasAsked) await cut.FindButton("Discard").ClickAsync(new());

        // The buttons are disabled, but on a circuit a second press may already be on its way.
        Task[] presses = [.. new[] { "Restore it", "Restore it", "Discard" }
            .Select(text => cut.FindAll("button").Last(b => b.TextContent.Trim() == text).ClickAsync(new()))];
        filled.SetResult([]);
        await Task.WhenAll(presses);

        fills.Should().Be(1);
        cut.FindAll("button").Should().BeEmpty();
        JSInterop.Invocations.Should().NotContain(i => i.Identifier == "canalaveDeviceStore.clear", "the restored text is not submitted yet");
    }

    // On a slow connection, what was typed between the press and the draft was written over, and on offer nowhere.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheForm_TakesNoTyping_WhileADraftIsBeingPutInIt(bool refused)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.Setup<string?>("canalaveDeviceStore.load", Key).SetResult(EnvelopeJson(new() { ["Title"] = "recovered" }));
        TaskCompletionSource<IReadOnlyList<string>> filled = new();
        IRenderedComponent<SaveHold> form = Render<SaveHold>(p => p.Add(h => h.Held, false).AddChildContent<DraftAutosave>(d => d
            .Add(a => a.DraftKey, Form)
            .Add(a => a.Fields, () => new() { ["Title"] = "old" })
            .Add(a => a.Texts, _ => Task.FromResult<Dictionary<string, string?>>([]))
            .Add(a => a.OnRestore, _ => filled.Task)));

        form.FindButton("Restore it").HasAttribute("data-saves").Should().BeTrue("the browser holds the form by it at the press itself");
        Task restored = form.FindButton("Restore it").ClickAsync(new());
        form.Find("[data-save-hold]").HasAttribute("inert").Should().BeTrue();
        if (refused) filled.SetException(new SessionExpiredException());
        else filled.SetResult([]);
        await restored;

        form.Find("[data-save-hold]").HasAttribute("inert").Should().BeFalse();
    }

    // The browser asks for a backup at every press, that on Restore it too, and lets the page go once it is told yes.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABackupAskedForWhileADraftIsBeingPutInTheForm_TellsWhetherTheDeviceHoldsWhatTheFormHeld(bool refused)
    {
        JSInterop.Setup<string?>("canalaveDeviceStore.load", Key).SetResult(EnvelopeJson(new() { ["Title"] = "recovered" }));
        JSRuntimeInvocationHandler<bool> device = JSInterop.Setup<bool>("canalaveDeviceStore.save", _ => true).SetResult(!refused);
        TaskCompletionSource filled = new();
        string title = "loaded";
        IRenderedComponent<DraftAutosave> cut = Render<DraftAutosave>(p => p
            .Add(a => a.DraftKey, Form)
            .Add(a => a.Fields, () => new() { ["Title"] = title })
            .Add(a => a.Texts, _ => Task.FromResult<Dictionary<string, string?>>([]))
            .Add(a => a.OnRestore, async fields =>
            {
                await filled.Task;
                title = fields["Title"]!;
                return [];
            }));
        title = "typed";

        Task restored = cut.FindButton("Restore it").ClickAsync(new());
        Task<bool> kept = cut.InvokeAsync(() => cut.Instance.KeepAsync());
        kept.IsCompleted.Should().BeFalse();
        filled.SetResult();
        await restored;

        (await kept).Should().Be(!refused);
        device.Invocations.Last().Arguments[1].Should().BeOfType<string>().Which.Should().Contain("typed").And.Contain("recovered");
    }
}

/// <summary>
/// <see cref="DraftAutosave"/>'s backups over visits to one editor, on a circuit that loses calls
/// (<see cref="CircuitJSRuntime"/>): the rounds go on after any lost call, and a stored draft leaves the device only once
/// it is restored or discarded. Every wait is on what the device or the page holds, never on a time. Tier: RazorComponents (bUnit).
/// </summary>
public class DraftBackupTests : BunitContext
{
    private const string Form = "draft:test:1";
    private const string Loaded = "loaded";

    private readonly CircuitJSRuntime _browser = new();

    public DraftBackupTests()
    {
        Services.AddSingleton<IJSRuntime>(_browser);
        Services.AddScoped<DeviceStore>();
        Services.AddSingleton<IToastService>(new ToastService());
        Services.AddLogging(logging => logging.AddProvider(_log));
    }

    private const string NotKept = "was not backed up as its page was left";
    private readonly CapturingLoggerProvider _log = new();

    private string _title = "";
    private string _member = "anon";

    private string Key => $"{Form}:{_member}";

    private void SignIn(BunitAuthorizationContext session, int member)
    {
        session.SignInAs(member);
        _member = member.ToString();
    }

    /// <summary>Opens the editor afresh, as after the last visit was left, with the stored text in it.</summary>
    private async Task<IRenderedComponent<DraftAutosave>> VisitAsync(string stored = Loaded, int interval = 150)
    {
        await this.LeaveAsync();
        _browser.Html = _browser.LoadedHtml = stored;
        return Render<DraftAutosave>(p => p
            .Add(a => a.DraftKey, Form)
            .Add(a => a.Interval, TimeSpan.FromMilliseconds(interval))
            .Add(a => a.Fields, () => new() { ["Title"] = _title })
            .Add(a => a.Texts, async asLoaded => new()
            {
                ["Text"] = await _browser.InvokeOnceAsync<string>(asLoaded ? "canalaveEditor.getLoadedHtml" : "canalaveEditor.getHtml"),
            })
            .Add(a => a.OnRestore, async fields =>
            {
                await _browser.InvokeOnceAsync<object?>("canalaveEditor.loadHtml", null, fields["Text"]);
                _title = fields["Title"]!;
                return [];
            }));
    }

    /// <summary>The drafts on the device.</summary>
    private IEnumerable<DraftEnvelope> Drafts()
    {
        if (!_browser.Device.TryGetValue(Key, out string? json)) return [];
        DraftEnvelope draft = JsonSerializer.Deserialize<DraftEnvelope>(json, JsonSerializerOptions.Web)!;
        return [draft, .. draft.Others ?? []];
    }

    private IEnumerable<string?> Kept(string field = "Text") => Drafts().Select(d => d.Fields[field]);

    /// <summary>When each was typed, by which the page tells them apart.</summary>
    private DateTime[] Times() => [.. Drafts().Select(d => d.SavedAtUtc)];

    private static async Task KeepAsync(IRenderedComponent<DraftAutosave> cut) =>
        (await cut.InvokeAsync(() => cut.Instance.KeepAsync())).Should().BeTrue();

    private static async Task EventuallyAsync(Action assertion)
    {
        for (DateTime until = DateTime.UtcNow + BunitContext.DefaultWaitTimeout; DateTime.UtcNow < until; await Task.Delay(20))
        {
            try { assertion(); return; }
            catch (Exception) { /* not yet */ }
        }
        assertion();
    }

    /// <summary>Leaves a draft on the device, as a visit does that types and never submits.</summary>
    private async Task LeaveADraftAsync(string text)
    {
        await VisitAsync();
        await EventuallyAsync(() => _browser.Calls("canalaveEditor.getHtml").Should().BePositive());
        _browser.Html = text;
        await EventuallyAsync(() => Kept().Should().Contain(text));
    }

    private static int Offers(IRenderedComponent<DraftAutosave> cut) => cut.FindAll("button").Count(b => b.TextContent.Trim() == "Restore it");

    [Theory]
    [InlineData("canalaveEditor.getHtml")]
    [InlineData("canalaveDeviceStore.save")]
    public async Task ALostCall_CostsARound_AndTheBackupsGoOn(string function)
    {
        await LeaveADraftAsync("first");

        _browser.Lose(function);
        int calls = _browser.Calls(function);
        _browser.Html = "second";
        await EventuallyAsync(() => _browser.Calls(function).Should().BeGreaterThan(calls));
        _browser.Answer(function);

        await EventuallyAsync(() => Kept().Should().Equal("second"));
    }

    [Fact]
    public async Task AStoredDraft_WhoseReadIsLost_IsNotSavedOver_AndIsOfferedOnceItIsRead()
    {
        await LeaveADraftAsync("draft");
        int loads = _browser.Calls("canalaveDeviceStore.load"), saves = _browser.Calls("canalaveDeviceStore.save");
        _browser.Lose("canalaveDeviceStore.load");

        IRenderedComponent<DraftAutosave> cut = await VisitAsync();
        _browser.Html = "typed meanwhile";
        await EventuallyAsync(() => _browser.Calls("canalaveDeviceStore.load").Should().BeGreaterThan(loads + 2));
        _browser.Calls("canalaveDeviceStore.save").Should().Be(saves, "the device may hold what has not been read");

        _browser.Answer("canalaveDeviceStore.load");
        await EventuallyAsync(() => Offers(cut).Should().Be(1));
        await EventuallyAsync(() => Kept().Should().Equal("typed meanwhile", "draft"));
    }

    // On a shared computer the next member read there what the one before had typed and never posted.
    [Fact]
    public async Task ADraft_IsOfferedAgain_ToTheMemberWhoTypedItAlone()
    {
        BunitAuthorizationContext session = this.AddAuthorization();
        SignIn(session, 1);
        await LeaveADraftAsync("the first member's");

        SignIn(session, 2);
        await LeaveADraftAsync("the second member's");
        Kept().Should().Equal(["the second member's"], "one on offer would be kept beside it");

        SignIn(session, 1);
        IRenderedComponent<DraftAutosave> cut = await VisitAsync();
        await EventuallyAsync(() => Offers(cut).Should().Be(1));
        Kept().Should().Equal("the first member's");
    }

    [Fact]
    public async Task WhatIsTypedOnAPage_WhoseSessionHasEnded_IsKeptForTheMemberWhoOpenedIt()
    {
        BunitAuthorizationContext session = this.AddAuthorization();
        SignIn(session, 1);
        IRenderedComponent<DraftAutosave> cut = await VisitAsync(interval: 60_000);

        session.SetNotAuthorized();
        _browser.Html = "typed";

        (await cut.InvokeAsync(() => cut.Instance.KeepAsync())).Should().BeTrue();
        Kept().Should().Equal("typed");
    }

    /// <summary>Opens the editor on a browser that answers a function only once it has lost some calls of it.</summary>
    private async Task VisitAsync(string function, int losses, Action beforeTheAnswer)
    {
        int calls = _browser.Calls(function);
        _browser.Lose(function);
        await VisitAsync();
        beforeTheAnswer();
        await EventuallyAsync(() => _browser.Calls(function).Should().BeGreaterThanOrEqualTo(calls + losses));
        _browser.Answer(function);
    }

    // Once lost, the first answer comes within a round; three times lost, only after it.
    public static TheoryData<string, int> LateFirstAnswers() => new()
    {
        { "canalaveDeviceStore.load", 1 }, { "canalaveDeviceStore.load", 3 },
        { "canalaveEditor.getLoadedHtml", 1 }, { "canalaveEditor.getLoadedHtml", 3 },
    };

    [Theory]
    [MemberData(nameof(LateFirstAnswers))]
    public async Task WhatIsTypedBeforeTheBrowserFirstAnswers_IsBackedUp(string function, int losses)
    {
        await VisitAsync(function, losses, () => _browser.Html = "typed");
        await EventuallyAsync(() => Kept().Should().Equal("typed"));

        _browser.Device.Clear();
        await VisitAsync(function, losses, () => _title = "a title alone");
        await EventuallyAsync(() => Kept("Title").Should().Equal("a title alone"));
    }

    // Kept on the device, it would be offered over the text that another tab has stored since.
    [Theory]
    [MemberData(nameof(LateFirstAnswers))]
    public async Task AFormNobodyTypedIn_IsNeverBackedUp_HoweverLateTheBrowserFirstAnswers(string function, int losses)
    {
        await VisitAsync(function, losses, () => { });
        await EventuallyAsync(() => _browser.Calls("canalaveEditor.getHtml").Should().BeGreaterThan(2));
        _browser.Calls("canalaveDeviceStore.save").Should().Be(0);
    }

    // A save that landed on a visit whose clear never ran, say: nothing of the draft is unsaved, whatever has been typed
    // since, or saved by a press that leaves the page open.
    [Theory]
    [InlineData("stored", false)]
    [InlineData("stored", true)]
    [InlineData("typed since", true)]
    public async Task ADraftThatWasSaved_IsNotOffered_ThoughTheFirstAnswerComesAfterSomethingIsTyped(string draft, bool saved)
    {
        await LeaveADraftAsync(draft);
        _browser.Lose("canalaveDeviceStore.load");

        IRenderedComponent<DraftAutosave> cut = await VisitAsync(stored: "stored");
        _browser.Html = "typed since";
        if (saved) await cut.InvokeAsync(() => cut.Instance.ClearAsync(saved: new() { ["Title"] = "", ["Text"] = "typed since" }));
        _browser.Answer("canalaveDeviceStore.load");

        await EventuallyAsync(() => Kept().Should().Equal(saved ? [] : ["typed since"]));
        Offers(cut).Should().Be(0);
    }

    [Fact]
    public async Task ADraftOnOffer_StaysOnTheDevice_BesideWhatIsTypedMeanwhile_AndBothAreOfferedNext()
    {
        await LeaveADraftAsync("older");

        await LeaveADraftAsync("newer");

        Kept().Should().Equal("newer", "older");
        IRenderedComponent<DraftAutosave> cut = await VisitAsync();
        await EventuallyAsync(() => Offers(cut).Should().Be(2));

        await cut.FindAll("button").Last(b => b.TextContent.Trim() == "Discard").ClickAsync(new());
        await cut.FindComponent<ConfirmDialog>().FindButton("Discard").ClickAsync(new());
        Offers(cut).Should().Be(1);
        await EventuallyAsync(() => Kept().Should().Equal("newer"));

        await cut.FindButton("Restore it").ClickAsync(new());
        await EventuallyAsync(() => _browser.Html.Should().Be("newer"));
        Offers(cut).Should().Be(0);
        Kept().Should().Equal(["newer"], "it is not submitted yet");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the story was deleted
    public async Task ASubmit_TakesTheFormsOwnBackup_AndLeavesADraftStillOnOffer_UnlessTheContentIsGone(bool gone)
    {
        await LeaveADraftAsync("unanswered");
        IRenderedComponent<DraftAutosave> cut = await VisitAsync();
        await EventuallyAsync(() => Offers(cut).Should().Be(1));
        _browser.Html = "submitted";
        await EventuallyAsync(() => Kept().Should().Equal("submitted", "unanswered"));

        await cut.InvokeAsync(() => cut.Instance.ClearAsync(offersToo: gone));

        Kept().Should().Equal(gone ? [] : ["unanswered"]);
    }

    // A chapter's publish saves the form and leaves it open: what is typed before the next round is not saved yet.
    [Fact]
    public async Task WhatIsTypedRightAfterASaveThatLeavesTheFormOpen_IsBackedUp()
    {
        IRenderedComponent<DraftAutosave> cut = await VisitAsync();
        await EventuallyAsync(() => _browser.Calls("canalaveEditor.getHtml").Should().BePositive());
        _browser.Html = "typed since";

        await cut.InvokeAsync(() => cut.Instance.ClearAsync(saved: new() { ["Title"] = "", ["Text"] = "saved" }));

        await EventuallyAsync(() => Kept().Should().Equal("typed since"));
    }

    [Fact]
    public async Task WhatWasSavedBeforeTheBrowserFirstAnswers_IsNotBackedUp()
    {
        _browser.Lose("canalaveDeviceStore.load");
        IRenderedComponent<DraftAutosave> cut = await VisitAsync();
        _browser.Html = "saved";

        await cut.InvokeAsync(() => cut.Instance.ClearAsync(saved: new() { ["Title"] = "", ["Text"] = "saved" }));
        _browser.Answer("canalaveDeviceStore.load");

        await EventuallyAsync(() => _browser.Calls("canalaveEditor.getHtml").Should().BeGreaterThan(2));
        _browser.Calls("canalaveDeviceStore.save").Should().Be(0);
    }

    // A link to another version of the chapter, or back to reading it, took up to ten seconds of typing with it.
    [Theory]
    [InlineData("typed", "/groups")]
    [InlineData(Loaded, "/groups")]
    [InlineData("typed", "/")] // where the page is already, so the form stays
    public async Task WhatIsTypedSinceTheLastRound_IsBackedUpAsThePageIsLeft(string text, string to)
    {
        await LeaveADraftAsync("older");
        IRenderedComponent<DraftAutosave> cut = await VisitAsync(interval: 60_000); // one round alone, as the editor opens
        await EventuallyAsync(() => Offers(cut).Should().Be(1));
        _browser.Html = text;

        NavigationManager navigation = Services.GetRequiredService<NavigationManager>();
        await cut.InvokeAsync(() => navigation.NavigateTo(to));

        await EventuallyAsync(() => navigation.Uri.Should().EndWith(to));
        Kept().Should().Equal(text == Loaded || to == "/" ? ["older"] : ["typed", "older"]);
        _log.Entries.Should().NotContain(e => e.Message.EndsWith(NotKept));
    }

    // A box tells Blazor what was typed in it once it is left, which a step back by the keyboard does not do.
    [Fact]
    public async Task WhatIsInABoxStillBeingTypedIn_IsBackedUpAsThePageIsLeft()
    {
        IRenderedComponent<DraftAutosave> cut = await VisitAsync(interval: 60_000);
        _browser.LettingGo = () => _title = "still being typed";

        await cut.InvokeAsync(() => Services.GetRequiredService<NavigationManager>().NavigateTo("/groups"));

        await EventuallyAsync(() => Kept("Title").Should().Equal("still being typed"));
    }

    // Else the browser would ask about a form just saved, at a Log out or a reload.
    [Fact]
    public async Task TheBrowserIsToldOfASave_AlsoWhereItHasNotYetSaidWhatItKeeps()
    {
        _browser.Lose("canalaveDeviceStore.load");
        IRenderedComponent<DraftAutosave> cut = await VisitAsync();

        await cut.InvokeAsync(() => cut.Instance.ClearAsync());

        _browser.Calls("canalaveDraftAutosave.saved").Should().Be(1);
        _browser.Calls("canalaveDeviceStore.clear").Should().Be(0, "what the device keeps has not been offered yet");
    }

    // The browser has the form backed up at each press, and a press on the page may do so too. A refused one counted as kept
    // once the next had been sent, and what was typed went with the page without a word.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BackupsMadeAtOnce_CountAsKept_OnlyForWhatTheDeviceHolds(bool refused)
    {
        IRenderedComponent<DraftAutosave> cut = await VisitAsync(interval: 60_000);
        _browser.DeviceRefuses = refused;
        _browser.Lose("canalaveDeviceStore.save");

        Task<bool> first = keepAsync("typed"), second = keepAsync("typed on");
        _browser.Answer("canalaveDeviceStore.save");

        (await Task.WhenAll(first, second)).Should().Equal(!refused, !refused);
        (await keepAsync("typed")).Should().Be(!refused);
        Kept().Should().Equal(refused ? [] : ["typed"]);

        Task<bool> keepAsync(string text) => cut.InvokeAsync(() =>
        {
            _browser.Html = text;
            return cut.Instance.KeepAsync();
        });
    }

    // A circuit dates a draft by the server's clock, WebAssembly by the device's: one may be ahead of the clock that the page runs on.
    [Fact]
    public async Task AChangeToARestoredDraft_ThatIsTakenBack_IsBackedUpToo_ThoughTheDraftIsDatedAhead()
    {
        _browser.Device[Key] = JsonSerializer.Serialize(
            new DraftEnvelope(DateTime.UtcNow.AddHours(1), new() { ["Title"] = "", ["Text"] = "draft" }), JsonSerializerOptions.Web);
        IRenderedComponent<DraftAutosave> cut = await VisitAsync(interval: 60_000);
        await EventuallyAsync(() => Offers(cut).Should().Be(1));
        await cut.FindButton("Restore it").ClickAsync(new());

        foreach (string text in new[] { "draft, changed", "draft" })
        {
            _browser.Html = text;
            (await cut.InvokeAsync(() => cut.Instance.KeepAsync())).Should().BeTrue();
            Kept().Should().Equal(text);
        }
    }

    [Fact]
    public async Task AScriptWhoseStartIsLost_IsStartedAgain()
    {
        _browser.Lose("canalaveDraftAutosave.start");
        await VisitAsync();
        await EventuallyAsync(() => _browser.Calls("canalaveDraftAutosave.start").Should().BeGreaterThan(2));
    }

    [Theory]
    [InlineData("canalaveDraftAutosave.letGo")]
    [InlineData("canalaveDeviceStore.load")]
    [InlineData("canalaveEditor.getHtml")]
    [InlineData("canalaveDeviceStore.save")]
    public async Task APage_IsLeft_ThoughTheBrowserDoesNotAnswer_AndTheLogSaysSo(string function)
    {
        await LeaveADraftAsync("older");
        _browser.Lose(function);
        IRenderedComponent<DraftAutosave> cut = await VisitAsync();
        _browser.Html = "typed";

        NavigationManager navigation = Services.GetRequiredService<NavigationManager>();
        await cut.InvokeAsync(() => navigation.NavigateTo("/groups"));

        await EventuallyAsync(() => navigation.Uri.Should().EndWith("/groups"));
        Kept().Should().Equal("older");
        _log.Entries.Should().Contain(e => e.Message.EndsWith(NotKept));
    }

    [Fact]
    public async Task APressThatKeepsTheForm_WhileTheStoredDraftIsStillBeingRead_HasItOfferedOnce()
    {
        await LeaveADraftAsync("older");
        _browser.Lose("canalaveDeviceStore.load");
        IRenderedComponent<DraftAutosave> cut = await VisitAsync();
        int reads = _browser.Calls("canalaveEditor.getLoadedHtml");

        Task<bool> kept = cut.InvokeAsync(() => cut.Instance.KeepAsync());
        _browser.Answer("canalaveDeviceStore.load");

        (await kept).Should().BeTrue();
        await EventuallyAsync(() => _browser.Calls("canalaveEditor.getLoadedHtml").Should().Be(reads + 2, "the round and the press each ask"));
        await cut.InvokeAsync(() => { });
        Offers(cut).Should().Be(1);
        Kept().Should().Equal("older");
    }

    // The page that was left would store its form over what the one opened since keeps.
    [Fact]
    public async Task ARoundThatComesDueAsThePageIsLeft_IsNotMade()
    {
        await VisitAsync();
        await EventuallyAsync(() => _browser.Calls("canalaveEditor.getHtml").Should().BePositive());
        int rounds = 0;
        await Renderer.Dispatcher.InvokeAsync(() =>
        {
            Thread.Sleep(400); // the round comes due, and waits for the end of this turn
            rounds = _browser.Calls("canalaveEditor.getHtml");
            return DisposeComponentsAsync();
        });

        await Renderer.Dispatcher.InvokeAsync(() => { });

        _browser.Calls("canalaveEditor.getHtml").Should().Be(rounds);
    }

    // A rating read again after a press, say. The next visit would offer the form's old text over one stored elsewhere since.
    [Fact]
    public async Task WhatThePageItselfHasChangedInTheForm_IsNotBackedUp_AndWhatIsTypedAfterItIs()
    {
        IRenderedComponent<DraftAutosave> cut = await VisitAsync();
        await EventuallyAsync(() => _browser.Calls("canalaveEditor.getHtml").Should().BePositive());
        await cut.InvokeAsync(() => cut.Instance.Rebase("Text", _browser.Html = "the page's"));

        int calls = _browser.Calls("canalaveEditor.getHtml");
        await EventuallyAsync(() => _browser.Calls("canalaveEditor.getHtml").Should().BeGreaterThan(calls + 2));
        Kept().Should().BeEmpty();

        _browser.Html = "typed";
        await EventuallyAsync(() => Kept().Should().Equal("typed"));
    }

    // Lost as it is put in the form, before or after it is there, or, before that, as what the form holds is read.
    [Theory]
    [InlineData("canalaveEditor.loadHtml", false)]
    [InlineData("canalaveEditor.loadHtml", true)]
    [InlineData("canalaveEditor.getHtml", false)]
    public async Task ARestoreThatIsLost_SaysSo_AndTheDraftStaysOnOffer(string function, bool answerAlone)
    {
        await LeaveADraftAsync("draft");
        IRenderedComponent<DraftAutosave> cut = await VisitAsync();
        await EventuallyAsync(() => Offers(cut).Should().Be(1));

        _browser.Lose(function, answerAlone);
        await cut.FindButton("Restore it").ClickAsync(new());
        cut.FindAll("[role=alert]").Select(a => a.TextContent).Should().Contain(text => text.Contains(ExceptionPresenter.GenericMessage));
        Offers(cut).Should().Be(1);
        Kept().Should().Contain("draft");
        _browser.Html.Should().Be(answerAlone ? "draft" : Loaded);

        _browser.Answer(function);
        await cut.FindButton("Restore it").ClickAsync(new());
        _browser.Html.Should().Be("draft");
        cut.FindAll("[role=alert]").Should().BeEmpty("nothing was typed, and what a lost restore had left in the form is the draft's own");
    }

    // The form is left as a mixture, or, by a draft that gives it back its loaded text, as nothing worth a backup.
    [Theory]
    [InlineData("draft", "", "typed")]
    [InlineData(Loaded, "", "typed")]
    [InlineData("draft", "a title", Loaded)]
    public async Task ARestoreThatFailsPartway_PutsWhatTheFormHeldOnOffer_AndOnTheDevice(string draft, string title, string text)
    {
        _browser.Device[Key] = JsonSerializer.Serialize(
            new DraftEnvelope(DateTime.UtcNow, new() { ["Title"] = "the draft's", ["Text"] = draft }), JsonSerializerOptions.Web);
        IRenderedComponent<DraftAutosave> cut = await VisitAsync(interval: 60_000);
        await EventuallyAsync(() => Offers(cut).Should().Be(1));
        (_title, _browser.Html) = (title, text);

        _browser.Lose("canalaveEditor.loadHtml", answerAlone: true);
        await cut.FindButton("Restore it").ClickAsync(new());
        _browser.Answer("canalaveEditor.loadHtml");

        (_title, _browser.Html).Should().Be((title, draft));
        Offers(cut).Should().Be(2);
        cut.FindAll("[role=alert]").Last().TextContent.Should().Contain("What the form held before is on offer");
        await KeepAsync(cut);
        Drafts().Select(d => (d.Fields["Title"], d.Fields["Text"])).Should().Contain([(title, text), ("the draft's", draft)]);

        await cut.FindButton("Restore it").ClickAsync(new());
        (_title, _browser.Html).Should().Be((title, text));
    }

    // What was typed had been backed up before the restore failed, and the form was left as it was loaded, so that no later
    // backup takes the place of that one: it came back on the next visit though discarded, or came twice.
    [Theory]
    [InlineData(0, Loaded)]
    [InlineData(1, "typed")]
    public async Task ADiscardAfterARestoreThatFailedPartway_LeavesTheOtherOfferAloneOnTheDevice(int discarded, string left)
    {
        _browser.Device[Key] = JsonSerializer.Serialize(
            new DraftEnvelope(DateTime.UtcNow, new() { ["Title"] = "the draft's", ["Text"] = Loaded }), JsonSerializerOptions.Web);
        IRenderedComponent<DraftAutosave> cut = await VisitAsync(interval: 60_000);
        await EventuallyAsync(() => Offers(cut).Should().Be(1));
        _browser.Html = "typed";
        await KeepAsync(cut);
        _browser.Lose("canalaveEditor.loadHtml", answerAlone: true);
        await cut.FindButton("Restore it").ClickAsync(new());
        Offers(cut).Should().Be(2);

        await DiscardAsync(cut, discarded);

        await KeepAsync(cut);
        Kept().Should().Equal(left);
    }

    // Else the next visit offered the same text twice.
    [Fact]
    public async Task ARestoreTakenBackInTheForm_LeavesWhatIsOnOfferAndInTheFormOnTheDeviceOnce()
    {
        IRenderedComponent<DraftAutosave> cut = await RestoreAndTakeBackAsync();
        Kept().Should().Equal("typed");

        _browser.Html = "typed on";
        await KeepAsync(cut);
        Kept().Should().Equal("typed on", "typed");
    }

    [Theory]
    [InlineData("typed")]
    [InlineData(Loaded)]
    public async Task WhatIsOnOfferAndWasInTheFormAgain_IsGoneOnceDiscarded_UnlessTheFormStillHoldsIt(string form)
    {
        IRenderedComponent<DraftAutosave> cut = await RestoreAndTakeBackAsync();
        _browser.Html = form;
        await KeepAsync(cut);

        await DiscardAsync(cut, 0);

        await KeepAsync(cut);
        Offers(cut).Should().Be(0);
        Kept().Should().Equal(form == Loaded ? [] : [form]);
    }

    /// <summary>Restores a draft over what was typed, and takes it back in the form, as by Ctrl+Z.</summary>
    private async Task<IRenderedComponent<DraftAutosave>> RestoreAndTakeBackAsync()
    {
        await LeaveADraftAsync("draft");
        IRenderedComponent<DraftAutosave> cut = await VisitAsync(interval: 60_000);
        await EventuallyAsync(() => Offers(cut).Should().Be(1));
        _browser.Html = "typed";
        await cut.FindButton("Restore it").ClickAsync(new());
        _browser.Html = "typed";
        await KeepAsync(cut);
        return cut;
    }

    private static async Task DiscardAsync(IRenderedComponent<DraftAutosave> cut, int offer)
    {
        await cut.FindAll("button").Where(b => b.TextContent.Trim() == "Discard").ElementAt(offer).ClickAsync(new());
        await cut.FindComponent<ConfirmDialog>().FindButton("Discard").ClickAsync(new());
    }

    // As where a story's tags cannot be read: the form is as it was, and the same text on offer beside it would only puzzle.
    [Fact]
    public async Task ARestoreThatFailsBeforeAnythingIsPutInTheForm_OffersNothingMore()
    {
        await LeaveADraftAsync("draft");
        IRenderedComponent<DraftAutosave> cut = await VisitAsync(interval: 60_000);
        await EventuallyAsync(() => Offers(cut).Should().Be(1));
        _browser.Html = "typed";

        _browser.Lose("canalaveEditor.loadHtml");
        await cut.FindButton("Restore it").ClickAsync(new());

        _browser.Html.Should().Be("typed");
        Offers(cut).Should().Be(1);
        await KeepAsync(cut);
        Kept().Should().Equal("typed", "draft");
    }

    // The draft's fields took the place of what was typed before the offer was noticed, on the device too.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatTheFormHoldsUnsaved_IsOnOffer_OnceADraftHasTakenItsPlace_AndEitherCanBeHadBack(bool backedUpBefore)
    {
        await LeaveADraftAsync("draft");
        IRenderedComponent<DraftAutosave> cut = await VisitAsync(interval: 60_000);
        await EventuallyAsync(() => Offers(cut).Should().Be(1));
        (_title, _browser.Html) = ("a title", "typed");
        if (backedUpBefore) await KeepAsync(cut);
        DateTime[] times = Times();

        foreach ((string title, string text) in new[] { ("", "draft"), ("a title", "typed"), ("", "draft") })
        {
            await cut.FindButton("Restore it").ClickAsync(new());

            (_title, _browser.Html).Should().Be((title, text));
            Offers(cut).Should().Be(1);
            await KeepAsync(cut);
            Kept().Should().BeEquivalentTo("draft", "typed");
            Kept("Title").Should().BeEquivalentTo("", "a title");
            Times().Should().Contain(times, "one that the device held already keeps its time");
        }
    }

    [Fact]
    public async Task ADraftRestoredBefore_IsOnOfferAgain_OnceASecondOneTakesItsPlace()
    {
        await LeaveADraftAsync("older");
        await LeaveADraftAsync("newer");
        IRenderedComponent<DraftAutosave> cut = await VisitAsync();
        await EventuallyAsync(() => Offers(cut).Should().Be(2));
        DateTime[] times = Times();

        await cut.FindButton("Restore it").ClickAsync(new());
        Offers(cut).Should().Be(1, "nothing was typed before it");
        await cut.FindButton("Restore it").ClickAsync(new());

        _browser.Html.Should().Be("older");
        Offers(cut).Should().Be(1);
        await cut.FindButton("Restore it").ClickAsync(new());
        _browser.Html.Should().Be("newer");
        await KeepAsync(cut);
        Kept().Should().BeEquivalentTo("newer", "older");
        Times().Should().BeEquivalentTo(times);
    }

    [Fact]
    public async Task ADiscard_WhileABackupIsOnItsWay_TakesTheDraft_AndTheBackupIsMadeAgain()
    {
        await LeaveADraftAsync("draft");
        IRenderedComponent<DraftAutosave> cut = await VisitAsync();
        await EventuallyAsync(() => Offers(cut).Should().Be(1));
        int saves = _browser.Calls("canalaveDeviceStore.save");
        _browser.Lose("canalaveDeviceStore.save");
        _browser.Html = "typed";
        await EventuallyAsync(() => _browser.Calls("canalaveDeviceStore.save").Should().BeGreaterThan(saves));

        await cut.FindButton("Discard").ClickAsync(new());
        await cut.FindComponent<ConfirmDialog>().FindButton("Discard").ClickAsync(new());
        Offers(cut).Should().Be(0);
        Kept().Should().BeEmpty();

        _browser.Answer("canalaveDeviceStore.save");
        await EventuallyAsync(() => Kept().Should().Equal("typed"));
    }
}
