using System.Text.Json;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.LateAnswerTests;
using static TheCanalaveLibrary.Tests.RazorComponents.ManualTreeTestSupport;
using static TheCanalaveLibrary.Tests.RazorComponents.StoryListingTestSupport;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// What a page does when a circuit loses a call to the browser (<see cref="BrowserCalls"/>), over
/// <see cref="CircuitJSRuntime"/>: a press says that it failed and keeps the text, what the device holds is read again
/// before anything is saved over it, and what a page starts in the browser is started again. The draft backups are
/// <see cref="DraftAutosaveTests"/>'. Tier: RazorComponents (bUnit).
/// </summary>
public class LostBrowserCallTests : BunitContext
{
    private readonly CircuitJSRuntime _browser = new();

    private const string Typed = "<p>typed</p>";

    [Fact]
    public async Task ACallMadeOnce_AndLost_IsAFailure_NotACancellation()
    {
        _browser.Lose("canalaveEditor.getHtml");

        Func<Task> read = () => _browser.InvokeOnceAsync<string>("canalaveEditor.getHtml");

        await read.Should().ThrowAsync<TimeoutException>("Blazor drops a cancelled press without a word");
    }

    // ── Presses that read an editor ───────────────────────────────────────────────

    [Theory]
    [InlineData(typeof(CommentEditor), "Save")]
    [InlineData(typeof(MessageComposer), "Send")]
    [InlineData(typeof(ProfileSettingsForm), "Save Profile")]
    public void APressWhoseReadOfTheEditorIsLost_SaysSo_AndSendsTheTextOnTheNext(Type form, string button)
    {
        Services.AddSingleton<IJSRuntime>(_browser);
        _browser.Html = Typed;
        List<object?> sent = [];
        IRenderedComponent<DynamicComponent> cut = Render<DynamicComponent>(p => p.Add(c => c.Type, form).Add(c => c.Parameters,
            new Dictionary<string, object>
            {
                [form == typeof(CommentEditor) ? "OnSave" : form == typeof(MessageComposer) ? "OnSend" : "OnSaveProfile"] =
                    form == typeof(ProfileSettingsForm)
                        ? EventCallback.Factory.Create<UpdateProfileDto>(this, dto => sent.Add(dto.ProfileTextHtml))
                        : EventCallback.Factory.Create<string>(this, sent.Add),
            }));

        _browser.Lose("canalaveEditor.getHtml");
        cut.FindButton(button).Click();
        cut.WaitForAssertion(() => cut.Find("[role=alert]").TextContent.Should().Contain(ExceptionPresenter.GenericMessage));
        sent.Should().BeEmpty();

        _browser.Answer("canalaveEditor.getHtml");
        cut.FindButton(button).Click();
        cut.WaitForAssertion(() => sent.Should().Equal([Typed]));
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    [Fact]
    public void ARecommendationWhoseTextIsLostOnTheWay_SaysSo_AndItsMeterGoesOn()
    {
        Services.AddSingleton<IJSRuntime>(_browser);
        _browser.Lose("canalaveEditor.getHtml"); // the meter's first read
        List<string> sent = [];
        IRenderedComponent<RecommendationEditor> cut = Render<RecommendationEditor>(p => p.Add(c => c.OnSave, sent.Add));
        SpinWait.SpinUntil(() => _browser.Calls("canalaveEditor.getHtml") > 0, BunitContext.DefaultWaitTimeout).Should().BeTrue();
        _browser.Html = $"<p>{new string('a', RecommendationConstants.MinLength)}</p>";
        _browser.Answer("canalaveEditor.getHtml");
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("minimum met"));

        _browser.Lose("canalaveEditor.getHtml");
        cut.FindButton("Submit Recommendation").Click();

        cut.WaitForAssertion(() => cut.Find("[role=alert]").TextContent.Should().Contain(ExceptionPresenter.GenericMessage));
        sent.Should().BeEmpty();
    }

    [Fact]
    public void APreviewWhoseReadIsLost_SaysSo_AndOpensOnTheNextPress()
    {
        Services.AddSingleton<IJSRuntime>(_browser);
        _browser.Html = Typed;
        IRenderedComponent<EditorView> cut = Render<EditorView>();

        _browser.Lose("canalaveEditor.getHtml");
        cut.FindButton("Preview").Click();
        cut.WaitForAssertion(() => cut.Find("[role=alert]").TextContent.Should().Contain(ExceptionPresenter.GenericMessage));
        cut.FindAll("[role=dialog]").Should().BeEmpty();

        _browser.Answer("canalaveEditor.getHtml");
        cut.FindButton("Preview").Click();
        cut.WaitForAssertion(() => cut.Find("[role=dialog]").InnerHtml.Should().Contain(Typed));
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    [Fact]
    public void AVouchWhoseNoteIsLostOnTheWay_KeepsTheDialogWithIt_AndGoesOutOnTheNextPress()
    {
        Services.AddSingleton<IJSRuntime>(_browser);
        Services.AddScoped<IFollowingWriteService>(_ => new FakeFollowingWriteService());
        IRenderedComponent<VouchButton> cut = Render<VouchButton>(p => p.Add(c => c.TargetUserId, 42).Add(c => c.IsFollowing, true));
        cut.FindButton("Vouch").Click();
        EditorView editor = cut.FindComponent<EditorView>().Instance;

        _browser.Lose("canalaveEditor.getHtml");
        cut.FindButton("Submit vouch").Click();
        cut.WaitForAssertion(() => cut.Find("[role=dialog] [role=alert]").TextContent.Should().Contain(ExceptionPresenter.GenericMessage));
        cut.FindComponent<EditorView>().Instance.Should().BeSameAs(editor, "a new one would have lost the note");

        _browser.Answer("canalaveEditor.getHtml");
        cut.WaitForAssertion(() => cut.FindButton("Submit vouch"));
        cut.FindButton("Submit vouch").Click();
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("✓ Vouched"));
        cut.FindAll("[role=dialog]").Should().BeEmpty();
    }

    [Fact]
    public void AVouchWhoseNoteIsLostOnTheWay_CanStillBeCancelled()
    {
        Services.AddSingleton<IJSRuntime>(_browser);
        Services.AddScoped<IFollowingWriteService>(_ => new FakeFollowingWriteService());
        IRenderedComponent<VouchButton> cut = Render<VouchButton>(p => p.Add(c => c.TargetUserId, 42).Add(c => c.IsFollowing, true));
        cut.FindButton("Vouch").Click();
        _browser.Lose("canalaveEditor.getHtml");
        cut.FindButton("Submit vouch").Click();
        cut.WaitForAssertion(() => cut.Find("[role=dialog] [role=alert]"));
        cut.WaitForAssertion(() => cut.FindButton("Submit vouch"));

        cut.FindButton("Cancel").Click();

        cut.WaitForAssertion(() => cut.FindAll("[role=dialog]").Count.Should().Be(0));
    }

    [Fact]
    public async Task ASaveWhoseReadOfTheEditorIsLost_SaysSo_AndTheFormCanBeSavedAgain()
    {
        await using AnswerDesk desk = Desk();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ChapterEditorPage), new Route { ["StoryId"] = 7, ["ChapterNumber"] = 1, ["VersionOrder"] = 1 });
        await desk.SettleAsync();

        _browser.Lose("canalaveEditor.getHtml");
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => cut.Find("form [role=alert]").TextContent.Should().Contain(ExceptionPresenter.GenericMessage));
        cut.FindButton("Save Changes").HasAttribute("disabled").Should().BeFalse();
        desk.Calls.Should().NotContain(c => c.StartsWith(nameof(IChapterWriteService.UpdateChapterContentAsync)));

        _browser.Answer("canalaveEditor.getHtml");
        cut.Find("form").Submit();
        await EventuallyAsync(desk, () => desk.Calls.Any(c => c.StartsWith(nameof(IChapterWriteService.UpdateChapterContentAsync))));
    }

    [Fact]
    public async Task AnImportThatDidNotReachTheEditor_SaysSo_AndIsStillOnOffer()
    {
        await using AnswerDesk desk = Desk();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ChapterEditorPage), new Route { ["StoryId"] = 7, ["ChapterNumber"] = 1, ["VersionOrder"] = 1 });
        await desk.SettleAsync();
        Raise<ChapterFileImport>(i => i.OnImported.InvokeAsync(new(null, "<p>Imported</p>", 1, [])))(cut);

        _browser.Lose("canalaveEditor.loadHtml");
        Press("Replace editor content")(cut);
        cut.WaitForAssertion(() => cut.Find("form [role=alert]").TextContent.Should().Contain("The imported text was not put in the editor."));

        _browser.Answer("canalaveEditor.loadHtml");
        Press("Replace editor content")(cut);
        cut.WaitForAssertion(() => cut.Markup.Should().NotContain("Replace editor content"));
        _browser.Html.Should().Be("<p>Imported</p>");
        cut.FindAll("form [role=alert]").Should().BeEmpty();
    }

    // Its editor has left the page by the time the call has run into its limit, and the browser keeps it until then.
    [Theory]
    [InlineData("Send Reply")]
    [InlineData("Save")]
    [InlineData("Reply")]
    public async Task ATextLostOnTheWay_OnceItsBoxHasGone_IsGivenBack_AndNotSent(string button)
    {
        await using AnswerDesk desk = Desk();
        (IRenderedComponent<DynamicComponent> cut, Action leave) = await OpenABoxAsync(desk, button);
        _browser.Html = Typed;
        _browser.Lose("canalaveEditor.getHtml");
        int forgotten = _browser.Calls("canalaveEditor.forget");
        await cut.InvokeAsync(() => // in one turn, so that the call's limit cannot run out in between
        {
            cut.Find($"[aria-label='{button}']").Click();
            leave();
        });
        await EventuallyAsync(desk, () => _browser.Calls("canalaveEditor.getHtml") > 1, "it is asked for again");
        _browser.Calls("canalaveEditor.forget").Should().Be(forgotten, "the browser has nothing to give once it has let the editor go");

        _browser.Answer("canalaveEditor.getHtml");

        await EventuallyAsync(desk, () => cut.FindAll("[role=dialog] [role=alert]").Count == 1);
        cut.Find("[role=dialog] [role=alert]").TextContent.Should().Contain("Your ").And.Contain(ExceptionPresenter.GenericMessage);
        cut.Find("[role=dialog]").InnerHtml.Should().Contain(Typed);
        await EventuallyAsync(desk, () => _browser.Calls("canalaveEditor.forget") == forgotten + 1);
        desk.Calls.Should().NotContain(c => c.StartsWith("Send") || c.StartsWith("Edit") || c.StartsWith("Post"));
    }

    // The press itself came once the box had gone, and the connection was lost before the browser could say so.
    [Theory]
    [InlineData("Send Reply")]
    [InlineData("Save")]
    [InlineData("Reply")]
    public async Task APressOnABoxThatHadGone_HeardOfTooLate_GivesTheTextBack_AndSendsNothing(string button)
    {
        await using AnswerDesk desk = Desk();
        (IRenderedComponent<DynamicComponent> cut, Action leave) = await OpenABoxAsync(desk, button);
        (_browser.Html, _browser.PressedLate) = (Typed, true);
        _browser.Lose("canalaveEditor.pressedLate");
        int forgotten = _browser.Calls("canalaveEditor.forget");
        await cut.InvokeAsync(leave);
        await EventuallyAsync(desk, () => _browser.Calls("canalaveEditor.pressedLate") > 1, "it is asked again");

        _browser.Answer("canalaveEditor.pressedLate");

        await EventuallyAsync(desk, () => cut.FindAll("[role=dialog] [role=alert]").Count == 1);
        cut.Find("[role=dialog] [role=alert]").TextContent.Should().Contain("Your ").And.Contain(ExceptionPresenter.GenericMessage);
        cut.Find("[role=dialog]").InnerHtml.Should().Contain(Typed);
        await EventuallyAsync(desk, () => _browser.Calls("canalaveEditor.forget") == forgotten + 1);
        desk.Calls.Should().NotContain(c => c.StartsWith("Send") || c.StartsWith("Edit") || c.StartsWith("Post"));
    }

    // The reload after another action takes the box away while its press still waits for the text.
    [Fact]
    public async Task ARecommendationsEdit_WhoseTextIsLostOnTheWay_IsGivenBack_OnceItsCardHasGone()
    {
        await using AnswerDesk desk = Desk();
        _browser.Html = $"<p>{new string('a', RecommendationConstants.MinLength)}</p>";
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(RecommendationSection), AcceptedActionReloadTests.AuthorsRecs);
        await desk.SettleAsync();
        AcceptedActionReloadTests.Cards(RecommendationStatusEnum.Approved, own: true)(cut);
        Raise<RecommendationCard>(c => c.OnEdit.InvokeAsync(c.Rec.RecommendationId))(cut);
        await EventuallyAsync(desk, () => !cut.Find("[aria-label='Save Changes']").HasAttribute("disabled"));
        _browser.Lose("canalaveEditor.getHtml");
        int asked = _browser.Calls("canalaveEditor.getHtml");
        desk.Answers["GetForStoryAsync"] = new List<RecommendationDto>();
        await cut.InvokeAsync(() => cut.Find("[aria-label='Save Changes']").Click());
        AcceptedActionReloadTests.Highlight(0)(cut);
        await EventuallyAsync(desk, () => cut.FindComponents<RecommendationEditor>().Count == 0 && _browser.Calls("canalaveEditor.getHtml") > asked + 2);

        _browser.Answer("canalaveEditor.getHtml");

        await EventuallyAsync(desk, () => cut.FindAll("[role=dialog] [role=alert]").Count == 1);
        cut.Find("[role=dialog]").InnerHtml.Should().Contain(_browser.Html);
        desk.Calls.Should().NotContain(c => c.StartsWith("EditAsync"));
    }

    // The writer has one listed already, whose edit they open while the press still waits for the text.
    [Fact]
    public async Task ANewRecommendation_WhoseTextIsLostOnTheWay_IsGivenBack_OnceAnEditWasOpened()
    {
        await using AnswerDesk desk = Desk();
        _browser.Html = $"<p>{new string('a', RecommendationConstants.MinLength)}</p>";
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(RecommendationSection), new Route { ["StoryId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer });
        await desk.SettleAsync();
        Press("Recommend this story")(cut);
        await EventuallyAsync(desk, () => !cut.Find("[aria-label='Submit Recommendation']").HasAttribute("disabled"));
        AcceptedActionReloadTests.Cards(RecommendationStatusEnum.Approved, own: true)(cut);
        _browser.Lose("canalaveEditor.getHtml");
        int asked = _browser.Calls("canalaveEditor.getHtml");
        await cut.InvokeAsync(() => // in one turn, as above
        {
            cut.Find("[aria-label='Submit Recommendation']").Click();
            Raise<RecommendationCard>(c => c.OnEdit.InvokeAsync(c.Rec.RecommendationId))(cut);
        });
        await EventuallyAsync(desk, () => _browser.Calls("canalaveEditor.getHtml") > asked + 1);

        _browser.Answer("canalaveEditor.getHtml");

        await EventuallyAsync(desk, () => cut.FindAll("[role=dialog] [role=alert]").Count == 1);
        cut.Find("[role=dialog] [role=alert]").TextContent.Should().Contain("Your recommendation was not submitted.");
        cut.Find("[role=dialog]").InnerHtml.Should().Contain(_browser.Html);
        desk.Calls.Should().NotContain(c => c.StartsWith("SubmitAsync"));
    }

    private async Task<(IRenderedComponent<DynamicComponent> Cut, Action Leave)> OpenABoxAsync(AnswerDesk desk, string button)
    {
        Route conversation(int id) => new() { ["ConversationId"] = id };
        IRenderedComponent<DynamicComponent> cut = button == "Send Reply"
            ? desk.Open(typeof(MessagesPage), conversation(6))
            : desk.Open(typeof(CommentSection), new Route { ["ChapterId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer });
        await desk.SettleAsync();
        if (button == "Send Reply") return (cut, () => AnswerDesk.Move(cut, conversation(7)));

        void open(int nth) => RaiseNth<CommentItem>(nth, c => (button == "Save" ? c.OnEdit : c.OnReply).InvokeAsync(c.Comment.CommentId))(cut);
        open(0);
        return (cut, () => open(1));
    }

    [Fact]
    public async Task ATextLostOnTheWay_OfABoxThatWasCancelled_IsNotSpokenOf()
    {
        await using AnswerDesk desk = Desk();
        (IRenderedComponent<DynamicComponent> cut, _) = await OpenABoxAsync(desk, "Reply");
        _browser.Lose("canalaveEditor.getHtml");
        AngleSharp.Dom.IElement cancel = cut.Find("[aria-label='Cancel']"); // as the browser still has it after the press, not disabled
        await cut.InvokeAsync(() => // in one turn, as above
        {
            cut.Find("[aria-label='Reply']").Click();
            cancel.Click();
        });
        await EventuallyAsync(desk, () => _browser.Calls("canalaveEditor.getHtml") > 1);

        _browser.Answer("canalaveEditor.getHtml");

        await EventuallyAsync(desk, () => _browser.Calls("canalaveEditor.forget") == 1);
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    [Fact]
    public async Task AnEditorThatLeavesWithNoTextOnItsWay_IsLetGo()
    {
        await using AnswerDesk desk = Desk();
        (_, Action leave) = await OpenABoxAsync(desk, "Save");

        leave();

        await EventuallyAsync(desk, () => _browser.Calls("canalaveEditor.forget") == 1);
    }

    // ── What a page starts in the browser ─────────────────────────────────────────

    [Theory]
    [InlineData(typeof(EditorView), "canalaveEditor.start")]
    [InlineData(typeof(LostChanges), "canalaveLostChanges.start")]
    public void AScriptWhoseStartIsLost_IsStartedAgain(Type component, string start)
    {
        Services.AddSingleton<IJSRuntime>(_browser);
        Services.AddSingleton<IToastService>(new ToastService());
        _browser.Lose(start);

        Render<DynamicComponent>(p => p.Add(c => c.Type, component));

        SpinWait.SpinUntil(() => _browser.Calls(start) >= 3, BunitContext.DefaultWaitTimeout).Should().BeTrue();
    }

    [Fact]
    public async Task AMapWhoseGesturesAreLostOnTheWay_GetsThemAgain()
    {
        await using AnswerDesk desk = Desk();
        _browser.Lose("canalaveManualTree.attachZoom");
        _browser.Lose("canalaveManualTree.attachPanelDrag");

        desk.Open(typeof(DeepDiveTab), new Route { ["RootStory"] = MakeStory(1) });

        await EventuallyAsync(desk, () => _browser.Calls("canalaveManualTree.attachZoom") > 1
                                          && _browser.Calls("canalaveManualTree.attachPanelDrag") > 1);
    }

    [Fact]
    public async Task AChaptersTracking_LostOnTheWay_IsRegisteredAgain_ButNotOnceTheReaderHasLeft()
    {
        await using AnswerDesk desk = Desk();
        _browser.Lose("readingProgress.register");
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ChapterReadingPage), new Route { ["StoryId"] = 7, ["ChapterNumber"] = 11 });
        await EventuallyAsync(desk, () => _browser.Calls("readingProgress.register") >= 2);

        await cut.InvokeAsync(async () => await cut.FindComponent<ChapterReadingPage>().Instance.DisposeAsync());
        int registered = _browser.Calls("readingProgress.register");
        await Task.Delay(400);

        _browser.Calls("readingProgress.register").Should().Be(registered);
        await desk.SettleAsync(); // throws what the page left unhandled
    }

    [Fact]
    public async Task AMoveToAnotherChapter_WaitsOnNoCallToTheBrowser_AndCountsNoReportOfTheLastOne()
    {
        await using AnswerDesk desk = Desk();
        Route chapter(int number) => new() { ["StoryId"] = 7, ["ChapterNumber"] = number };
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ChapterReadingPage), chapter(11));
        await EventuallyAsync(desk, () => _browser.Calls("readingProgress.register") == 1);
        ChapterReadingPage page = cut.FindComponent<ChapterReadingPage>().Instance;
        int left = page.Chapter!.ChapterId;

        _browser.Lose("readingProgress.dispose");
        _browser.Lose("readingProgress.register");
        AnswerDesk.Move(cut, chapter(12));
        await desk.SettleAsync();
        page.Chapter!.ChapterId.Should().NotBe(left);
        cut.FindAll("#chapter-body").Should().ContainSingle("the chapter is shown, not only read");

        _ = cut.InvokeAsync(() => page.OnScrollProgress(1f)); // sent from the last chapter's end
        await desk.SettleAsync();
        desk.Calls.Should().NotContain(c => c.StartsWith("RecordProgressAsync"));

        _browser.Answer("readingProgress.register");
        await EventuallyAsync(desk, () =>
        {
            _ = page.OnScrollProgress(1f);
            return desk.Calls.Any(c => c.StartsWith($"RecordProgressAsync({page.Chapter!.ChapterId},"));
        });
    }

    [Fact]
    public async Task AStorysViewPing_LostOnTheWay_IsRegisteredAgain()
    {
        await using AnswerDesk desk = Desk();
        _browser.Lose("viewPing.register");

        desk.Open(typeof(StoryPage), new Route { ["StoryId"] = 7 });

        await EventuallyAsync(desk, () => _browser.Calls("viewPing.register") > 2);
    }

    [Fact]
    public async Task AStorysViewPing_ThatHasCome_IsNotRegisteredAgain_ThoughItsAnswerWasLost()
    {
        await using AnswerDesk desk = Desk();
        _browser.Lose("viewPing.register", answerAlone: true);
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(StoryPage), new Route { ["StoryId"] = 7 });
        await EventuallyAsync(desk, () => _browser.Calls("viewPing.register") > 0);

        StoryPage page = cut.FindComponent<StoryPage>().Instance;
        int registered = 0; // by the time of the ping: more than one where the test was slow to send it
        await cut.InvokeAsync(() =>
        {
            _ = page.OnViewPing();
            registered = _browser.Calls("viewPing.register");
        });
        await Task.Delay(400);
        await desk.SettleAsync();

        _browser.Calls("viewPing.register").Should().Be(registered, "a registration after the ping counts a second view");
    }

    // ── What the device keeps ─────────────────────────────────────────────────────

    public static TheoryData<Type, string> Maps() => new() { { typeof(ExploreTab), "explore" }, { typeof(DeepDiveTab), "deepdive" } };

    private const int Kept = 20;

    private string KeepAMap(string mode, int? viewer = null)
    {
        ManualTreeNode root = new() { EntityId = 1, IsStory = true };
        root.AddChild(false, Kept, ManualTreeEdge.StoryFavoriter, ghost: false);
        root.AddChild(false, 21, ManualTreeEdge.StoryFavoriter, ghost: false); // gone since, so the map is pruned
        string key = ManualTreeStore.TreeKey(mode, rootIsStory: true, 1, viewer);
        _browser.Device[key] = JsonSerializer.Serialize(root.ToPersisted(), JsonSerializerOptions.Web);
        return key;
    }

    [Theory]
    [MemberData(nameof(Maps))]
    public async Task AMapKeptOnTheDevice_WhoseReadIsLost_IsReadAgain_AndNotSavedOver(Type tab, string mode)
    {
        await using AnswerDesk desk = Desk(new() { Displays = new([new(1, "Root", null)], [new(Kept, "Kept", null)]) });
        string key = KeepAMap(mode), kept = _browser.Device[key];
        _browser.Lose("canalaveDeviceStore.load");

        IRenderedComponent<DynamicComponent> cut = desk.Open(tab, new Route { ["RootStory"] = MakeStory(1) });
        await EventuallyAsync(desk, () => _browser.Calls("canalaveDeviceStore.load") > 1);
        cut.Render();
        cut.FindAll("[data-tree-node]").Count.Should().Be(0, "a click on a node would save the map as it is here over the kept one");
        _browser.Device[key].Should().Be(kept);

        _browser.Answer("canalaveDeviceStore.load");
        await EventuallyAsync(desk, () => cut.FindAll("[data-tree-node]").Count == 2);
        await EventuallyAsync(desk, () => !_browser.Device[key].Contains("21"), "a pruned map is saved back");
        _browser.Device[key].Should().Contain("20");
    }

    // On a shared computer the next member found there the map that the one before had built.
    [Theory]
    [MemberData(nameof(Maps))]
    public async Task AMapKeptOnTheDevice_IsShownAgain_ToTheMemberWhoBuiltItAlone(Type tab, string mode)
    {
        string key = KeepAMap(mode, viewer: 7), kept = _browser.Device[key];
        foreach ((int? viewer, int nodes) in new (int?, int)[] { (8, 1), (null, 1), (7, 2) })
        {
            _browser.Device[key].Should().Be(kept);
            await using AnswerDesk desk = Desk(new() { Displays = new([new(1, "Root", null)], [new(Kept, "Kept", null)]) });
            IRenderedComponent<DynamicComponent> cut = desk.Open(tab, new Route { ["RootStory"] = MakeStory(1), ["CurrentUserId"] = viewer });

            await EventuallyAsync(desk, () => cut.FindAll("[data-tree-node]").Count > 0);
            cut.FindAll("[data-tree-node]").Count.Should().Be(nodes);
        }
    }

    [Theory]
    [MemberData(nameof(Maps))]
    public async Task AMapWhoseSaveIsLost_ShowsWhatThePressBrought_AndIsSavedAgain(Type tab, string mode)
    {
        await using AnswerDesk desk = Desk(new()
        {
            Displays = new([new(1, "Root", null)], [new(Kept, "Kept", null)]),
            UserResult = new() { Authored = new([MakeStory(33, "Brought")], 1), PinnedStoryId = 33 },
        });
        string key = KeepAMap(mode);
        IRenderedComponent<DynamicComponent> cut = desk.Open(tab, new Route { ["RootStory"] = MakeStory(1) });
        await EventuallyAsync(desk, () => cut.FindAll("[data-tree-node]").Count == 2);
        string before = _browser.Device[key];

        _browser.Lose("canalaveDeviceStore.save");
        cut.FindAll("[data-tree-node]")[1].Click();
        await EventuallyAsync(desk, () => cut.Markup.Contains("Brought"));
        if (tab == typeof(ExploreTab)) cut.FindButton("+ Add to tree").Click();
        _browser.Device[key].Should().Be(before, "the browser has not had the save yet, and the page did not wait for it");

        _browser.Answer("canalaveDeviceStore.save");
        await EventuallyAsync(desk, () => _browser.Device[key].Contains("33"));
    }

    [Theory]
    [MemberData(nameof(Maps))]
    public async Task AMapReset_WhileTheKeptOneIsBeingRestored_StaysReset(Type tab, string mode)
    {
        await using AnswerDesk desk = new(services => services.AddSingleton<IJSRuntime>(_browser));
        KeepAMap(mode);
        desk.HoldNext(nameof(IManualTreeSearchReadService.GetNodeDisplaysAsync));
        IRenderedComponent<DynamicComponent> cut = desk.Open(tab, new Route { ["RootStory"] = MakeStory(1) });
        await EventuallyAsync(desk, () => desk.Held is not null);

        cut.FindButton("Reset").Click();
        await EventuallyAsync(desk, () => cut.FindAll("[data-tree-node]").Count > 0);
        string reset = AnswerDesk.Shows(cut);
        await desk.ReleaseAsync();

        AnswerDesk.Shows(cut).Should().Be(reset);
    }

    [Fact]
    public async Task AMapReset_WhileTheDefaultFilterIsBeingRead_ShowsConnectionsUnderIt()
    {
        FakeManualTreeSearchReadService map = new();
        await using AnswerDesk desk = Desk(map);
        desk.HoldNext(nameof(IDiscoveryDefaultsReadService.GetDefaultExcludedInteractionsAsync));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ExploreTab),
            new Route { ["RootUser"] = MakeUser(10), ["CurrentUserId"] = AnswerDesk.Viewer });

        cut.FindButton("Reset").Click();
        await desk.SettleAsync();
        await desk.ReleaseAsync();

        await EventuallyAsync(desk, () => map.LastUserRequest?.Filter is not null);
    }

    private static readonly DiscoveryFilterSnapshot KeptFilter =
        new("kept", [], [], TagIncludeMode.And, [], [], [], DefaultSortOrder.Random);

    private static string? Searched(IRenderedComponent<DynamicComponent> cut) =>
        cut.FindComponent<ResultsFilterPanel>().Instance.InitialFilter?.TextQuery;

    [Fact]
    public async Task AFilterKeptOnTheDevice_WhoseReadIsLost_IsReadAgain()
    {
        await using AnswerDesk desk = Desk();
        _browser.Device[SearchPage.FilterKey(AnswerDesk.Viewer)] = JsonSerializer.Serialize(KeptFilter, JsonSerializerOptions.Web);
        _browser.Lose("canalaveDeviceStore.load");

        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SearchPage), new Route());
        await EventuallyAsync(desk, () => _browser.Calls("canalaveDeviceStore.load") > 0);
        _browser.Answer("canalaveDeviceStore.load");

        await EventuallyAsync(desk, () => Searched(cut) == "kept");
    }

    [Fact]
    public async Task AFilterWhoseSaveIsLost_ShowsItsStories_AndIsKeptOnceTheBrowserAnswers()
    {
        await using AnswerDesk desk = Desk();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SearchPage), new Route());
        await desk.SettleAsync();
        string key = SearchPage.FilterKey(AnswerDesk.Viewer);

        _browser.Lose("canalaveDeviceStore.save");
        Raise<ResultsFilterPanel>(p => p.OnSearch.InvokeAsync(new StoryFilterDto { TextQuery = "applied" }))(cut);
        await desk.SettleAsync();
        cut.FindComponents<StoryCard>().Should().NotBeEmpty("the stories do not wait for the device");
        _browser.Device.Should().NotContainKey(key);

        _browser.Answer("canalaveDeviceStore.save");
        await EventuallyAsync(desk, () => _browser.Device.GetValueOrDefault(key)?.Contains("applied") == true);
    }

    /// <summary>A desk whose browser is this test's.</summary>
    private AnswerDesk Desk(FakeManualTreeSearchReadService? map = null) => new(services =>
    {
        services.AddSingleton<IManualTreeSearchReadService>(map ?? new());
        services.AddSingleton<IJSRuntime>(_browser);
    });

    /// <summary>Gives out the desk's answers until the condition holds, as a lost call's time limit runs out meanwhile.</summary>
    private static async Task EventuallyAsync(AnswerDesk desk, Func<bool> condition, string because = "")
    {
        for (DateTime until = DateTime.UtcNow + BunitContext.DefaultWaitTimeout; DateTime.UtcNow < until; await Task.Delay(20))
        {
            await desk.SettleAsync();
            if (await desk.Renderer.Dispatcher.InvokeAsync(condition)) return;
        }
        (await desk.Renderer.Dispatcher.InvokeAsync(condition)).Should().BeTrue(because);
    }
}
