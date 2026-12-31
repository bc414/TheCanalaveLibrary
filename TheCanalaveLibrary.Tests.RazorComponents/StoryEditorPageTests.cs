using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="StoryEditorPage"/>'s lifecycle handler (WU-StoryLifecycle, owner ruling; added by the
/// review fixes, 2026-09-30). <see cref="StoryLifecyclePanelTests"/> proves the panel asks for the
/// right TARGET; this proves the page then applies the RESULTING status the server returns — a
/// trusted author's submit asks for <c>PendingApproval</c> and lands published — re-rendering the
/// panel from it, choosing the notice from it, and showing the "Status when published" select only
/// while the result is unpublished. Also: a refusal shows the server's message and keeps the status;
/// a 403 renders the forbidden state. The transition itself is Integration-covered
/// (<c>StoryLifecycleTests</c>). The 2026-09-30 browser pass added two page regressions: the rejection
/// reason reaches the panel (it rendered the field's name), and a refused save leaves the Quill-owned
/// editor markup alone (it killed the circuit). Since WU-BlobCleanup (owner ruling): the cover is an
/// immediate commit outside the save, a 403 on it renders the forbidden state, and (its review fixes) a
/// cover call never overlaps a save or a status change, in either order. Since WU-AuthorStoryDelete (owner
/// ruling): the delete confirms against the SAVED title, clears the draft backup and leaves for the
/// author's Authored tab; a refusal stays in the dialog; Unpublish instead runs in
/// place; the delete is a fourth write that never overlaps the others (the dialog itself:
/// <see cref="StoryDeleteDialogTests"/>); and (its review fixes) a taken-down story opens delete-only.
/// The page also passes a chapter change made in one chapter panel to the others: each holds its own
/// list, and after a delete or a move the arcs panel kept the old numbers and arc ranges, and after an
/// import both panels kept the list from before it, until a reload.
/// <para>
/// Setup: the chapter-import panel (with a service of its own) is a bUnit stub. The chapter manager,
/// the arcs panel, <see cref="StoryPropertiesForm"/> and <see cref="DraftAutosave"/> render for real —
/// the page captures each with <c>@ref</c>, which a stub instance can't satisfy — the two chapter panels
/// over <see cref="ScriptedProxy"/> chapter and arc services sharing the test's lists, the form over loose JS
/// interop (Quill, device-store.js).
/// </para>
/// Tier: RazorComponents (bUnit).
/// </summary>
public class StoryEditorPageTests : BunitContext
{
    private const int StoryId = 7;

    private readonly FakeStoryReadService _reads = new();
    private readonly ScriptedStoryWriteService _writes = new();
    private readonly FakeUserSettingsService _settings = new();

    public StoryEditorPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddSingleton<IUserSettingsService>(_settings);
        Services.AddSingleton<IStoryReadService>(_reads);
        Services.AddSingleton<IStoryWriteService>(_writes);
        EmptyExternalVerificationWriteService verification = new();
        Services.AddSingleton<IExternalVerificationReadService>(verification);
        Services.AddSingleton<IExternalVerificationWriteService>(verification);
        Services.AddSingleton<ITagReadService>(new FakeTagReadService());
        Services.AddSingleton<IFanonReadService>(new UnusedFanonReadService());
        Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService("/sprites/themes"));
        Services.AddScoped<DeviceStore>();
        Services.AddSingleton<IToastService>(new ToastService());

        // The two chapter panels answer from the test's lists; a chapter delete or move makes
        // _afterChapterWrite the stored state, as its transaction would.
        IChapterWriteService chapters = ScriptedProxy.Create<IChapterWriteService>(out ScriptedProxy chapterScript);
        chapterScript
            .On(nameof(IChapterReadService.GetChapterListAsync), _ => ReadChapters())
            .On(nameof(IChapterWriteService.DeleteChapterAsync),
                _ => _chapterDeleteFailure is null ? ApplyChapterWrite() : Task.FromException(_chapterDeleteFailure))
            .On(nameof(IChapterWriteService.MoveChapterAsync),
                args =>
                {
                    _chapterMove = args;
                    return _chapterMoveFailure is null ? ApplyChapterWrite() : Task.FromException(_chapterMoveFailure);
                });
        Services.AddSingleton(chapters);
        Services.AddSingleton<IChapterReadService>(chapters);
        IStoryArcWriteService arcs = ScriptedProxy.Create<IStoryArcWriteService>(out ScriptedProxy arcScript);
        arcScript
            .On(nameof(IStoryArcReadService.GetArcsForStoryAsync),
                _ => _arcListFailure is null ? Task.FromResult(_arcs) : Task.FromException<IReadOnlyList<StoryArcDto>>(_arcListFailure))
            .On(nameof(IStoryArcWriteService.CreateArcAsync), args => AnswerArc(((CreateStoryArcDto)args[0]!).ChapterIds))
            .On(nameof(IStoryArcWriteService.UpdateArcAsync), args => AnswerArc(((UpdateStoryArcDto)args[0]!).ChapterIds))
            .On(nameof(IStoryArcWriteService.DeleteArcAsync), _ => _arcRefusal is null ? Task.CompletedTask : Task.FromException(_arcRefusal));
        Services.AddSingleton(arcs);
        ComponentFactories.AddStub<StoryChapterImport>();
    }

    private IReadOnlyList<ChapterListEntryDto> _chapters = [];
    private IReadOnlyList<StoryArcDto> _arcs = [];
    private (IReadOnlyList<ChapterListEntryDto> Chapters, IReadOnlyList<StoryArcDto> Arcs) _afterChapterWrite;
    private Exception? _chapterDeleteFailure;
    private object?[]? _chapterMove;
    private Exception? _chapterMoveFailure;
    private Exception? _chapterListFailure;
    private int _chapterReadsBeforeFailure; // how many reads of the chapter list still succeed once it fails
    private TaskCompletionSource? _chapterListGate; // when set, a read of the chapter list waits on it
    private Exception? _arcListFailure;
    private Exception? _arcRefusal;
    private TaskCompletionSource? _arcGate; // when set, an arc's save waits on it
    private IReadOnlyList<int>? _arcSavedFrom; // the chapters the last arc save said it was picked from

    private async Task<IReadOnlyList<ChapterListEntryDto>> ReadChapters()
    {
        if (_chapterListGate is not null) await _chapterListGate.Task;
        return _chapterListFailure is null || _chapterReadsBeforeFailure-- > 0 ? _chapters : throw _chapterListFailure;
    }

    private async Task<int> AnswerArc(IReadOnlyList<int> chapterIds)
    {
        _arcSavedFrom = chapterIds;
        if (_arcGate is not null) await _arcGate.Task;
        return _arcRefusal is null ? 9 : throw _arcRefusal;
    }

    private Task ApplyChapterWrite()
    {
        (_chapters, _arcs) = _afterChapterWrite;
        return Task.CompletedTask;
    }

    private IRenderedComponent<StoryEditorPage> RenderEditor(
        StoryStatusEnum status, StoryStatusEnum postApproval = StoryStatusEnum.Completed,
        string? rejectionReason = null, string? longDescription = null, string? cover = null,
        bool isTakenDown = false, Action<StoryEditDTO>? with = null)
    {
        _reads.EditDto = new StoryEditDTO
        {
            StoryId = StoryId,
            Title = "Lifecycle Story",
            ShortDescription = "A short description",
            Rating = Rating.E,
            StoryStatusId = status,
            PostApprovalStatus = postApproval,
            RejectionReason = rejectionReason,
            LongDescription = longDescription,
            CoverArtRelativeUrl = cover,
            IsTakenDown = isTakenDown,
        };
        with?.Invoke(_reads.EditDto);
        return Render<StoryEditorPage>(p => p.Add(c => c.StoryId, StoryId));
    }

    private static Task ClickAsync(IRenderedComponent<StoryEditorPage> cut, string label) =>
        cut.FindAll("button").Single(b => b.TextContent.Trim() == label).ClickAsync(new());

    private static string ShownStatus(IRenderedComponent<StoryEditorPage> cut) =>
        cut.Find("[data-testid=lifecycle-status]").TextContent;

    [Fact]
    public async Task TrustedSubmit_AppliesTheResultingPublishedStatus_NotTheTarget()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft);
        cut.FindAll("#story-post-approval-status").Should().NotBeEmpty("a draft chooses its status-when-published");
        _writes.Result = StoryStatusEnum.Completed; // the trust waiver routes submit to PostApprovalStatus

        await ClickAsync(cut, "Submit for publication");

        _writes.Requested.Should().Equal([StoryStatusEnum.PendingApproval], "the panel asks for a submit");
        ShownStatus(cut).Should().Be(StoryDisplayFormat.StatusLabel(StoryStatusEnum.Completed),
            "the page shows where the story LANDED — showing the target would read 'Pending Approval'");
        cut.Markup.Should().Contain("Published.");
        cut.Markup.Should().NotContain("Submitted for review.");
        cut.FindAll("#story-post-approval-status").Should().BeEmpty(
            "a published story changes status through the panel, so the form's select goes away");
        cut.FindAll("button").Should().Contain(b => b.TextContent.Trim() == "Unpublish",
            "the panel re-renders with the published-story actions");
    }

    [Fact]
    public async Task UntrustedSubmit_ShowsPending_AndSubmittedForReview()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft);
        _writes.Result = StoryStatusEnum.PendingApproval;

        await ClickAsync(cut, "Submit for publication");

        ShownStatus(cut).Should().Be(StoryDisplayFormat.StatusLabel(StoryStatusEnum.PendingApproval));
        cut.Markup.Should().Contain("Submitted for review.");
        cut.FindAll("#story-post-approval-status").Should().NotBeEmpty("a queued story is still unpublished");
        cut.FindAll("button").Should().Contain(b => b.TextContent.Trim() == "Withdraw");
    }

    [Fact]
    public async Task Unpublish_AfterConfirming_ShowsDraft_AndBringsBackTheStatusWhenPublishedSelect()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        cut.FindAll("#story-post-approval-status").Should().BeEmpty();
        _writes.Result = StoryStatusEnum.Draft;

        await ClickAsync(cut, "Unpublish");
        await cut.Find("[role=dialog]").QuerySelectorAll("button")
            .Single(b => b.TextContent.Trim() == "Unpublish").ClickAsync(new());

        _writes.Requested.Should().Equal([StoryStatusEnum.Draft]);
        ShownStatus(cut).Should().Be(StoryDisplayFormat.StatusLabel(StoryStatusEnum.Draft));
        cut.Markup.Should().Contain("Unpublished — the story is a draft again.");
        cut.FindAll("#story-post-approval-status").Should().NotBeEmpty();
    }

    [Fact]
    public async Task RefusedTransition_ShowsTheServerMessage_AndKeepsTheStatus()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.PendingApproval);
        _writes.Failure = new StoryValidationException(["This story's status just changed — reload the page and try again."]);

        await ClickAsync(cut, "Withdraw");

        cut.Markup.Should().Contain("This story's status just changed");
        ShownStatus(cut).Should().Be(StoryDisplayFormat.StatusLabel(StoryStatusEnum.PendingApproval));
        cut.Markup.Should().NotContain("Moved back to draft.");
    }

    /// <summary>A move names the status its button was drawn with, so the server refuses each press from before the story was
    /// published, and the next one there is asks first.</summary>
    [Fact]
    public async Task AWithdrawal_OfAStoryPublishedSince_SaysSo_AndShowsItAsPublished_ToALatePressToo()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.PendingApproval);
        Func<Task> withdraw = cut.FindButton("Withdraw").AsDrawn();
        _reads.EditDto!.StoryStatusId = StoryStatusEnum.InProgress;
        _writes.Failure = new StoryValidationException(["Published since."]);

        await withdraw();
        await withdraw(); // made before the browser had the new status

        cut.Markup.Should().Contain("Published since.").And.NotContain("Moved back to draft.");
        ShownStatus(cut).Should().Be(StoryDisplayFormat.StatusLabel(StoryStatusEnum.InProgress));
        await ClickAsync(cut, "Unpublish");
        cut.Find("[role=dialog]").TextContent.Should().Contain("Unpublish this story?");
        _writes.StatusesShown.Should().Equal(StoryStatusEnum.PendingApproval, StoryStatusEnum.PendingApproval);
    }

    /// <summary>A move names the reason shown beside its button, so the server refuses one over a reason not yet read.</summary>
    [Fact]
    public async Task AWithdrawal_OfAStoryRejectedSince_ShowsTheReason_ForTheNextPressToName()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.PendingApproval);
        Func<Task> withdraw = cut.FindButton("Withdraw").AsDrawn();
        _reads.EditDto!.StoryStatusId = StoryStatusEnum.Rejected;
        _reads.EditDto.RejectionReason = "Needs a summary.";
        _writes.Failure = new StoryValidationException(["Reviewed since."]);

        await withdraw();

        cut.Markup.Should().Contain("Reviewed since.");
        cut.Find("[data-testid=lifecycle-rejection-reason]").TextContent.Should().Contain("Needs a summary.");
        await withdraw(); // made before the browser had the reason
        Func<Task> revise = cut.FindButton("Return to draft to revise").AsDrawn();
        _reads.EditDto.RejectionReason = "Still needs one."; // returned, submitted and rejected again in another tab
        await revise();
        await revise();
        _writes.Failure = null;
        _writes.Result = StoryStatusEnum.Draft;
        await ClickAsync(cut, "Return to draft to revise");
        _writes.ReasonsShown.Should().Equal(null, null, "Needs a summary.", "Needs a summary.", "Still needs one.");
        ShownStatus(cut).Should().Be(StoryDisplayFormat.StatusLabel(StoryStatusEnum.Draft));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task RefusedTransition_AfterTheStoryMovedOnElsewhere_ShowsItAsItIsNow_AndKeepsTheForm(
        bool takenDown, bool reloadFails)
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft);
        cut.FindComponent<StoryPropertiesForm>().Instance.ViewModel.Title = "Unsaved title";
        _writes.Failure = new StoryValidationException(["Refused by the server."]);
        _reads.EditDto = new StoryEditDTO
        {
            StoryId = StoryId, Title = "Lifecycle Story", StoryStatusId = StoryStatusEnum.InProgress,
            PostApprovalStatus = StoryStatusEnum.InProgress, IsTakenDown = takenDown,
        };
        if (reloadFails) _reads.EditFailure = new SessionExpiredException();

        await ClickAsync(cut, "Submit for publication");

        cut.Markup.Should().Contain("Refused by the server.");
        cut.SignInLinks().Should().Be(reloadFails ? 1 : 0, "a failed reload is added after the refusal");
        cut.FindAll("[data-testid=lifecycle-status]").Select(s => s.TextContent).Should().Equal(
            takenDown ? [] : [StoryDisplayFormat.StatusLabel(reloadFails ? StoryStatusEnum.Draft : StoryStatusEnum.InProgress)],
            "a taken-down story's status cannot change");
        cut.FindComponent<StoryPropertiesForm>().Instance.ViewModel.Title.Should().Be("Unsaved title");
    }

    [Fact]
    public async Task AStatusThatCouldNotBeReadAgain_IsSaidToBeOutOfDate_UntilAnAcceptedMoveHasItRead()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft);
        _writes.Failure = new StoryValidationException(["Refused by the server."]);
        _reads.EditFailure = new InvalidOperationException("A fault.");
        await ClickAsync(cut, "Submit for publication");
        cut.Markup.Should().Contain("Refused by the server.").And.Contain("The status shown here is out of date.");

        _writes.Failure = new SessionExpiredException(); // reads nothing again
        await ClickAsync(cut, "Submit for publication");
        cut.Markup.Should().NotContain("Refused by the server.").And.Contain("The status shown here is out of date.");

        _writes.Failure = null;
        _writes.Result = StoryStatusEnum.PendingApproval;
        _reads.EditFailure = null;
        _reads.EditDto!.StoryStatusId = StoryStatusEnum.PendingApproval;
        await ClickAsync(cut, "Submit for publication");
        cut.Markup.Should().Contain("Submitted for review.").And.NotContain("out of date");
    }

    // The panels would go on listing the chapter another tab took back or deleted, beside a refusal that says none is published.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASubmitRefusedForWantOfAPublishedChapter_BothPanelsReadTheChaptersAgain_AndAnUnsavedArcGoesOnlyIfRenumbered(
        bool deleted)
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two") with { IsPublished = false }];
        _arcs = [new StoryArcDto(5, "Book", 1, 2)];
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft);
        cut.FindComponent<StoryArcManagerPanel>().FindAll("input[type=number]")[0].Input("2");
        if (deleted) (_chapters, _arcs) = ([Chapter(12, 1, "Two") with { IsPublished = false }], [new StoryArcDto(5, "Book", 1, 1)]);
        else _chapters = [.. _chapters.Select(c => c with { IsPublished = false })];
        _writes.Failure = new StoryValidationException([StoryLifecycle.PublishedChapterRequiredMessage]);

        await ClickAsync(cut, "Submit for publication");

        cut.Markup.Should().Contain(StoryLifecycle.PublishedChapterRequiredMessage);
        ManagerRows(cut).Should().HaveCount(_chapters.Count).And.OnlyContain(r => r.TextContent.Contains("Draft"));
        PreviewRows(cut).Should().Equal(_chapters.Select(c => $"{c.ChapterNumber}. {c.Title}"));
        ArcRange(cut).Should().Equal(deleted ? ["1", "1"] : ["2", "2"]);
    }

    // The press changed the story's status alone, so readers, or the moderator, got what the author had just replaced.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Submit_SavesWhatTheFormHolds_AndSubmitsNothingWhereThatIsRefused(bool saveRefused, bool submitRefused)
    {
        JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult("<p>Typed.</p>");
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft);
        await cut.Find("#story-title").ChangeAsync(new() { Value = "Typed" });
        StoryPropertiesViewModel form = cut.FindComponent<StoryPropertiesForm>().Instance.ViewModel;
        form.ExternalLinks.Add(new() { ExternalPlatformId = 1, Url = "https://archiveofourown.org/works/1" });
        _reads.EditDto!.ExternalLinks = [new() { StoryExternalLinkId = 71, ExternalPlatformId = 1, Url = "https://archiveofourown.org/works/1" }];
        if (saveRefused) _writes.SaveFailure = new StoryValidationException(["Refused."]);
        else _reads.EditDto.Title = "Typed"; // as the save stores it
        if (submitRefused) _writes.Failure = new StoryValidationException(["Refused."]);
        _writes.Result = StoryStatusEnum.Completed;

        await ClickAsync(cut, "Submit for publication");

        (_writes.SavedByTransition?.Title, _writes.SavedByTransition?.LongDescription).Should().Be(saveRefused ? (null, null) : ("Typed", "<p>Typed.</p>"));
        _writes.Requested.Should().HaveCount(saveRefused ? 0 : 1);
        ShownStatus(cut).Should().Be(StoryDisplayFormat.StatusLabel(saveRefused || submitRefused ? StoryStatusEnum.Draft : StoryStatusEnum.Completed));
        cut.Find("[role='alert']").TextContent.Should().Contain(
            saveRefused ? "The story was not submitted, because your changes could not be saved."
            : submitRefused ? "Your changes were saved, but the story was not submitted."
            : "Published.");
        // The page stays open, on what is stored by now.
        form.Title.Should().Be("Typed");
        cut.FindComponent<StoryDeleteDialog>().Instance.StoryTitle.Should().Be(saveRefused ? "Lifecycle Story" : "Typed");
        form.ExternalLinks.Should().ContainSingle().Which.StoryExternalLinkId.Should().Be(saveRefused ? 0 : 71);
    }

    [Fact]
    public async Task Submit_WithNothingLeftToSave_ReadsANewLinksIdAgain_WhereThatReadFailed()
    {
        IRenderedComponent<StoryEditorPage> cut = OpenADraftWithTagsAndALink();
        StoryPropertiesViewModel form = cut.FindComponent<StoryPropertiesForm>().Instance.ViewModel;
        form.ExternalLinks.Add(new() { ExternalPlatformId = 1, Url = "https://a.test/new" });
        _writes.Failure = new StoryValidationException(["Refused."]);
        _reads.EditFailure = new InvalidOperationException("A fault.");
        await ClickAsync(cut, "Submit for publication");
        form.ExternalLinks[1].StoryExternalLinkId.Should().Be(0);

        _reads.EditFailure = null;
        _reads.EditDto!.ExternalLinks = [form.ExternalLinks[0], new() { StoryExternalLinkId = 71, ExternalPlatformId = 1, Url = "https://a.test/new" }];
        await ClickAsync(cut, "Submit for publication");

        _writes.Calls.Should().Equal(["Update"]);
        form.ExternalLinks[1].StoryExternalLinkId.Should().Be(71);
    }

    // ── The form's own save, which leaves the page open (what it says: SavedNoticeTests) ─────────────

    // The page was loaded anew after a save, which showed what else had become of the story since it was opened.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ASave_ShowsTheStoryAsItIsStoredByThen(bool takenDown, bool readFails)
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.PendingApproval);
        StoryPropertiesViewModel form = Form(cut);
        form.ExternalLinks =
        [
            new() { StoryExternalLinkId = 70, ExternalPlatformId = 1, Url = "https://a.test/asked", VerificationRequested = true },
            new() { ExternalPlatformId = 1, Url = "https://a.test/new" },
        ];
        (_reads.EditDto!.Title, _reads.EditDto.StoryStatusId, _reads.EditDto.IsTakenDown) = ("As stored", StoryStatusEnum.Completed, takenDown);
        _reads.EditDto.ExternalLinks =
        [
            new()
            {
                StoryExternalLinkId = 70, ExternalPlatformId = 1, Url = "https://a.test/asked",
                VerificationStatus = VerificationStatusEnum.Rejected, RejectionReason = "Not yours.",
            },
            new() { StoryExternalLinkId = 71, ExternalPlatformId = 1, Url = "https://a.test/new" },
        ];
        if (readFails) _reads.EditFailure = new InvalidOperationException("A fault.");

        await cut.Find("form").SubmitAsync();

        _writes.Calls.Should().Equal(["Update"]);
        cut.FindAll("[data-testid=lifecycle-status]").Select(s => s.TextContent).Should().Equal(
            takenDown ? [] : [StoryDisplayFormat.StatusLabel(readFails ? StoryStatusEnum.PendingApproval : StoryStatusEnum.Completed)]);
        cut.Find("[data-saved] [role=alert]").TextContent.Trim().Should().Be(takenDown ? SavedNotice.SavedUnseen("the story") : SavedNotice.Saved);
        cut.FindAll("[data-saved] a").Should().HaveCount(takenDown ? 0 : 1, "a story taken down has no page");
        form.ExternalLinks[1].StoryExternalLinkId.Should().Be(readFails ? 0 : 71, "its review is asked for by it");
        cut.Markup.Contains("Not confirmed — Not yours.").Should().Be(!readFails, "a moderator has answered since");
        cut.FindComponent<StoryDeleteDialog>().Instance.StoryTitle.Should().Be(readFails ? "Lifecycle Story" : "As stored");
        if (readFails) cut.Markup.Should().Contain("The status shown here is out of date.").And.NotContain("Your action went through");
    }

    [Fact]
    public async Task ASaveOfAStoryDeletedSince_IsRefused_AndItsStatusIsOfferedNoMore()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft);
        _writes.SaveFailure = new KeyNotFoundException("Story 7 not found.");
        _reads.EditDto = null;

        await cut.Find("form").SubmitAsync();

        cut.FindComponent<StoryPropertiesForm>().Instance.ViewModel.ServerValidationErrors.Should().ContainSingle();
        cut.FindAll("[data-testid=lifecycle-status], [data-saved]").Should().BeEmpty();
        SubmitButton(cut).HasAttribute("disabled").Should().BeFalse("what is typed stays, to be copied");
    }

    // A submit saved the whole form, so one in an older tab, where nothing was typed, stored that tab's story over a newer
    // one and gave it the day's update date. The form orders the tags in its own way, which is no change.
    private IRenderedComponent<StoryEditorPage> OpenADraftWithTagsAndALink()
    {
        Services.AddSingleton<ITagReadService>(new FakeTagReadService
        {
            SearchResults =
            [
                new() { TagId = 1, TagName = "Pikachu", TagTypeId = TagTypeEnum.Character },
                new() { TagId = 2, TagName = "Eevee", TagTypeId = TagTypeEnum.Character },
                new() { TagId = 3, TagName = "Drama", TagTypeId = TagTypeEnum.Genre },
                new() { TagId = 4, TagName = "Sinnoh", TagTypeId = TagTypeEnum.Setting },
            ],
        });
        JSInterop.Setup<string>("canalaveEditor.getLoadedHtml", _ => true).SetResult("<p>Loaded.</p>");
        JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult("<p>Loaded.</p>");
        _writes.Result = StoryStatusEnum.Completed;
        return RenderEditor(StoryStatusEnum.Draft, with: dto =>
        {
            dto.StoryTags = [new StoryTagDTO { TagId = 3, TagTypeEnum = TagTypeEnum.Genre }, new StoryTagDTO { TagId = 4, TagTypeEnum = TagTypeEnum.Setting }];
            dto.StoryCharacters = [new() { CharacterTagId = 1 }, new() { CharacterTagId = 2 }];
            dto.ExternalLinks = [new() { StoryExternalLinkId = 12, Url = "https://a.test/one" }];
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Submit_SavesNothing_WhereNothingWasChanged(bool refused)
    {
        IRenderedComponent<StoryEditorPage> cut = OpenADraftWithTagsAndALink();
        if (refused) _writes.Failure = new StoryValidationException(["Refused."]);

        await ClickAsync(cut, "Submit for publication");

        _writes.Calls.Should().BeEmpty();
        _writes.Requested.Should().Equal([StoryStatusEnum.PendingApproval]);
        cut.Find("[role='alert']").TextContent.Should().Contain(refused ? "The story was not submitted." : "Published.");
    }

    public static TheoryData<string, Action<IRenderedComponent<StoryEditorPage>>> Changes => new()
    {
        { "title", cut => cut.Find("#story-title").Change("Typed") },
        { "short description", cut => cut.Find("#story-short-description").Change("Typed") },
        { "rating", cut => cut.Find("#story-rating").Change("T") },
        { "status when published", cut => cut.Find("#story-post-approval-status").Change("InProgress") },
        { "a tag taken off", cut => cut.FindComponents<TagSelector>().Single(s => s.Instance.TagType == TagTypeEnum.Genre).Find("button").Click() },
        { "a tag's note", cut => cut.InvokeAsync(() => cut.FindComponents<FlatTagOverlayEntry>()[0].Instance.OnOverlayChanged.InvokeAsync((null, "Typed"))) },
        { "a character's priority", cut => cut.InvokeAsync(() => cut.FindComponents<CharacterEntry>()[0].Instance.OnChanged.InvokeAsync(
            new StoryCharacterDto { CharacterTagId = 1, Priority = TagPriority.Supporting })) },
        { "a pairing", cut => cut.InvokeAsync(() => cut.FindComponent<PairingBuilder>().Instance.OnPairingsChanged.InvokeAsync(
            [new StoryCharacterPairingDto { MemberIndexes = [0, 1] }])) },
        { "a link", cut => cut.Find("input[placeholder='https://…']").Change("https://a.test/other") },
        { "a date", cut => cut.Find("#story-original-published-date").Change("2020-01-01") },
        { "another date", cut => cut.Find("#story-original-last-updated-date").Change("2020-01-01") },
        { LongDescription, _ => { } },
    };

    private const string LongDescription = "long description"; // typed in the browser

    [Theory]
    [MemberData(nameof(Changes), DisableDiscoveryEnumeration = true)]
    public async Task Submit_SavesTheForm_WhereAnyOfItWasChanged_AndNotAgainOnceItIsSaved(string changed, Action<IRenderedComponent<StoryEditorPage>> change)
    {
        IRenderedComponent<StoryEditorPage> cut = OpenADraftWithTagsAndALink();
        change(cut);
        if (changed == LongDescription) JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult("<p>Typed.</p>");

        _writes.Failure = new StoryValidationException(["Refused."]);
        await ClickAsync(cut, "Submit for publication");
        _writes.Calls.Should().Equal(["Update"], "the {0} was changed", changed);
        await ClickAsync(cut, "Submit for publication");

        _writes.Calls.Should().Equal(["Update"], "nothing was changed since, and another tab may have saved since");
        _writes.Requested.Should().HaveCount(2);
    }

    [Fact]
    public async Task Submit_SavesTheForm_WhereOnlyTheOrderOfItsTagsWasChanged()
    {
        OpenADraftWithTagsAndALink();
        ((FakeTagReadService)Services.GetRequiredService<ITagReadService>()).SearchResults.Add(new() { TagId = 5, TagName = "Kanto", TagTypeId = TagTypeEnum.Setting });
        _reads.EditDto!.StoryTags = [.. new[] { 5, 4 }.Select(id => new StoryTagDTO { TagId = id, TagTypeEnum = TagTypeEnum.Setting })];
        IRenderedComponent<StoryEditorPage> cut = OpenAgain();
        TagSelector settings = cut.FindComponents<TagSelector>().Single(s => s.Instance.TagType == TagTypeEnum.Setting).Instance;

        await cut.InvokeAsync(() => settings.OnSelectionChanged.InvokeAsync([.. settings.SelectedTags.Reverse()]));
        await ClickAsync(cut, "Submit for publication");

        _writes.Calls.Should().Equal(["Update"], "the story keeps its tags in the order the author put them");
    }

    [Fact]
    public async Task Submit_SavesTheForm_WhereOnlyTheOrderOfItsLinksWasChanged()
    {
        OpenADraftWithTagsAndALink();
        _reads.EditDto!.ExternalLinks =
            [new() { ExternalPlatformId = 7, Url = "https://a.test/one" }, new() { ExternalPlatformId = 7, Url = "https://a.test/two" }];
        IRenderedComponent<StoryEditorPage> cut = OpenAgain();

        cut.FindAll("input[placeholder='https://…']")[0].Change("https://a.test/two");
        cut.FindAll("input[placeholder='https://…']")[1].Change("https://a.test/one");
        await ClickAsync(cut, "Submit for publication");

        _writes.Calls.Should().Equal(["Update"], "the story keeps its links in the order the author put them");
    }

    // The row goes because another tab saved the story without that link: the last thing to follow is this tab's older text.
    [Fact]
    public async Task Submit_AfterALinkAnotherTabRemovedWasTakenOff_SavesNothing()
    {
        IExternalVerificationWriteService verification =
            ScriptedProxy.Create<IExternalVerificationWriteService>(out ScriptedProxy script);
        script
            .On(nameof(IExternalVerificationReadService.GetMyExternalAccountsAsync),
                _ => Task.FromResult<IReadOnlyList<ExternalAccountDto>>([]))
            .On(nameof(IExternalVerificationWriteService.RequestLinkVerificationAsync),
                _ => Task.FromException(new KeyNotFoundException()));
        Services.AddSingleton<IExternalVerificationReadService>(verification);
        Services.AddSingleton(verification);
        IRenderedComponent<StoryEditorPage> cut = OpenADraftWithTagsAndALink();
        StoryPropertiesForm form = cut.FindComponent<StoryPropertiesForm>().Instance;
        await cut.InvokeAsync(() => form.OnRequestLinkVerification.InvokeAsync((12, null)));
        form.ViewModel.ExternalLinks.Should().BeEmpty();
        await cut.BackUpDraftAsync();
        JSInterop.Invocations["canalaveDeviceStore.save"].Should().BeEmpty("a later visit would offer that text as a draft");

        await ClickAsync(cut, "Submit for publication");

        _writes.Calls.Should().BeEmpty();
        _writes.Requested.Should().ContainSingle();
        cut.Find("#story-title").Change("Typed");
        await cut.BackUpDraftAsync();
        JSInterop.Invocations["canalaveDeviceStore.save"].Should().ContainSingle();
    }

    // ── The draft backup (that it holds every field of the form: RestoredDraftTests) ─────────────

    private static Task<IReadOnlyList<string>> RestoreAsync(IRenderedComponent<StoryEditorPage> cut, Dictionary<string, string?> draft) =>
        cut.InvokeAsync(() => cut.FindComponent<DraftAutosave>().Instance.OnRestore(draft));

    private IRenderedComponent<StoryEditorPage> OpenAgain() => Render<StoryEditorPage>(p => p.Add(c => c.StoryId, StoryId));

    private static StoryPropertiesViewModel Form(IRenderedComponent<StoryEditorPage> cut) => cut.FindComponent<StoryPropertiesForm>().Instance.ViewModel;

    [Fact]
    public async Task ADraftOfAStoryChangedThroughout_ComesBack_AndIsShown()
    {
        IRenderedComponent<StoryEditorPage> left = OpenADraftWithTagsAndALink();
        foreach (object[] change in Changes) ((Action<IRenderedComponent<StoryEditorPage>>)change[1])(left);
        Dictionary<string, string?> draft = await left.DraftAsync();
        IRenderedComponent<StoryEditorPage> opened = OpenAgain();
        (await opened.DraftAsync()).Should().NotBeEquivalentTo(draft);

        (await RestoreAsync(opened, draft)).Should().BeEmpty();

        (await opened.DraftAsync()).Should().BeEquivalentTo(draft);
        shown(opened).Should().Equal(shown(left)).And.NotContain("Drama", "its tag had been taken off");

        static IEnumerable<string> shown(IRenderedComponent<StoryEditorPage> cut) => cut.FindComponents<TagChip>().Select(c => c.Instance.Tag.TagName);
    }

    // The pairing names its members by their places, which move up when a character before them does not come back.
    [Fact]
    public async Task ADraftsTag_DeletedOrOfAnotherTypeSince_IsLeftOut_AndNamed_AndTheRestComesBack()
    {
        IRenderedComponent<StoryEditorPage> left = OpenADraftWithTagsAndALink();
        List<TagChipDto> tags = ((FakeTagReadService)Services.GetRequiredService<ITagReadService>()).SearchResults;
        TagSelector characters = left.FindComponents<TagSelector>().Single(s => s.Instance.TagType == TagTypeEnum.Character).Instance;
        await left.InvokeAsync(() => characters.OnSelectionChanged.InvokeAsync([.. characters.SelectedTags, tags.Single(t => t.TagName == "Eevee").Copy()]));
        await left.InvokeAsync(() => left.FindComponents<CharacterEntry>()[0].Instance.OnChanged.InvokeAsync(
            new StoryCharacterDto { CharacterTagId = 1, IsOc = true, CustomName = "Sparky" }));
        await left.InvokeAsync(() => left.FindComponent<PairingBuilder>().Instance.OnPairingsChanged.InvokeAsync(
            [new StoryCharacterPairingDto { MemberIndexes = [0, 1] }, new StoryCharacterPairingDto { MemberIndexes = [1, 2] }]));
        Dictionary<string, string?> draft = await left.DraftAsync();
        tags.RemoveAll(t => t.TagName == "Pikachu");
        tags.Single(t => t.TagName == "Drama").TagTypeId = TagTypeEnum.Setting;
        (_reads.EditDto!.StoryTags, _reads.EditDto.StoryCharacters) = ([], []);
        IRenderedComponent<StoryEditorPage> opened = OpenAgain();

        (await RestoreAsync(opened, draft)).Should().SatisfyRespectively(
            tagsGone => tagsGone.Should().EndWith(": Drama, Sparky (Pikachu)."),
            pairingsGone => pairingsGone.Should().EndWith(": Sparky ♥ Eevee."));

        StoryPropertiesViewModel form = Form(opened);
        form.SelectedFlatTags.Select(t => t.TagId).Should().Equal(4);
        form.SelectedCharacters.Select(c => c.CharacterTagId).Should().Equal(2, 2);
        form.SelectedPairings.Should().ContainSingle().Which.MemberIndexes.Should().Equal(0, 1);
        form.ExternalLinks.Should().ContainSingle().Which.StoryExternalLinkId.Should().Be(12, "its review can still be asked for");
    }

    [Fact]
    public async Task ADraftsLink_ThatTheFormHasLetGo_ComesBackWithItsReview()
    {
        IRenderedComponent<StoryEditorPage> cut = OpenADraftWithTagsAndALink();
        Dictionary<string, string?> draft = await cut.DraftAsync();
        Form(cut).ExternalLinks = [];

        await RestoreAsync(cut, draft);

        Form(cut).ExternalLinks.Should().ContainSingle().Which.StoryExternalLinkId.Should().Be(12);
    }

    // The save tells the author of a tag a moderator has given another type to pick it again, and the form then holds it twice.
    [Theory]
    [InlineData(TagTypeEnum.Setting)]
    [InlineData(TagTypeEnum.Character)]
    public async Task ADraftsTag_PickedAgainUnderItsNewType_ComesBackThereAlone(TagTypeEnum since)
    {
        IRenderedComponent<StoryEditorPage> left = OpenADraftWithTagsAndALink();
        TagChipDto drama = ((FakeTagReadService)Services.GetRequiredService<ITagReadService>()).SearchResults.Single(t => t.TagName == "Drama");
        TagSelector selector = left.FindComponents<TagSelector>().Single(s => s.Instance.TagType == since).Instance;
        drama.TagTypeId = since;
        await left.InvokeAsync(() => selector.OnSelectionChanged.InvokeAsync([.. selector.SelectedTags, drama]));
        Dictionary<string, string?> draft = await left.DraftAsync();
        IRenderedComponent<StoryEditorPage> opened = OpenAgain();

        (await RestoreAsync(opened, draft)).Should().ContainSingle().Which.Should().EndWith(": Drama.");

        Form(opened).SelectedFlatTags.Select(t => (t.TagId, t.TagTypeEnum)).Should().BeEquivalentTo(
            since == TagTypeEnum.Setting ? [(4, TagTypeEnum.Setting), (3, TagTypeEnum.Setting)] : new[] { (4, TagTypeEnum.Setting) });
        Form(opened).SelectedCharacters.Select(c => c.CharacterTagId).Should().Equal(since == TagTypeEnum.Setting ? [1, 2] : [1, 2, 3]);
    }

    // The form no longer shows that choice, so nobody would see it change.
    [Fact]
    public async Task ADraftFromBeforeTheStoryWasPublished_LeavesItsStatusWhenPublishedAsStored()
    {
        IRenderedComponent<StoryEditorPage> left = RenderEditor(StoryStatusEnum.Draft);
        left.Find("#story-post-approval-status").Change("Draft");
        Dictionary<string, string?> draft = await left.DraftAsync();
        _reads.EditDto!.StoryStatusId = StoryStatusEnum.Completed;
        IRenderedComponent<StoryEditorPage> opened = OpenAgain();

        await RestoreAsync(opened, draft);

        Form(opened).PostApprovalStatus.Should().Be(StoryStatusEnum.Completed);
    }

    [Fact]
    public async Task ADraftOfTheTextsAlone_LeavesTheChoicesAsTheyAre()
    {
        IRenderedComponent<StoryEditorPage> cut = OpenADraftWithTagsAndALink();

        (await RestoreAsync(cut, new() { ["Title"] = "Typed", ["ShortDescription"] = null, ["LongDescription"] = "" })).Should().BeEmpty();

        Form(cut).Title.Should().Be("Typed");
        Form(cut).SelectedFlatTags.Should().HaveCount(2);
        Form(cut).SelectedCharacters.Should().HaveCount(2);
    }

    // Both save the form, and a refused save leaves the page open, so the submit's message stayed over the save's.
    [Fact]
    public async Task ASaveRefusedAfterARefusedSubmit_TakesTheSubmitsMessageAway()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft);
        await cut.Find("#story-title").ChangeAsync(new() { Value = "Typed" });
        _writes.SaveFailure = new SessionExpiredException();
        await ClickAsync(cut, "Submit for publication");
        cut.Markup.Should().Contain("The story was not submitted");
        _writes.SaveFailure = new StoryValidationException(["Refused."]);

        await cut.Find("form").SubmitAsync();

        cut.Markup.Should().Contain("Refused.").And.NotContain("The story was not submitted");
        cut.SignInLinks().Should().Be(0);
    }

    // The form's own check, after which the page's handler of a save does not run.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASaveTheFormRefuses_TakesWhatALifecycleButtonLeftAway(bool moveRefused)
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.PendingApproval);
        _writes.Result = StoryStatusEnum.Draft;
        if (moveRefused) _writes.Failure = new SessionExpiredException();
        string left = moveRefused ? new SessionExpiredException().Message : "Moved back to draft.";
        await ClickAsync(cut, "Withdraw");
        cut.Markup.Should().Contain(left);
        await cut.Find("#story-title").ChangeAsync(new() { Value = "" });

        await cut.Find("form").SubmitAsync();

        cut.Markup.Should().Contain("Title is required").And.NotContain(left);
        cut.SignInLinks().Should().Be(0);
    }

    [Fact]
    public async Task ForbiddenTransition_RendersTheForbiddenState()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft);
        _writes.Failure = new UnauthorizedAccessException("You can only change the status of your own stories.");

        await ClickAsync(cut, "Submit for publication");

        cut.Markup.Should().Contain("You don't have permission to edit this story.");
    }

    // ── Browser-pass regressions (2026-09-30) ─────────────────────────────────────

    [Fact]
    public void RejectedStory_ShowsTheModeratorsReason_NotTheFieldName()
    {
        // The page passed RejectionReason="_rejectionReason" (no @): Razor reads an un-prefixed value
        // on a string parameter as a literal, so every rejected story showed
        // "Reason: _rejectionReason" on both render phases.
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(
            StoryStatusEnum.Rejected, rejectionReason: "Please add a content warning.");

        cut.Find("[data-testid=lifecycle-rejection-reason]").TextContent
            .Should().Contain("Please add a content warning.");
        cut.Markup.Should().NotContain("_rejectionReason");
    }

    [Fact]
    public async Task RefusedSave_ShowsTheServerMessage_AndLeavesTheQuillContentAlone()
    {
        // The browser pass's circuit crash: Save pulls the editor's HTML, writes it back into the view
        // model bound to EditorView.Html, and the server refuses. The re-render then changed the markup
        // Quill had already taken over — TypeError removeChild of null, circuit dead. EditorView now
        // freezes its rendered content at the first render, so the edited HTML must not reach it.
        JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult("<p>edited summary</p>");
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(
            StoryStatusEnum.Draft, longDescription: "<p>original summary</p>");
        _writes.SaveFailure = new StoryValidationException(["Your story must have at least one Setting tag selected."]);

        await cut.Find("form").SubmitAsync();

        cut.Markup.Should().Contain("Your story must have at least one Setting tag selected.");
        cut.Markup.Should().Contain("original summary");
        cut.Markup.Should().NotContain("edited summary",
            "a changed EditorContent is exactly the diff that crashes the renderer under real Quill");
    }

    [Fact]
    public async Task RefusedSave_AnExpiredSession_OffersSignIn_BesideTheForm()
    {
        // The editor's server error now renders through ErrorAlert (the WU-ErrorHandling2 follow-up,
        // WU-TrackerFixes): an expired WASM session offers Sign in in place, keeping the draft.
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft);
        _writes.SaveFailure = new SessionExpiredException();

        await cut.Find("form").SubmitAsync();

        cut.Markup.Should().Contain("session has expired");
        cut.SignInLinks().Should().Be(1);
    }

    [Fact]
    public void ALoadRefusedForAnExpiredSession_OffersSignIn_InPlaceOfTheEditor()
    {
        // On WASM the edit read's 401 escaped the load to the page boundary.
        _reads.EditFailure = new SessionExpiredException();

        IRenderedComponent<StoryEditorPage> cut = Render<StoryEditorPage>(p => p.Add(c => c.StoryId, StoryId));

        cut.Markup.Should().Contain("session has expired");
        cut.SignInLinks().Should().Be(1);
        cut.FindAll("form").Should().BeEmpty();
    }

    // ── Cover: an immediate commit, never part of the save (owner ruling, WU-BlobCleanup) ──────

    private static readonly byte[] CoverBytes = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4];
    private const string OldCover = "/uploads/stories/7/cover-11111111-1111-1111-1111-111111111111.png";

    private static void PickCover(IRenderedComponent<StoryEditorPage> cut) =>
        cut.FindComponent<InputFile>().UploadFiles(
            InputFileContent.CreateFromBinary(CoverBytes, "cover.png", contentType: "image/png"));

    [Fact]
    public void EditMode_PickingACover_UploadsAtOnce_AndShowsIt_WithNoSaveAndNoUpdate()
    {
        // The owner ruling's RazorComponents test: the editor renders the newly uploaded cover without a save.
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft);
        cut.FindAll("img[alt='Current cover']").Should().BeEmpty();

        PickCover(cut);

        cut.WaitForAssertion(() => cut.Find("img[alt='Current cover']").GetAttribute("src")
            .Should().Be(_writes.UploadedPath));
        _writes.Calls.Should().Equal([$"Upload:{StoryId}:image/png:{CoverBytes.Length}"],
            "the upload persists the cover itself; the page must not follow it with UpdateStoryAsync");
        cut.FindAll("button").Should().Contain(b => b.TextContent.Trim() == "Remove cover");
        cut.Find("#story-cover-art").GetAttribute("data-stores-at-once").Should().Be("", "a lost pick is not uploaded by itself later, and the picker emptied");
    }

    [Fact]
    public async Task EditMode_RemoveCover_CallsRemove_AndTheCoverDisappears()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft, cover: OldCover);
        cut.Find("img[alt='Current cover']").GetAttribute("src").Should().Be(OldCover);

        await ClickAsync(cut, "Remove cover");
        await ClickAsync(cut, "Remove");

        _writes.Calls.Should().Equal([$"Remove:{StoryId}"]);
        cut.FindAll("img[alt='Current cover']").Should().BeEmpty();
        cut.FindAll("button").Should().NotContain(b => b.TextContent.Trim() == "Remove cover");
    }

    [Fact]
    public void EditMode_ARefusedUpload_ShowsTheMessage_AndKeepsTheOldCover()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft, cover: OldCover);
        _writes.CoverFailure = new ImageUploadValidationException("Images must be JPEG, PNG or WebP files.");

        PickCover(cut);

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Images must be JPEG, PNG or WebP files."));
        cut.Find("img[alt='Current cover']").GetAttribute("src").Should().Be(OldCover);
        cut.Find("#story-cover-art").HasAttribute("disabled").Should().BeFalse(
            "the picker is usable again once the upload settled");
    }

    [Fact]
    public void EditMode_AForbiddenCoverUpload_RendersTheForbiddenState()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft, cover: OldCover);
        _writes.CoverFailure = new UnauthorizedAccessException("You can only change the cover of your own stories.");

        PickCover(cut);

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("You don't have permission to edit this story."));
    }

    // ── A cover call never overlaps a save or a status change (review fixes, 2026-10-13) ───────────

    private static IElement SubmitButton(IRenderedComponent<StoryEditorPage> cut) =>
        cut.Find("button[type=submit]");

    [Fact]
    public async Task EditMode_WhileACoverUploads_SaveAndStatusChanges_AreDisabled_AndASaveDoesNotStart()
    {
        // The pick-then-Save habit of the old flow: a save refused after the cover would take its refusal's place in the form.
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft);
        _writes.CoverGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // bUnit's UploadFiles blocks until the handler finishes, and the handler waits on the gate.
        Task pick = Task.Run(() => PickCover(cut));
        try
        {
            cut.WaitForAssertion(() => SubmitButton(cut).HasAttribute("disabled").Should().BeTrue());
            cut.FindAll("button").Single(b => b.TextContent.Trim() == "Submit for publication")
                .HasAttribute("disabled").Should().BeTrue("a status change is a second write too");

            await cut.Find("form").SubmitAsync(); // a click that beat the re-render
            await cut.InvokeAsync(() => cut.FindComponent<StoryLifecyclePanel>().Instance
                .OnTransition.InvokeAsync((StoryStatusEnum.PendingApproval, StoryStatusEnum.Draft, null)));
            _writes.Calls.Should().Equal([$"Upload:{StoryId}:image/png:{CoverBytes.Length}"],
                "no save starts while the cover call runs");
            _writes.Requested.Should().BeEmpty("no status change starts while the cover call runs");
        }
        finally
        {
            _writes.CoverGate.TrySetResult();
        }
        await pick;

        cut.WaitForAssertion(() => cut.Find("img[alt='Current cover']").GetAttribute("src")
            .Should().Be(_writes.UploadedPath));
        SubmitButton(cut).HasAttribute("disabled").Should().BeFalse("the save is usable again once the cover settled");
    }

    [Fact]
    public async Task EditMode_WhileASaveRuns_CoverAndStatusControlsAreDisabled_AndNeitherWriteStarts()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft, cover: OldCover);
        _writes.SaveGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task save = cut.Find("form").SubmitAsync();

        cut.WaitForAssertion(() => cut.Find("#story-cover-art").HasAttribute("disabled").Should().BeTrue());
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Remove cover")
            .HasAttribute("disabled").Should().BeTrue();
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Submit for publication")
            .HasAttribute("disabled").Should().BeTrue();

        PickCover(cut); // events that beat the re-render
        await cut.InvokeAsync(() => cut.FindComponent<StoryPropertiesForm>().Instance.OnRemoveCover.InvokeAsync());
        await cut.InvokeAsync(() => cut.FindComponent<StoryLifecyclePanel>().Instance
            .OnTransition.InvokeAsync((StoryStatusEnum.PendingApproval, StoryStatusEnum.Draft, null)));
        _writes.Calls.Should().Equal(["Update"], "no cover call starts under a save");
        _writes.Requested.Should().BeEmpty("no status change starts under a save");

        _writes.SaveGate.SetResult();
        await save;
    }

    [Fact]
    public async Task EditMode_WhileAStatusChangeRuns_CoverControlsAndSaveAreDisabled_AndNeitherWriteStarts()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft, cover: OldCover);
        await cut.Find("#story-title").ChangeAsync(new() { Value = "Typed" });
        _writes.Result = StoryStatusEnum.PendingApproval;
        _writes.TransitionGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task transition = ClickAsync(cut, "Submit for publication");

        cut.WaitForAssertion(() => cut.Find("#story-cover-art").HasAttribute("disabled").Should().BeTrue());
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Remove cover")
            .HasAttribute("disabled").Should().BeTrue();
        SubmitButton(cut).HasAttribute("disabled").Should().BeTrue();

        PickCover(cut);
        await cut.InvokeAsync(() => cut.FindComponent<StoryPropertiesForm>().Instance.OnRemoveCover.InvokeAsync());
        await cut.Find("form").SubmitAsync();
        _writes.Calls.Should().Equal(["Update"], "no cover call and no save starts under a submit but its own");

        _writes.TransitionGate.SetResult();
        await transition;
        cut.WaitForAssertion(() => cut.Find("#story-cover-art").HasAttribute("disabled").Should().BeFalse());
        SubmitButton(cut).HasAttribute("disabled").Should().BeFalse();
    }

    [Theory]
    [InlineData(true, false, Rating.M)]
    [InlineData(true, true, Rating.E)] // the settings cannot be read, as once the session has expired
    [InlineData(false, false, Rating.E)] // an edit keeps the story's own
    public void ANewStory_StartsAtTheAuthorsDefaultRating(bool isNew, bool settingsFail, Rating opensAt)
    {
        _settings.DefaultStoryRating = Rating.M;
        if (settingsFail) _settings.GetMySettingsException = new SessionExpiredException();

        IRenderedComponent<StoryEditorPage> cut = isNew ? Render<StoryEditorPage>() : RenderEditor(StoryStatusEnum.Draft);

        cut.Find("#story-rating").GetAttribute("value").Should().Be(opensAt.ToString());
    }

    [Fact]
    public async Task CreateMode_APickedCover_WaitsForTheCreate_ThenUploadsToTheNewStory_WithNoUpdate()
    {
        IRenderedComponent<StoryEditorPage> cut = Render<StoryEditorPage>();

        PickCover(cut);
        _writes.Calls.Should().BeEmpty("a new story has no id to attach a cover to yet");
        cut.Find("#story-cover-art").HasAttribute("data-stores-at-once").Should().BeFalse("it is the form's, and a lost pick is sent again");

        await cut.Find("#story-title").ChangeAsync(new() { Value = "A brand new story" });
        await cut.Find("#story-short-description").ChangeAsync(new() { Value = "A short description" });
        await cut.Find("form").SubmitAsync();

        _writes.Calls.Should().Equal(
            ["Create", $"Upload:{_writes.CreatedStoryId}:image/png:{CoverBytes.Length}"],
            "UploadCoverArtAsync persists the cover, so the old second UpdateStoryAsync is gone (owner ruling)");
    }

    [Fact]
    public async Task CreateMode_ADraftRestoredWithoutItsCover_NamesTheFile_UnlessACoverIsPickedAlready()
    {
        IRenderedComponent<StoryEditorPage> left = Render<StoryEditorPage>();
        PickCover(left);
        Dictionary<string, string?> draft = await left.DraftAsync();
        IRenderedComponent<StoryEditorPage> opened = Render<StoryEditorPage>();

        (await RestoreAsync(opened, draft)).Should().ContainSingle().Which.Should().Contain("cover.png");

        PickCover(opened);
        (await RestoreAsync(opened, draft)).Should().BeEmpty();
    }

    [Fact]
    public async Task CreateMode_WithNoCoverPicked_CreatesOnly()
    {
        IRenderedComponent<StoryEditorPage> cut = Render<StoryEditorPage>();

        await cut.Find("#story-title").ChangeAsync(new() { Value = "A brand new story" });
        await cut.Find("#story-short-description").ChangeAsync(new() { Value = "A short description" });
        await cut.Find("form").SubmitAsync();

        _writes.Calls.Should().Equal(["Create"]);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, null)]
    public async Task CreateMode_ARefusedCover_LeavesTheForm_AndTheNewStorysEditorSaysWhy(bool tooLarge, bool? deviceKeeps)
    {
        // The page stayed on the create form with the refusal, and every further Create stored another story.
        JSRuntimeInvocationHandler<bool> save = JSInterop.Setup<bool>("canalaveDeviceStore.save", _ => true);
        if (deviceKeeps is bool keeps) save.SetResult(keeps);
        else save.SetException(new InvalidOperationException("A fault."));
        _writes.CoverFailure = new ImageUploadValidationException("Images must be JPEG, PNG or WebP files.");
        string told = "Your story was created, but its cover was not saved. "
            + (tooLarge ? "Images can be at most 10 MB." : "Images must be JPEG, PNG or WebP files.");
        IRenderedComponent<StoryEditorPage> cut = Render<StoryEditorPage>();
        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromBinary(
            tooLarge ? new byte[10 * 1024 * 1024 + 1] : CoverBytes, "cover.png", contentType: "image/png"));
        await cut.Find("#story-title").ChangeAsync(new() { Value = "A brand new story" });
        await cut.Find("#story-short-description").ChangeAsync(new() { Value = "A short description" });

        await cut.Find("form").SubmitAsync();

        BunitNavigationManager nav = Services.GetRequiredService<BunitNavigationManager>();
        if (deviceKeeps is not true)
        {
            cut.Find("[role='alert']").TextContent.Should().Contain(told);
            cut.FindAll("a").Should().ContainSingle(a => a.GetAttribute("href") == $"/story/{_writes.CreatedStoryId}/edit");
            cut.FindAll("form").Should().BeEmpty();
            JSInterop.VerifyInvoke("canalaveDeviceStore.clear"); // the backup, which would offer the same story again
            nav.History.Should().BeEmpty();
            return;
        }
        nav.Uri.Should().EndWith($"/story/{_writes.CreatedStoryId}/edit");
        nav.History.First().Options.ForceLoad.Should().BeFalse();

        // The new story's editor, over what the device kept.
        IReadOnlyList<object?> kept = save.Invocations.Single().Arguments;
        JSInterop.Setup<string?>("canalaveDeviceStore.load", kept[0]).SetResult((string?)kept[1]);
        _reads.EditDto = new StoryEditDTO { StoryId = _writes.CreatedStoryId, Title = "A brand new story" };
        IRenderedComponent<StoryEditorPage> editor = Render<StoryEditorPage>(p => p.Add(c => c.StoryId, _writes.CreatedStoryId));

        editor.Find("form [role='alert']").TextContent.Should().Contain(told);
        JSInterop.Invocations.Should().Contain(i => i.Identifier == "canalaveDeviceStore.clear" && Equals(i.Arguments[0], kept[0]),
            "it is told once");
    }

    // It was read and cleared before the load had answered, so the author whose load failed never heard of it.
    [Theory]
    [InlineData("the load failed")]
    [InlineData("another member's story")]
    [InlineData("taken down")]
    [InlineData("left as the message came")]
    public async Task TheMessageOfARefusedCover_StaysOnTheDevice_UntilTheEditorHasShownIt(string visit)
    {
        string key = $"cover-refusal:story:{StoryId}";
        JSRuntimeInvocationHandler<string?> load = JSInterop.Setup<string?>("canalaveDeviceStore.load", key);
        void answer() => load.SetResult("\"The cover was not saved.\"");
        if (visit != "left as the message came") answer();
        if (visit == "the load failed") _reads.EditFailure = new InvalidOperationException("A fault.");
        if (visit == "another member's story") _reads.EditFailure = new UnauthorizedAccessException();

        RenderEditor(StoryStatusEnum.Draft, isTakenDown: visit == "taken down");
        await this.LeaveAsync();
        if (visit == "left as the message came")
            await Renderer.Dispatcher.InvokeAsync(async () =>
            {
                Task read = Services.GetRequiredService<DeviceStore>().LoadAsync<string>(key); // answered after the page's own
                answer();
                await read;
            });

        Cleared().Should().BeFalse();
        _reads.EditFailure = null;
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft);
        cut.Find("form [role='alert']").TextContent.Should().Contain("The cover was not saved.");
        Cleared().Should().BeTrue();

        bool Cleared() => JSInterop.Invocations["canalaveDeviceStore.clear"].Any(i => Equals(i.Arguments[0], key));
    }

    [Fact]
    public async Task CreateMode_ACoverThatFailsUnexpectedly_DoesNotSayToTryAgain()
    {
        JSRuntimeInvocationHandler<bool> save = JSInterop.Setup<bool>("canalaveDeviceStore.save", _ => true).SetResult(true);
        _writes.CoverFailure = new InvalidOperationException("A fault.");
        IRenderedComponent<StoryEditorPage> cut = Render<StoryEditorPage>();
        PickCover(cut);
        await cut.Find("#story-title").ChangeAsync(new() { Value = "A brand new story" });
        await cut.Find("#story-short-description").ChangeAsync(new() { Value = "A short description" });

        await cut.Find("form").SubmitAsync();

        save.Invocations.Single().Arguments[1].As<string>().Should().Contain("Something went wrong on our end.").And
            .NotContain("try again", "it would read as creating the story again");
    }

    [Fact]
    public async Task CreateMode_NewStoryFollowedFromARefusedCoversMessage_ReloadsTheDocument_AndFromTheForm_KeepsWhatIsTyped()
    {
        // The address stays the same, so the router sets no parameter: the message stayed until a page reload.
        JSRuntimeInvocationHandler<bool> save = JSInterop.Setup<bool>("canalaveDeviceStore.save", _ => true);
        _writes.CoverFailure = new ImageUploadValidationException("Images must be JPEG, PNG or WebP files.");
        BunitNavigationManager nav = Services.GetRequiredService<BunitNavigationManager>();
        nav.NavigateTo("/story/new");
        IRenderedComponent<StoryEditorPage> cut = Render<StoryEditorPage>();
        PickCover(cut);
        await cut.Find("#story-title").ChangeAsync(new() { Value = "A brand new story" });
        await cut.Find("#story-short-description").ChangeAsync(new() { Value = "A short description" });

        // Run by the renderer and awaited, or the asserts could come before the page has heard of the move.
        await cut.InvokeAsync(() => nav.NavigateTo("/story/new"));
        cut.Find("#story-title").GetAttribute("value").Should().Be("A brand new story");

        Task submit = cut.Find("form").SubmitAsync();
        save.Invocations.Should().ContainSingle("the browser is asked to keep the message, and has not answered");
        await cut.InvokeAsync(() => nav.NavigateTo("/story/new"));
        save.SetResult(false);
        await submit;
        await cut.InvokeAsync(() => nav.NavigateTo("/groups"));
        cut.Markup.Should().Contain("Your story was created");
        nav.History.Should().NotContain(h => h.Options.ForceLoad,
            "neither the open form, nor a message not yet shown, nor a link to another page reloads");

        await cut.InvokeAsync(() => nav.NavigateTo("/story/new"));

        nav.History.Where(h => h.Options.ForceLoad).Should().ContainSingle("the reload opens an empty form")
            .Which.Uri.Should().EndWith("/story/new");
        cut.Markup.Should().Contain("Loading…").And.NotContain("Your story was created");
    }

    // ── Author story delete (owner ruling, WU-AuthorStoryDelete 2026-10-13) ─────────────────────

    private const int AuthorUserId = 5;
    private const string SavedTitle = "Lifecycle Story"; // RenderEditor's StoryEditDTO.Title

    private static Task OpenDeleteAsync(IRenderedComponent<StoryEditorPage> cut) =>
        cut.Find("button[aria-label='Delete this story']").ClickAsync(new());

    private static Task TypeConfirmationAsync(IRenderedComponent<StoryEditorPage> cut, string text) =>
        cut.Find("#story-delete-confirm").InputAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = text });

    private static IElement ConfirmDelete(IRenderedComponent<StoryEditorPage> cut) =>
        cut.Find("button[aria-label='Delete story permanently']");

    private void SignInAsTheAuthor() =>
        this.AddAuthorization().SetAuthorized("Author").SetClaims(
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, AuthorUserId.ToString()));

    [Fact]
    public async Task Delete_ConfirmsAgainstTheSavedTitle_NotAnUnsavedEdit_ThenDeletes_ClearsTheDraft_AndLeavesForTheAuthorsStories()
    {
        SignInAsTheAuthor();
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft);
        await cut.Find("#story-title").ChangeAsync(new() { Value = "An unsaved new title" });

        await OpenDeleteAsync(cut);
        await TypeConfirmationAsync(cut, "An unsaved new title");
        ConfirmDelete(cut).HasAttribute("disabled").Should().BeTrue(
            "the confirmation string is the saved title; an unsaved edit must not become it");

        await TypeConfirmationAsync(cut, SavedTitle);
        await ConfirmDelete(cut).ClickAsync(new());

        _writes.Calls.Should().Equal([$"Delete:{StoryId}"]);
        JSInterop.Invocations.Should().Contain(i => i.Identifier == "canalaveDeviceStore.clear"
            && (string?)i.Arguments[0] == $"draft:story:{StoryId}:{AuthorUserId}",
            "the device-local backup must not outlive the story");
        Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().Uri
            .Should().EndWith($"/user/{AuthorUserId}/authored");
        Services.GetRequiredService<BunitNavigationManager>().History.First().Options.ForceLoad.Should().BeFalse(
            "the bell would go with the document, and a notification pressed in it would never open");
    }

    [Fact]
    public async Task Delete_WithNoIdentityCascade_LeavesForTheHomePage()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft);

        await OpenDeleteAsync(cut);
        await TypeConfirmationAsync(cut, SavedTitle);
        await ConfirmDelete(cut).ClickAsync(new());

        _writes.Calls.Should().Equal([$"Delete:{StoryId}"]);
        new Uri(Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().Uri)
            .AbsolutePath.Should().Be("/");
    }

    [Fact]
    public async Task ARefusedDelete_ShowsTheMessageInTheDialog_AndStaysOnThePage()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        string before = Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().Uri;
        _writes.DeleteFailure = new UnauthorizedAccessException("You can only delete your own stories.");

        await OpenDeleteAsync(cut);
        await TypeConfirmationAsync(cut, SavedTitle);
        await ConfirmDelete(cut).ClickAsync(new());

        cut.Find("[role=dialog]").TextContent.Should().Contain(ExceptionPresenter.PermissionMessage);
        Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().Uri.Should().Be(before);
        JSInterop.Invocations.Should().NotContain(i => i.Identifier == "canalaveDeviceStore.clear",
            "the story still exists, so its backup stays");
        ConfirmDelete(cut).HasAttribute("disabled").Should().BeFalse("the author may try again");
    }

    [Fact]
    public async Task UnpublishInstead_ClosesTheDialog_AndRunsTheUnpublishInPlace_WithNoDelete()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        _writes.Result = StoryStatusEnum.Draft;

        await OpenDeleteAsync(cut);
        await cut.Find("button[aria-label='Unpublish this story instead of deleting it']").ClickAsync(new());

        _writes.Requested.Should().Equal([StoryStatusEnum.Draft], "the lifecycle ruling's published → Draft, the reversible out");
        _writes.Calls.Should().BeEmpty("no delete and no save");
        cut.FindAll("[role=dialog]").Should().BeEmpty();
        ShownStatus(cut).Should().Be(StoryDisplayFormat.StatusLabel(StoryStatusEnum.Draft));
        cut.Markup.Should().Contain("Unpublished — the story is a draft again.");
    }

    [Theory]
    [InlineData(StoryStatusEnum.Draft)]
    [InlineData(StoryStatusEnum.PendingApproval)]
    public async Task AnUnpublishedStory_IsOfferedNoUnpublishOut(StoryStatusEnum status)
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(status);

        await OpenDeleteAsync(cut);

        cut.FindAll("button[aria-label='Unpublish this story instead of deleting it']").Should().BeEmpty();
    }

    [Fact]
    public async Task WhileADeleteRuns_TheOtherWritesAreDisabled_AndNoneStarts()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft, cover: OldCover);
        _writes.DeleteGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await OpenDeleteAsync(cut);
        await TypeConfirmationAsync(cut, SavedTitle);

        Task delete = ConfirmDelete(cut).ClickAsync(new());
        try
        {
            cut.WaitForAssertion(() => SubmitButton(cut).HasAttribute("disabled").Should().BeTrue());
            cut.Find("#story-cover-art").HasAttribute("disabled").Should().BeTrue();
            cut.FindAll("button").Single(b => b.TextContent.Trim() == "Submit for publication")
                .HasAttribute("disabled").Should().BeTrue();

            // Events that beat the re-render. The second delete is not awaited here: if it started, it would
            // wait on the same gate, so the assertion below must see it before the gate opens.
            await cut.Find("form").SubmitAsync();
            await cut.InvokeAsync(() => cut.FindComponent<StoryPropertiesForm>().Instance.OnRemoveCover.InvokeAsync());
            await cut.InvokeAsync(() => cut.FindComponent<StoryLifecyclePanel>().Instance
                .OnTransition.InvokeAsync((StoryStatusEnum.PendingApproval, StoryStatusEnum.Draft, null)));
            Task secondDelete = cut.InvokeAsync(() => cut.FindComponent<StoryDeleteDialog>().Instance.OnConfirmDelete.InvokeAsync());
            _writes.Calls.Should().Equal([$"Delete:{StoryId}"], "no save, cover call or second delete under a delete");
            _writes.Requested.Should().BeEmpty();
            _writes.DeleteGate.TrySetResult();
            await secondDelete;
        }
        finally
        {
            _writes.DeleteGate.TrySetResult();
        }
        await delete;
    }

    [Fact]
    public async Task WhileASaveRuns_TheDeleteOpenerIsDisabled_AndADeleteDoesNotStart()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft);
        _writes.SaveGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task save = cut.Find("form").SubmitAsync();
        try
        {
            cut.WaitForAssertion(() => cut.Find("button[aria-label='Delete this story']")
                .HasAttribute("disabled").Should().BeTrue());
            await cut.InvokeAsync(() => cut.FindComponent<StoryDeleteDialog>().Instance.OnConfirmDelete.InvokeAsync());
            _writes.Calls.Should().Equal(["Update"], "no delete starts under a save");
        }
        finally
        {
            _writes.SaveGate.TrySetResult();
        }
        await save;
    }

    [Fact]
    public async Task ATakenDownStory_OpensDeleteOnly_AndItsDeleteLeavesForTheAuthorsStories()
    {
        // Review fixes (2026-10-13), owner ruling: a takedown never blocks the author's delete, and the
        // delete lives on this page. The edit read reaches the author with IsTakenDown set, and the page
        // shows a notice and the Delete story section — no form, no lifecycle panel (the status is frozen),
        // no chapter panels — and the dialog offers neither out.
        SignInAsTheAuthor();
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress, isTakenDown: true);

        cut.Markup.Should().Contain("A moderator has taken this story down");
        cut.FindAll("form").Should().BeEmpty("a taken-down story's properties are not edited here");
        cut.FindAll("[data-testid=lifecycle-status]").Should().BeEmpty();
        cut.FindComponents<ChapterManagerPanel>().Should().BeEmpty();
        cut.FindComponents<DraftAutosave>().Should().BeEmpty();

        await OpenDeleteAsync(cut);
        cut.FindAll("button[aria-label='Unpublish this story instead of deleting it']").Should().BeEmpty(
            "a published but taken-down story's status is frozen");
        cut.FindAll("a[download]").Should().BeEmpty("its export 404s");
        await TypeConfirmationAsync(cut, SavedTitle);
        await ConfirmDelete(cut).ClickAsync(new());

        _writes.Calls.Should().Equal([$"Delete:{StoryId}"]);
        BunitNavigationManager nav = Services.GetRequiredService<BunitNavigationManager>();
        nav.Uri.Should().EndWith($"/user/{AuthorUserId}/authored");
    }

    [Fact]
    public void ALiveStory_ShowsNoTakedownNotice()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);

        cut.Markup.Should().NotContain("A moderator has taken this story down");
        cut.FindAll("form").Should().NotBeEmpty();
    }

    [Fact]
    public void CreateMode_HasNoDeleteSection()
    {
        IRenderedComponent<StoryEditorPage> cut = Render<StoryEditorPage>();

        cut.FindAll("button[aria-label='Delete this story']").Should().BeEmpty();
        cut.FindComponents<StoryDeleteDialog>().Should().BeEmpty();
    }

    // ── A chapter change reaches the other chapter panels ─────────────────────────

    [Fact]
    public async Task DeletingAChapter_TheArcsPanelListsTheNewNumbers_AndTheShiftedRange()
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two"), Chapter(13, 3, "Three")];
        _arcs = [new StoryArcDto(5, "Book", 2, 3)];
        _afterChapterWrite = ([Chapter(12, 1, "Two"), Chapter(13, 2, "Three")], [new StoryArcDto(5, "Book", 1, 2)]);
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);

        await ManagerRows(cut)[0].QuerySelectorAll("button").Single(b => b.TextContent == "Delete").ClickAsync(new());
        await cut.Find("[role=dialog]").QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Delete")
            .ClickAsync(new());

        cut.WaitForAssertion(() => PreviewRows(cut).Should().Equal("1. Two", "2. Three"));
        ArcRange(cut).Should().Equal("1", "2");
        ManagerTitles(cut).Should().Equal("Two", "Three");
    }

    [Fact]
    public async Task DeletingAChapterAnotherTabDeleted_KeepsTheRefusal_AndEveryPanelReloads()
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two"), Chapter(13, 3, "Three")];
        _arcs = [new StoryArcDto(5, "Book", 2, 3)];
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        // Another tab deleted chapter One after this page loaded.
        (_chapters, _arcs) = ([Chapter(12, 1, "Two"), Chapter(13, 2, "Three")], [new StoryArcDto(5, "Book", 1, 2)]);
        _chapterDeleteFailure = new KeyNotFoundException("Chapter 11 not found.");

        await ManagerRows(cut)[0].QuerySelectorAll("button").Single(b => b.TextContent == "Delete").ClickAsync(new());
        await cut.Find("[role=dialog]").QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Delete")
            .ClickAsync(new());

        cut.WaitForAssertion(() => ManagerTitles(cut).Should().Equal("Two", "Three"));
        cut.FindComponent<ChapterManagerPanel>().Markup.Should().Contain(ExceptionPresenter.NotFoundMessage);
        PreviewRows(cut).Should().Equal("1. Two", "2. Three");
        ArcRange(cut).Should().Equal("1", "2");
    }

    [Fact]
    public async Task DeletingAChapterAnotherTabDeleted_ThenTheReloadFails_KeepsTheRefusalAndAppendsTheReloadError()
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two")];
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        _chapterDeleteFailure = new KeyNotFoundException("Chapter 11 not found.");
        _chapterListFailure = new ChapterValidationException(["Reload refused."]);

        await ManagerRows(cut)[0].QuerySelectorAll("button").Single(b => b.TextContent == "Delete").ClickAsync(new());
        await cut.Find("[role=dialog]").QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Delete")
            .ClickAsync(new());

        cut.WaitForAssertion(() =>
        {
            string panel = cut.FindComponent<ChapterManagerPanel>().Markup;
            panel.Should().Contain(ExceptionPresenter.NotFoundMessage, "a failed reload never replaces the refusal");
            panel.Should().Contain("Reload refused.");
        });
    }

    [Fact]
    public async Task AChapterDeleteCancelledOnItsWay_StillShowsItsRefusal()
    {
        _chapters = [Chapter(11, 1, "One")];
        TaskCompletionSource answer = new();
        Services.AddSingleton(ScriptedProxy.Create<IChapterWriteService>(out ScriptedProxy script));
        script.On(nameof(IChapterWriteService.DeleteChapterAsync), _ => answer.Task);
        IRenderedComponent<ChapterManagerPanel> cut = Render<ChapterManagerPanel>(p => p.Add(c => c.StoryId, 1));
        await cut.FindButton("Delete").ClickAsync(new());
        Task deleting = cut.FindComponent<ConfirmDialog>().FindButton("Delete").ClickAsync(new());
        await cut.FindButton("Cancel").ClickAsync(new());

        answer.SetException(new SessionExpiredException());
        await deleting;

        cut.Markup.Should().Contain(new SessionExpiredException().Message);
        cut.FindAll("[draggable=true]").Should().ContainSingle();
    }

    // Nothing else on the site leads there, and a story is refused for publication until it has a chapter.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void TheChaptersPanel_LinksToTheNewChapterPage_WhetherOrNotThereAreChapters(int chapters)
    {
        _chapters = [.. Enumerable.Range(1, chapters).Select(n => Chapter(10 + n, n, $"Chapter {n}"))];

        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.Draft);

        cut.FindComponent<ChapterManagerPanel>().FindAll("a[href='/story/7/chapter/new']").Should().ContainSingle();
    }

    // Without them the keyboard could not put the chapters in another order.
    [Theory]
    [InlineData("Move Three up", new object[] { 13, 3, 12, 2 }, new[] { "One", "Three", "Two" })]
    [InlineData("Move One down", new object[] { 11, 1, 12, 2 }, new[] { "Two", "One", "Three" })]
    public async Task AChaptersButtons_MoveItPastItsNeighbour_AndStayInUseMeanwhile(string button, object[] move, string[] after)
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two"), Chapter(13, 3, "Three")];
        _afterChapterWrite = ([.. after.Select((title, i) => _chapters.Single(c => c.Title == title) with { ChapterNumber = i + 1 })], []);
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        IReadOnlyList<IElement> ends = cut.FindAll("[aria-label^='Move '][aria-disabled=true]");
        ends.Select(b => b.GetAttribute("aria-label")).Should().Equal("Move One up", "Move Three down");
        foreach (Func<Task> pressEnd in ends.Select(b => b.AsDrawn()).ToArray()) await pressEnd();
        _chapterMove.Should().BeNull("there is nowhere to move it");
        Func<Task> press = cut.Find($"[aria-label='{button}']").AsDrawn();

        _chapterListGate = new TaskCompletionSource();
        Task moving = press();
        cut.FindAll("[aria-label^='Move '][disabled]").Should().BeEmpty("the one pressed has the keyboard's focus, at an end of the list too");
        _chapterListGate.SetResult();
        await moving;

        _chapterMove.Should().Equal(move);
        ManagerTitles(cut).Should().Equal(after);
        PreviewRows(cut).Should().Equal(after.Select((title, i) => $"{i + 1}. {title}"));
        _chapterMove = null;
        await press(); // made before the browser had the new order
        _chapterMove.Should().BeNull("the two chapters its button was drawn between stand otherwise by now");
        cut.FindComponent<ChapterManagerPanel>().FindAll("[role=alert]").Should().BeEmpty();
    }

    [Fact]
    public void MovingAChapter_TheArcsPanelListsTheNewOrder_AndTheShiftedRange()
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two"), Chapter(13, 3, "Three")];
        _arcs = [new StoryArcDto(5, "Book", 2, 3)];
        _afterChapterWrite = ([Chapter(13, 1, "Three"), Chapter(11, 2, "One"), Chapter(12, 3, "Two")],
            [new StoryArcDto(5, "Book", 3, 3)]);
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);

        ManagerRows(cut)[2].DragStart();
        ManagerRows(cut)[0].Drop();

        cut.WaitForAssertion(() => PreviewRows(cut).Should().Equal("1. Three", "2. One", "3. Two"));
        ArcRange(cut).Should().Equal("3", "3");
        ManagerTitles(cut).Should().Equal("Three", "One", "Two");
        _chapterMove.Should().Equal([13, 3, 11, 1], "the move names both chapters and the number listed for each");
    }

    public static TheoryData<Exception, string> StaleMoveRefusals => new()
    {
        { new KeyNotFoundException("Chapter 13 not found."), ExceptionPresenter.NotFoundMessage },
        { new ChapterValidationException(["The chapters were renumbered."]), "The chapters were renumbered." },
    };

    [Theory]
    [MemberData(nameof(StaleMoveRefusals))]
    public void MovingAChapterAfterAnotherTabRenumbered_KeepsTheRefusal_AndEveryPanelReloads(
        Exception refusal, string message)
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two"), Chapter(13, 3, "Three")];
        _arcs = [new StoryArcDto(5, "Book", 2, 3)];
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        // Another tab deleted chapter One after this page loaded.
        (_chapters, _arcs) = ([Chapter(12, 1, "Two"), Chapter(13, 2, "Three")], [new StoryArcDto(5, "Book", 1, 2)]);
        _chapterMoveFailure = refusal;

        ManagerRows(cut)[2].DragStart();
        ManagerRows(cut)[0].Drop();

        cut.WaitForAssertion(() => ManagerTitles(cut).Should().Equal("Two", "Three"));
        cut.FindComponent<ChapterManagerPanel>().Markup.Should().Contain(message);
        PreviewRows(cut).Should().Equal("1. Two", "2. Three");
        ArcRange(cut).Should().Equal("1", "2");
    }

    [Fact]
    public async Task AnImport_BothChapterPanelsListTheImportedChapters_AndAnUnsavedArcEditStays()
    {
        _chapters = [Chapter(11, 1, "One")];
        _arcs = [new StoryArcDto(5, "Book", 1, 1)];
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        cut.FindComponent<StoryArcManagerPanel>().Find("input[placeholder^='Arc title']").Input("Book, renamed");
        _chapterListFailure = new SessionExpiredException();
        await ImportAsync(cut);
        cut.FindAll("[role=alert]").Should().HaveCount(2);
        _chapterListFailure = null;

        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Imported")];
        await ImportAsync(cut);

        cut.WaitForAssertion(() => ManagerTitles(cut).Should().Equal("One", "Imported"));
        cut.FindAll("[role=alert]").Should().BeEmpty();
        PreviewRows(cut).Should().Equal("1. One", "2. Imported");
        cut.FindComponent<StoryArcManagerPanel>().Find("input[placeholder^='Arc title']").GetAttribute("value")
            .Should().Be("Book, renamed", "an import shifts no arc, so the rows are not rebuilt");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChaptersLeftOutOfDate_AreSaidToBe_UntilAnAcceptedDeleteOrImportHasReadThemAgain(bool import)
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two"), Chapter(13, 3, "Three")];
        _arcs = [new StoryArcDto(5, "Book", 2, 3)];
        _afterChapterWrite = ([Chapter(12, 1, "Two"), Chapter(13, 2, "Three")], [new StoryArcDto(5, "Book", 1, 2)]);
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        void SaysItIsOutOfDate(string because)
        {
            cut.FindComponent<ChapterManagerPanel>().Markup.Should().Contain("out of date", because);
            cut.FindComponent<StoryArcManagerPanel>().Markup.Should().Contain("out of date", because);
        }
        _chapterListFailure = new SessionExpiredException();
        await DeleteFirstChapterAsync(cut);
        SaysItIsOutOfDate("the reload failed");
        _chapterListFailure = null;
        _chapterDeleteFailure = new SessionExpiredException();
        await DeleteFirstChapterAsync(cut);
        SaysItIsOutOfDate("a refused delete reads nothing again");
        _chapterDeleteFailure = null;

        if (import)
            await ImportAsync(cut, () =>
            {
                SaysItIsOutOfDate("the import may be refused");
                return Task.CompletedTask;
            });
        else await DeleteFirstChapterAsync(cut);

        cut.FindAll("[role=alert]").Should().BeEmpty();
        ManagerTitles(cut).Should().Equal("Two", "Three");
        ArcRange(cut).Should().Equal(["1", "2"], "an arc saved from the old numbers would cover the wrong chapters");
    }

    [Fact]
    public async Task AnImport_TakesOnlyTheChapterRefusalShownBeforeItAway()
    {
        _chapters = [Chapter(11, 1, "One")];
        _arcs = [new StoryArcDto(5, "Book", 1, 1)];
        _arcRefusal = new StoryArcValidationException(["Arcs cannot overlap."]);
        _chapterDeleteFailure = new SessionExpiredException();
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        IRenderedComponent<ChapterManagerPanel> manager = cut.FindComponent<ChapterManagerPanel>();
        IRenderedComponent<StoryArcManagerPanel> arcs = cut.FindComponent<StoryArcManagerPanel>();
        arcs.FindButton("Save").Click();
        await DeleteFirstChapterAsync(cut);
        manager.FindAll("[role=alert]").Should().ContainSingle();

        await ImportAsync(cut, () =>
        {
            manager.FindAll("[role=alert]").Should().BeEmpty("it would read as the import's");
            return DeleteFirstChapterAsync(cut);
        });

        manager.FindAll("[role=alert]").Should().ContainSingle("a reload takes away no refusal shown meanwhile");
        arcs.Markup.Should().Contain("Arcs cannot overlap.", "its row is still there, unsaved");
    }

    [Fact]
    public async Task AnImport_WhoseChaptersCannotBeReadAgain_IsConfirmedByItsOwnPanelAlone()
    {
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        _chapterListFailure = new SessionExpiredException();

        await ImportAsync(cut);

        cut.FindComponent<ChapterManagerPanel>().Find("[role=alert]").TextContent
            .Should().Contain("The chapters below are out of date").And.NotContain("went through");
    }

    private static async Task DeleteFirstChapterAsync(IRenderedComponent<StoryEditorPage> cut)
    {
        await ManagerRows(cut)[0].QuerySelectorAll("button").Single(b => b.TextContent == "Delete").ClickAsync(new());
        await cut.Find("[role=dialog]").QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Delete")
            .ClickAsync(new());
    }

    // The import is a stub here: what the page is told as it is sent, what happens meanwhile, and its answer.
    private static async Task ImportAsync(IRenderedComponent<StoryEditorPage> cut, Func<Task>? meanwhile = null)
    {
        var import = cut.FindComponent<Stub<StoryChapterImport>>().Instance.Parameters;
        await cut.InvokeAsync(() => import.Get(c => c.OnChaptersImporting).InvokeAsync());
        if (meanwhile is not null) await meanwhile();
        await cut.InvokeAsync(() => import.Get(c => c.OnChaptersImported).InvokeAsync(1));
    }

    [Theory]
    [InlineData("Save", false)]
    [InlineData("Delete", false)]
    [InlineData("Delete", true)]
    public void AnArcAnotherTabRemoved_KeepsTheRefusal_AndTheArcsAndThePreviewReload(string button, bool reloadFails)
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two"), Chapter(13, 3, "Three")];
        _arcs = [new StoryArcDto(5, "Book", 1, 1), new StoryArcDto(6, "Next", 2, 3)];
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        // Another tab deleted chapter One, which emptied its arc and renumbered the rest.
        (_chapters, _arcs) = ([Chapter(12, 1, "Two"), Chapter(13, 2, "Three")], [new StoryArcDto(6, "Next", 1, 2)]);
        _arcRefusal = new KeyNotFoundException("Story arc 5 not found.");
        if (reloadFails) _chapterListFailure = new SessionExpiredException();

        IRenderedComponent<StoryArcManagerPanel> arcs = cut.FindComponent<StoryArcManagerPanel>();
        PressOnArc(arcs, button);

        cut.WaitForAssertion(() => arcs.Markup.Should().Contain(ExceptionPresenter.NotFoundMessage));
        if (reloadFails)
        {
            arcs.Markup.Should().Contain(new SessionExpiredException().Message, "a failed reload is added after the refusal");
            arcs.SignInLinks().Should().Be(1);
            return;
        }
        ArcRange(cut).Should().Equal("1", "2");
        PreviewRows(cut).Should().Equal("1. Two", "2. Three");
        ManagerTitles(cut).Should().Equal("Two", "Three");
    }

    // It went on listing the old numbers, by which its Edit link led to another chapter.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ChaptersThatAnArcsSaveFindsChanged_AreReadAgainByTheChaptersPanelToo(bool refused, bool reloadFails)
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two")];
        _arcs = [new StoryArcDto(5, "Book", 1, 1)];
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        IRenderedComponent<StoryArcManagerPanel> arcs = cut.FindComponent<StoryArcManagerPanel>();
        IRenderedComponent<ChapterManagerPanel> manager = cut.FindComponent<ChapterManagerPanel>();
        // Another tab swapped the two chapters, or added one, which no arc's save is refused over.
        _chapters = refused ? [Chapter(12, 1, "Two"), Chapter(11, 2, "One")] : [.. _chapters, Chapter(13, 3, "Three")];
        if (refused) _arcRefusal = new StoryArcValidationException(["The chapters were renumbered."]);
        if (reloadFails) (_chapterListFailure, _chapterReadsBeforeFailure) = (new SessionExpiredException(), 1);

        await arcs.FindButton("Save").ClickAsync(new());

        PreviewRows(cut).Should().Equal(refused ? ["1. Two", "2. One"] : ["1. One", "2. Two", "3. Three"]);
        ManagerTitles(cut).Should().Equal(reloadFails ? ["One", "Two"] : refused ? ["Two", "One"] : ["One", "Two", "Three"]);
        arcs.FindAll("[role=alert]").Should().HaveCount(refused ? 1 : 0);
        string[] said = [.. manager.FindAll("[role=alert]").Select(a => a.TextContent)];
        if (reloadFails) said.Should().ContainSingle().Which.Should().Contain("The chapters below are out of date").And.NotContain("went through");
        else said.Should().BeEmpty();
    }

    // The page's next render may not put what the prerender showed back over what the panel has read since.
    [Fact]
    public async Task ChaptersThatAnArcsSaveFindsChanged_StayAsRead_AfterARestoredFirstLoad()
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two")];
        _arcs = [new StoryArcDto(5, "Book", 1, 1)];
        await this.RestoreDeclarativeStateAsync<StoryArcManagerPanel>(
            (nameof(StoryArcManagerPanel.Chapters), _chapters), (nameof(StoryArcManagerPanel.Arcs), _arcs));
        _chapters = [Chapter(12, 1, "Two"), Chapter(11, 2, "One")];
        IRenderedComponent<StoryArcManagerPanel> arcs = Render<StoryArcManagerPanel>(p => p.Add(c => c.StoryId, StoryId));
        arcs.FindAll("span.tabular-nums + span").Select(t => t.TextContent).Should().Equal(["One", "Two"], "the restore in this test is real");
        _arcRefusal = new StoryArcValidationException(["The chapters were renumbered."]);
        await arcs.FindButton("Save").ClickAsync(new());

        arcs.Render(p => p.Add(c => c.StoryId, StoryId));
        await arcs.FindButton("Save").ClickAsync(new());

        arcs.FindAll("span.tabular-nums + span").Select(t => t.TextContent).Should().Equal("Two", "One");
        _arcSavedFrom.Should().Equal([12, 11], "a range picked from the old list would be refused again");
    }

    [Theory]
    [InlineData("Save")]
    [InlineData("Add")]
    public void AnArcSavedAfterAnotherTabRenumbered_KeepsTheRefusal_AndTheArcsAndThePreviewReload(string button)
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two"), Chapter(13, 3, "Three")];
        _arcs = [new StoryArcDto(5, "Book", 2, 2)];
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        IRenderedComponent<StoryArcManagerPanel> arcs = cut.FindComponent<StoryArcManagerPanel>();
        arcs.FindButton("+ Add arc").Click();
        // Another tab moved chapter One to the end.
        (_chapters, _arcs) = ([Chapter(12, 1, "Two"), Chapter(13, 2, "Three"), Chapter(11, 3, "One")], [new StoryArcDto(5, "Book", 1, 1)]);
        _arcRefusal = new StoryArcValidationException(["The chapters were renumbered."]);

        arcs.FindButton(button).Click();

        _arcSavedFrom.Should().Equal([11, 12, 13], "the save names the chapters the preview showed");
        arcs.Markup.Should().Contain("The chapters were renumbered.");
        ArcRange(cut).Should().Equal(["1", "1"], "the row picked from the old numbers goes, the unsaved one too");
        PreviewRows(cut).Should().Equal("1. Two", "2. Three", "3. One");
    }

    [Theory]
    [InlineData(true)] // the arc was deleted in another tab
    [InlineData(false)] // the chapters were renumbered there, so every unsaved row goes
    public void AnArcsSave_WhoseRefusalTakesItsRowAway_SaysWhatWasNotSaved(bool deleted)
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two")];
        _arcs = [new StoryArcDto(5, "Book", 1, 1)];
        IRenderedComponent<StoryArcManagerPanel> arcs = RenderEditor(StoryStatusEnum.InProgress).FindComponent<StoryArcManagerPanel>();
        ArcTitles(arcs)[0].Input("Book, renamed");
        if (deleted) _arcs = [];
        else _chapters = [Chapter(12, 1, "Two"), Chapter(11, 2, "One")];
        _arcRefusal = deleted ? new KeyNotFoundException() : new StoryArcValidationException(["The chapters were renumbered."]);

        arcs.FindButton("Save").Click();

        ArcTitles(arcs).Select(t => t.GetAttribute("value")).Should().Equal(deleted ? [] : ["Book"]);
        arcs.Find("[role=alert]").TextContent.Should().Contain("The arc \"Book, renamed\", chapters 1 to 1, was not saved.")
            .And.Contain(ExceptionPresenter.GetUserMessage(_arcRefusal));
    }

    // Left there, it spoke of a range that the row, built anew, no longer showed.
    [Theory]
    [InlineData("Save", false, false)]
    [InlineData("Save", true, true)] // refused while the chapters are read again, so nobody has read it yet
    [InlineData("Delete", false, true)] // about the arc, which is still there
    public async Task DeletingAChapter_TakesTheRefusalOfAnArcsSaveAway_WithItsRow(string button, bool refusedMeanwhile, bool stays)
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two"), Chapter(13, 3, "Three")];
        _arcs = [new StoryArcDto(5, "Book", 2, 3)];
        _afterChapterWrite = ([Chapter(12, 1, "Two"), Chapter(13, 2, "Three")], [new StoryArcDto(5, "Book", 1, 2)]);
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        IRenderedComponent<StoryArcManagerPanel> arcs = cut.FindComponent<StoryArcManagerPanel>();
        ArcTitles(arcs)[0].Input("Not saved");
        _arcRefusal = new SessionExpiredException();
        PressOnArc(arcs, "Save");
        if (button == "Delete") PressOnArc(arcs, button);
        arcs.SignInLinks().Should().Be(1);

        if (refusedMeanwhile) _chapterListGate = new TaskCompletionSource();
        Task deleting = DeleteFirstChapterAsync(cut);
        if (refusedMeanwhile) PressOnArc(arcs, button);
        _chapterListGate?.SetResult();
        await deleting;

        ArcTitles(arcs)[0].GetAttribute("value").Should().Be("Book");
        ArcRange(cut).Should().Equal("1", "2");
        arcs.SignInLinks().Should().Be(stays ? 1 : 0);
        arcs.FindAll("[role=alert]").Should().HaveCount(stays ? 1 : 0);
    }

    // The refusal's own reload has already taken the row away, and says what was not saved.
    [Theory]
    [InlineData(true)] // the story's one arc was deleted in another tab
    [InlineData(false)] // the chapters were renumbered there
    public async Task ARefusalThatTookItsRowAway_GoesOnceAChapterChangeBuildsTheRowsAnew(bool deleted)
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two"), Chapter(13, 3, "Three")];
        _arcs = [new StoryArcDto(5, "Book", 2, 3)];
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        IRenderedComponent<StoryArcManagerPanel> arcs = cut.FindComponent<StoryArcManagerPanel>();
        ArcTitles(arcs)[0].Input("Book, renamed");
        if (deleted) _arcs = [];
        else (_chapters, _arcs) = ([Chapter(12, 1, "Two"), Chapter(13, 2, "Three"), Chapter(11, 3, "One")], [new StoryArcDto(5, "Book", 1, 2)]);
        _arcRefusal = deleted ? new KeyNotFoundException() : new StoryArcValidationException(["The chapters were renumbered."]);
        arcs.FindButton("Save").Click();

        await ImportAsync(cut);
        arcs.Markup.Should().Contain("was not saved.", "an import builds no row anew");
        _chapterListFailure = new SessionExpiredException();
        await ImportAsync(cut);
        arcs.Markup.Should().Contain("was not saved.", "nor does a reload that fails");
        _chapterListFailure = null;
        _afterChapterWrite = ([.. _chapters.Skip(1).Select((c, i) => c with { ChapterNumber = i + 1 })], deleted ? [] : [new StoryArcDto(5, "Book", 1, 1)]);
        await DeleteFirstChapterAsync(cut);

        arcs.FindAll("[role=alert]").Should().BeEmpty();
    }

    // The refused save reads the chapters again by itself, and until they have come nobody has read its message.
    [Theory]
    [InlineData(false, false)] // a chapter is deleted meanwhile
    [InlineData(false, true)] // and the chapters come first that the delete asked for
    [InlineData(true, false)] // another arc's delete is refused meanwhile, whose message is about an arc that is still there
    public async Task ARefusedArcSave_WhileItReadsTheChaptersAgain_IsKeptUntilALaterChapterChange(bool deleteRefused, bool ownReadLast)
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two"), Chapter(13, 3, "Three")];
        _arcs = [new StoryArcDto(5, "Book", 2, 2), new StoryArcDto(6, "Next", 3, 3)];
        _afterChapterWrite = ([Chapter(12, 1, "Two"), Chapter(13, 2, "Three")], [new StoryArcDto(5, "Book", 1, 1), new StoryArcDto(6, "Next", 2, 2)]);
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        IRenderedComponent<StoryArcManagerPanel> arcs = cut.FindComponent<StoryArcManagerPanel>();
        ArcTitles(arcs)[0].Input("Book, renamed");
        _arcRefusal = new StoryArcValidationException(["Arcs cannot overlap."]);
        TaskCompletionSource ownRead = _chapterListGate = new();
        Task saving = arcs.FindButton("Save").ClickAsync(new());
        arcs.Markup.Should().Contain("Arcs cannot overlap.");

        if (deleteRefused)
        {
            _arcRefusal = new SessionExpiredException();
            arcs.FindAll("button").Last(b => b.TextContent == "Delete").Click();
            arcs.FindComponent<ConfirmDialog>().FindButton("Delete").Click();
            ownRead.SetResult();
            await saving;
        }
        TaskCompletionSource deletesRead = _chapterListGate = new();
        (TaskCompletionSource, Task)[] answers = [(ownRead, saving), (deletesRead, DeleteFirstChapterAsync(cut))];
        foreach ((TaskCompletionSource read, Task action) in ownReadLast ? answers.Reverse() : answers)
        {
            read.TrySetResult();
            await action;
        }

        ArcRange(cut).Should().Equal("1", "1", "2", "2");
        if (!deleteRefused)
        {
            arcs.Find("[role=alert]").TextContent.Should().Contain("Arcs cannot overlap.");
            if (ownReadLast) arcs.Markup.Should().Contain("was not saved.");
            _afterChapterWrite = ([Chapter(13, 1, "Three")], [new StoryArcDto(6, "Next", 1, 1)]);
            await DeleteFirstChapterAsync(cut);
        }
        arcs.Markup.Should().NotContain("Arcs cannot overlap.").And.NotContain("was not saved.");
        arcs.SignInLinks().Should().Be(deleteRefused ? 1 : 0);
    }

    [Fact]
    public async Task AnImport_AfterAnotherTabRenumbered_ReloadsTheArcsToo()
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two")];
        _arcs = [new StoryArcDto(5, "Book", 2, 2)];
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        // Another tab swapped the two chapters.
        (_chapters, _arcs) = ([Chapter(12, 1, "Two"), Chapter(11, 2, "One"), Chapter(14, 3, "Imported")], [new StoryArcDto(5, "Book", 1, 1)]);

        await ImportAsync(cut);

        PreviewRows(cut).Should().Equal("1. Two", "2. One", "3. Imported");
        ArcRange(cut).Should().Equal(["1", "1"], "an arc saved from the old numbers would cover the wrong chapter");
    }

    [Fact]
    public async Task ArcsThatCouldNotBeReadAfterAChapterDelete_AreStillSavedAsPickedFromTheOldChapters()
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two")];
        _arcs = [new StoryArcDto(5, "Book", 2, 2)];
        _afterChapterWrite = ([Chapter(12, 1, "Two")], [new StoryArcDto(5, "Book", 1, 1)]);
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        _arcListFailure = new SessionExpiredException();
        await DeleteFirstChapterAsync(cut);
        _arcRefusal = new SessionExpiredException();

        cut.FindComponent<StoryArcManagerPanel>().FindButton("Save").Click();

        _arcSavedFrom.Should().Equal([11, 12], "its range still counts from them, so the server must refuse it");
    }

    public static TheoryData<Exception> RefusalsOfAnArcStillThere =>
        new(new StoryArcValidationException(["Arcs cannot overlap."]), new SessionExpiredException());

    [Theory]
    [MemberData(nameof(RefusalsOfAnArcStillThere))]
    public void AnArcSaveRefusedForAnotherReason_KeepsTheUnsavedRows(Exception refusal)
    {
        _arcs = [new StoryArcDto(5, "Book", 1, 1)];
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        IRenderedComponent<StoryArcManagerPanel> arcs = cut.FindComponent<StoryArcManagerPanel>();
        arcs.Find("input[placeholder^='Arc title']").Input("Book, renamed");
        _arcRefusal = refusal;

        arcs.FindButton("Save").Click();

        arcs.Markup.Should().Contain(ExceptionPresenter.GetUserMessage(refusal));
        arcs.Find("input[placeholder^='Arc title']").GetAttribute("value").Should().Be("Book, renamed");
    }

    [Theory]
    [InlineData("Save")]
    [InlineData("Delete")]
    public void AnAcceptedArcAction_KeepsWhatIsTypedInTheOtherRows(string button)
    {
        _chapters = [Chapter(11, 1, "One"), Chapter(12, 2, "Two"), Chapter(13, 3, "Three")];
        _arcs = [new StoryArcDto(5, "Book", 1, 1), new StoryArcDto(6, "Next", 2, 2), new StoryArcDto(7, "Last", 3, 3)];
        IRenderedComponent<StoryArcManagerPanel> arcs = RenderEditor(StoryStatusEnum.InProgress).FindComponent<StoryArcManagerPanel>();
        ArcTitles(arcs)[1].Input("Book");
        _arcRefusal = new StoryArcValidationException(["An arc with that title already exists."]);
        arcs.FindAll("button").Where(b => b.TextContent == "Save").ElementAt(1).Click();
        arcs.FindButton("+ Add arc").Click();
        ArcTitles(arcs)[3].Input("New");
        ArcTitles(arcs)[0].Input("Book One");
        _arcRefusal = null;
        // The last arc was renamed in another tab.
        _arcs = [new StoryArcDto(5, "Book One", 1, 1), new StoryArcDto(6, "Next", 2, 2), new StoryArcDto(7, "Finale", 3, 3)];
        if (button == "Delete") _arcs = [.. _arcs.Skip(1)];

        PressOnArc(arcs, button);

        string[] others = ["Book", "Finale", "New"];
        ArcTitles(arcs).Select(t => t.GetAttribute("value")).Should().Equal(button == "Save" ? ["Book One", .. others] : others);
        arcs.FindAll("button").Should().ContainSingle(b => b.TextContent == "Add", "the new arc is still to be added");
    }

    // Its Delete is confirmed in a dialog, whose button comes after those of the rows.
    private static void PressOnArc(IRenderedComponent<StoryArcManagerPanel> arcs, string button)
    {
        arcs.FindButton(button).Click();
        if (button == "Delete") arcs.FindComponent<ConfirmDialog>().FindButton("Delete").Click();
    }

    [Fact]
    public void AnArcsDelete_AsksFirst_NamingTheArcAsItIsStored()
    {
        _arcs = [new StoryArcDto(5, "Book", 1, 1), new StoryArcDto(6, "Next", 2, 2)];
        IRenderedComponent<StoryArcManagerPanel> arcs = RenderEditor(StoryStatusEnum.InProgress).FindComponent<StoryArcManagerPanel>();
        ArcTitles(arcs)[1].Input("Not saved");
        _arcs = [_arcs[0]];

        arcs.FindAll("button").Last(b => b.TextContent == "Delete").Click();
        arcs.Find("[role=dialog]").TextContent.Should().Contain("\"Next\" will be deleted");
        arcs.FindButton("Cancel").Click();

        arcs.FindAll("[role=dialog]").Should().BeEmpty();
        ArcTitles(arcs).Select(t => t.GetAttribute("value")).Should().Equal("Book", "Not saved");

        arcs.FindAll("button").Last(b => b.TextContent == "Delete").Click();
        arcs.FindComponent<ConfirmDialog>().FindButton("Delete").Click();

        arcs.FindAll("[role=dialog]").Should().BeEmpty();
        ArcTitles(arcs).Select(t => t.GetAttribute("value")).Should().Equal("Book");
    }

    [Fact]
    public async Task WhatIsTypedInAnArcWhileItIsSaved_Stays()
    {
        _arcs = [new StoryArcDto(5, "Book", 1, 1)];
        IRenderedComponent<StoryArcManagerPanel> arcs = RenderEditor(StoryStatusEnum.InProgress).FindComponent<StoryArcManagerPanel>();
        ArcTitles(arcs)[0].Input("Book One");
        _arcGate = new TaskCompletionSource();
        Task saving = arcs.FindButton("Save").ClickAsync(new());
        ArcTitles(arcs)[0].Input("Book One, again");
        _arcs = [new StoryArcDto(5, "Book One", 1, 1)];

        _arcGate.SetResult();
        await saving;

        ArcTitles(arcs)[0].GetAttribute("value").Should().Be("Book One, again");
    }

    private static IReadOnlyList<IElement> ArcTitles(IRenderedComponent<StoryArcManagerPanel> arcs) =>
        arcs.FindAll("input[placeholder^='Arc title']");

    [Fact]
    public void AnArcSaveRefused_WhoseReloadFails_KeepsTheRefusal_AndSaysOnlyThatTheListMayBeOld()
    {
        _arcs = [new StoryArcDto(5, "Book", 1, 1)];
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        IRenderedComponent<StoryArcManagerPanel> arcs = cut.FindComponent<StoryArcManagerPanel>();
        _arcRefusal = new StoryArcValidationException(["Arc title is required."]);
        _chapterListFailure = new SessionExpiredException();

        arcs.FindButton("Save").Click();

        arcs.Markup.Should().Contain("Arc title is required.").And.Contain("may be out of date");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the link is changed while its request is on its way, and changed back after it
    public async Task AnAcceptedVerificationRequest_ShowsThatLinksNewStatus_AndKeepsTheUnsavedLinkEdits(bool changedMeanwhile)
    {
        TaskCompletionSource request = new();
        IExternalVerificationWriteService verification =
            ScriptedProxy.Create<IExternalVerificationWriteService>(out ScriptedProxy script);
        script
            .On(nameof(IExternalVerificationReadService.GetMyExternalAccountsAsync),
                _ => Task.FromResult<IReadOnlyList<ExternalAccountDto>>([]))
            .On(nameof(IExternalVerificationWriteService.RequestLinkVerificationAsync), _ => request.Task);
        Services.AddSingleton<IExternalVerificationReadService>(verification);
        Services.AddSingleton(verification);
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        StoryPropertiesForm form = cut.FindComponent<StoryPropertiesForm>().Instance;
        form.ViewModel.ExternalLinks =
        [
            new StoryExternalLinkEditDto { Url = "https://a.test/changed" },
            new StoryExternalLinkEditDto
            {
                StoryExternalLinkId = 12, ExternalPlatformId = 1, Url = "https://archiveofourown.org/asked",
                VerificationStatus = VerificationStatusEnum.Rejected, RejectionReason = "Not yours.",
            },
            new StoryExternalLinkEditDto { Url = "https://a.test/unsaved" },
        ];
        _reads.EditDto!.ExternalLinks =
        [
            new StoryExternalLinkEditDto { StoryExternalLinkId = 10, Url = "https://a.test/removed" },
            new StoryExternalLinkEditDto { StoryExternalLinkId = 11, Url = "https://a.test/as-saved" },
            new StoryExternalLinkEditDto { StoryExternalLinkId = 12, ExternalPlatformId = 1, Url = "https://archiveofourown.org/asked", VerificationRequested = true },
        ];

        Task asking = cut.InvokeAsync(() => form.OnRequestLinkVerification.InvokeAsync((12, null)));
        if (changedMeanwhile) cut.FindAll("input[placeholder='https://…']")[1].Change("https://archiveofourown.org/other");
        request.SetResult();
        await asking;
        if (changedMeanwhile)
        {
            cut.Markup.Should().NotContain("Pending moderator review");
            cut.FindAll("input[placeholder='https://…']")[1].Change("https://archiveofourown.org/asked");
        }

        form.ViewModel.ExternalLinks.Select(l => (l.Url, l.VerificationStatus, l.VerificationRequested, l.RejectionReason)).Should().Equal(
            ("https://a.test/changed", VerificationStatusEnum.Unverified, false, null),
            ("https://archiveofourown.org/asked", VerificationStatusEnum.Unverified, true, null),
            ("https://a.test/unsaved", VerificationStatusEnum.Unverified, false, null));
        cut.Markup.Should().Contain("Pending moderator review").And.NotContain("Not yours.");
    }

    // The first row's address, its review asked for on this visit, goes to the second row, and the first gets a new one.
    [Fact]
    public async Task ASave_ShowsTheReviewOfTheAddressEachLinkHasByThen()
    {
        IExternalVerificationWriteService verification =
            ScriptedProxy.Create<IExternalVerificationWriteService>(out ScriptedProxy script);
        script
            .On(nameof(IExternalVerificationReadService.GetMyExternalAccountsAsync), _ => Task.FromResult<IReadOnlyList<ExternalAccountDto>>(
                [new(1, "Archive of Our Own", "https://archiveofourown.org/me", "me", VerificationStatusEnum.Verified, null)]))
            .On(nameof(IExternalVerificationWriteService.RequestLinkVerificationAsync), _ => Task.CompletedTask);
        Services.AddSingleton<IExternalVerificationReadService>(verification);
        Services.AddSingleton(verification);
        static StoryExternalLinkEditDto link(int id, string name, bool requested = false) =>
            new() { StoryExternalLinkId = id, ExternalPlatformId = 1, Url = $"https://archiveofourown.org/{name}", VerificationRequested = requested };
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress,
            with: dto => dto.ExternalLinks = [link(11, "asked"), link(12, "other"), link(13, "last")]);
        void type(int row, string name) => cut.FindAll("input[placeholder='https://…']")[row].Change($"https://archiveofourown.org/{name}");
        IReadOnlyList<IElement> requests() => cut.FindAll("[aria-label='Request verification']");
        IEnumerable<string> reviews() => requests().Select(b => b.PreviousElementSibling!.TextContent);
        const string none = "Not yet requested", pending = "Pending moderator review";
        _reads.EditDto!.ExternalLinks = [link(11, "asked", requested: true), link(12, "other"), link(13, "last")];
        await requests()[0].ClickAsync(new());
        type(1, "asked");
        type(0, "new");
        _reads.EditDto.ExternalLinks = [link(14, "new"), link(11, "asked", requested: true), link(13, "last")];

        await cut.Find("form").SubmitAsync();

        reviews().Should().Equal(none, pending, none);
        requests().Select(b => b.HasAttribute("disabled")).Should().Equal(false, true, false);

        // The links are read again while the first one's address is changed, which is then put back.
        type(0, "typed");
        _reads.EditDto.ExternalLinks = [link(14, "new"), link(11, "asked", requested: true), link(13, "last", requested: true)];
        await requests()[^1].ClickAsync(new());
        type(0, "new");
        reviews().Should().Equal(none, pending, pending);
    }

    // The first request's answer could not be read, so the second's read shows the new status of both.
    [Fact]
    public async Task TwoVerificationRequests_OfWhichTheSecondCanBeReadAgain_ShowTheNewStatusOfBothLinks()
    {
        IExternalVerificationWriteService verification =
            ScriptedProxy.Create<IExternalVerificationWriteService>(out ScriptedProxy script);
        script
            .On(nameof(IExternalVerificationReadService.GetMyExternalAccountsAsync),
                _ => Task.FromResult<IReadOnlyList<ExternalAccountDto>>([]))
            .On(nameof(IExternalVerificationWriteService.RequestLinkVerificationAsync), _ => Task.CompletedTask);
        Services.AddSingleton<IExternalVerificationReadService>(verification);
        Services.AddSingleton(verification);
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        StoryPropertiesForm form = cut.FindComponent<StoryPropertiesForm>().Instance;
        static List<StoryExternalLinkEditDto> links(bool requested) =>
        [
            new() { StoryExternalLinkId = 11, Url = "https://a.test/one", VerificationRequested = requested },
            new() { StoryExternalLinkId = 12, Url = "https://a.test/two", VerificationRequested = requested },
        ];
        form.ViewModel.ExternalLinks = links(requested: false);
        _reads.EditDto!.ExternalLinks = links(requested: true);

        _reads.EditFailure = new SessionExpiredException();
        await cut.InvokeAsync(() => form.OnRequestLinkVerification.InvokeAsync((11, null)));
        cut.Markup.Should().Contain("the links shown here are out of date");
        _reads.EditFailure = null;
        await cut.InvokeAsync(() => form.OnRequestLinkVerification.InvokeAsync((12, null)));

        form.ViewModel.ExternalLinks.Should().OnlyContain(l => l.VerificationRequested);
        cut.Markup.Should().NotContain("out of date");
    }

    [Fact]
    public async Task RequestingVerificationOfALinkAnotherTabRemoved_DropsItsRow_AndKeepsTheUnsavedLink()
    {
        IExternalVerificationWriteService verification =
            ScriptedProxy.Create<IExternalVerificationWriteService>(out ScriptedProxy script);
        script
            .On(nameof(IExternalVerificationReadService.GetMyExternalAccountsAsync),
                _ => Task.FromResult<IReadOnlyList<ExternalAccountDto>>([]))
            .On(nameof(IExternalVerificationWriteService.RequestLinkVerificationAsync),
                _ => Task.FromException(new KeyNotFoundException()));
        Services.AddSingleton<IExternalVerificationReadService>(verification);
        Services.AddSingleton(verification);
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        StoryPropertiesForm form = cut.FindComponent<StoryPropertiesForm>().Instance;
        form.ViewModel.ExternalLinks.AddRange(
        [
            new StoryExternalLinkEditDto { StoryExternalLinkId = 12, Url = "https://a.test/gone" },
            new StoryExternalLinkEditDto { Url = "https://a.test/unsaved" },
        ]);

        await cut.InvokeAsync(() => form.OnRequestLinkVerification.InvokeAsync((12, null)));

        cut.Markup.Should().Contain(ExceptionPresenter.NotFoundMessage);
        form.ViewModel.ExternalLinks.Should().ContainSingle().Which.Url.Should().Be("https://a.test/unsaved");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequestingVerificationWithAnAccountNoLongerVerified_StopsOfferingIt_AndKeepsTheUnsavedLink(bool reloadFails)
    {
        const string refused = "Verify your FanFiction.Net account first.";
        VerificationStatusEnum status = VerificationStatusEnum.Verified;
        Exception? reloadFailure = null;
        IExternalVerificationWriteService verification =
            ScriptedProxy.Create<IExternalVerificationWriteService>(out ScriptedProxy script);
        script
            .On(nameof(IExternalVerificationReadService.GetMyExternalAccountsAsync), _ => reloadFailure is null
                ? Task.FromResult<IReadOnlyList<ExternalAccountDto>>([new(2, "FanFiction.Net", "https://a.test/me", "me", status, null)])
                : Task.FromException<IReadOnlyList<ExternalAccountDto>>(reloadFailure))
            .On(nameof(IExternalVerificationWriteService.RequestLinkVerificationAsync),
                _ => Task.FromException(new ExternalVerificationValidationException([refused])));
        Services.AddSingleton<IExternalVerificationReadService>(verification);
        Services.AddSingleton(verification);
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress);
        IRenderedComponent<StoryPropertiesForm> form = cut.FindComponent<StoryPropertiesForm>();
        form.Instance.ViewModel.ExternalLinks.AddRange(
        [
            new StoryExternalLinkEditDto { StoryExternalLinkId = 12, ExternalPlatformId = 2, Url = "https://a.test/saved" },
            new StoryExternalLinkEditDto { ExternalPlatformId = 2, Url = "https://a.test/unsaved" },
        ]);
        form.Render();
        status = VerificationStatusEnum.Unverified;
        if (reloadFails) reloadFailure = new SessionExpiredException();

        await cut.Find("[aria-label='Request verification']").ClickAsync(new());

        cut.Markup.Should().Contain(refused);
        cut.SignInLinks().Should().Be(reloadFails ? 1 : 0, "a failed reload is added after the refusal");
        cut.FindAll("[aria-label='Request verification']").Should().OnlyContain(b => b.HasAttribute("disabled") != reloadFails);
        form.Instance.ViewModel.ExternalLinks.Should().HaveCount(2);
    }

    /// <summary>As a story's withdrawal does.</summary>
    [Fact]
    public async Task AVerificationRequest_OfALinkRejectedSince_ShowsTheReason_ForTheNextPressToName()
    {
        List<string?> shown = [];
        IExternalVerificationWriteService verification =
            ScriptedProxy.Create<IExternalVerificationWriteService>(out ScriptedProxy script);
        script
            .On(nameof(IExternalVerificationReadService.GetMyExternalAccountsAsync), _ => Task.FromResult<IReadOnlyList<ExternalAccountDto>>(
                [new(2, "FanFiction.Net", "https://a.test/me", "me", VerificationStatusEnum.Verified, null)]))
            .On(nameof(IExternalVerificationWriteService.RequestLinkVerificationAsync), args =>
            {
                shown.Add((string?)args[1]);
                return Task.FromException(new ExternalVerificationValidationException(["Reviewed since."]));
            });
        Services.AddSingleton<IExternalVerificationReadService>(verification);
        Services.AddSingleton(verification);
        static StoryExternalLinkEditDto link(VerificationStatusEnum status, string? reason) => new()
        {
            StoryExternalLinkId = 12, ExternalPlatformId = 2, Url = "https://a.test/saved", VerificationStatus = status, RejectionReason = reason
        };
        IRenderedComponent<StoryEditorPage> cut = RenderEditor(StoryStatusEnum.InProgress,
            with: dto => dto.ExternalLinks = [link(VerificationStatusEnum.Unverified, null)]);
        Func<Task> asDrawn() => cut.Find("[aria-label='Request verification']").AsDrawn();
        Func<Task> press = asDrawn();
        _reads.EditDto!.ExternalLinks = [link(VerificationStatusEnum.Rejected, "Not yours.")];

        await press();

        cut.Markup.Should().Contain("Reviewed since.").And.Contain("Not confirmed — Not yours.");
        await press(); // made before the browser had the reason
        await asDrawn()();
        shown.Should().Equal(null, null, "Not yours.");
    }

    private static ChapterListEntryDto Chapter(int id, int number, string title) =>
        new(id, number, title, 100, true, null, false, 0, []);

    private static IReadOnlyList<IElement> ManagerRows(IRenderedComponent<StoryEditorPage> cut) =>
        cut.FindComponent<ChapterManagerPanel>().FindAll("[draggable=true]");

    private static IEnumerable<string> ManagerTitles(IRenderedComponent<StoryEditorPage> cut) =>
        ManagerRows(cut).Select(r => r.QuerySelector("span.flex-1")!.TextContent);

    /// <summary>The arcs panel's read-only chapter preview, as "number. title" rows.</summary>
    private static IEnumerable<string> PreviewRows(IRenderedComponent<StoryEditorPage> cut) =>
        cut.FindComponent<StoryArcManagerPanel>().FindAll("span.tabular-nums")
            .Select(n => $"{n.TextContent} {n.NextElementSibling!.TextContent}");

    private static IEnumerable<string?> ArcRange(IRenderedComponent<StoryEditorPage> cut) =>
        cut.FindComponent<StoryArcManagerPanel>().FindAll("input[type=number]").Select(i => i.GetAttribute("value"));

    // ── Fakes ─────────────────────────────────────────────────────────────────────

    /// <summary>Records each requested target and answers with <see cref="Result"/> (the status the
    /// server says the story landed on) or throws <see cref="Failure"/>. Since WU-BlobCleanup it also
    /// records the create/update/cover calls in order (<see cref="Calls"/>), so a test can prove which
    /// call the page made and which it did not.</summary>
    private sealed class ScriptedStoryWriteService : IStoryWriteService
    {
        public StoryStatusEnum Result { get; set; }
        public Exception? Failure { get; set; }
        public Exception? SaveFailure { get; set; }
        public Exception? CoverFailure { get; set; }

        /// <summary>When set, the matching call waits on it, so a test can act while that write is in
        /// flight (the overlap tests).</summary>
        public TaskCompletionSource? CoverGate { get; set; }
        public TaskCompletionSource? SaveGate { get; set; }
        public TaskCompletionSource? TransitionGate { get; set; }

        public List<StoryStatusEnum> Requested { get; } = [];
        public List<StoryStatusEnum> StatusesShown { get; } = [];
        public List<string?> ReasonsShown { get; } = [];

        /// <summary>What was stored when the last transition came.</summary>
        public StoryUpdateDTO? SavedByTransition { get; private set; }
        private StoryUpdateDTO? _saved;

        public int CreatedStoryId { get; set; } = 42;
        public string UploadedPath { get; set; } = "/uploads/stories/7/cover-22222222-2222-2222-2222-222222222222.png";

        /// <summary>"Create", "Update", "Upload:{storyId}:{contentType}:{bytes}" and "Remove:{storyId}",
        /// in call order.</summary>
        public List<string> Calls { get; } = [];

        public async Task<StoryStatusEnum> TransitionStatusAsync(int storyId, StoryStatusEnum targetStatus, StoryStatusEnum statusShown, string? rejectionReasonShown)
        {
            Requested.Add(targetStatus);
            StatusesShown.Add(statusShown);
            ReasonsShown.Add(rejectionReasonShown);
            SavedByTransition = _saved;
            if (TransitionGate is not null) await TransitionGate.Task;
            if (Failure is not null) throw Failure;
            return Result;
        }

        public Task<int> CreateStoryAsync(CreateStoryDTO dto)
        {
            Calls.Add("Create");
            return Task.FromResult(CreatedStoryId);
        }

        public async Task UpdateStoryAsync(StoryUpdateDTO dto)
        {
            Calls.Add("Update");
            if (SaveGate is not null) await SaveGate.Task;
            if (SaveFailure is not null) throw SaveFailure;
            _saved = dto;
        }

        public async Task<string> UploadCoverArtAsync(Stream content, string contentType, int storyId)
        {
            using MemoryStream copy = new();
            await content.CopyToAsync(copy);
            Calls.Add($"Upload:{storyId}:{contentType}:{copy.Length}");
            if (CoverGate is not null) await CoverGate.Task;
            if (CoverFailure is not null) throw CoverFailure;
            return UploadedPath;
        }

        public Task RemoveCoverArtAsync(int storyId)
        {
            Calls.Add($"Remove:{storyId}");
            return CoverFailure is null ? Task.CompletedTask : Task.FromException(CoverFailure);
        }

        public Exception? DeleteFailure { get; set; }
        public TaskCompletionSource? DeleteGate { get; set; }

        /// <summary>Records "Delete:{storyId}".</summary>
        public async Task DeleteStoryAsync(int storyId)
        {
            Calls.Add($"Delete:{storyId}");
            if (DeleteGate is not null) await DeleteGate.Task;
            if (DeleteFailure is not null) throw DeleteFailure;
        }
    }

    private sealed class UnusedFanonReadService : IFanonReadService
    {
        public Task<IReadOnlyList<FanonGroupDto>> GetGroupsAsync(TagTypeEnum axis, string? search, int page, int pageSize) => throw new NotImplementedException();
        public Task<int> GetGroupCountAsync(TagTypeEnum axis, string? search) => throw new NotImplementedException();
        public Task<FanonGroupStoriesDto> GetGroupStoriesAsync(TagTypeEnum axis, int baseTagId, string name) => throw new NotImplementedException();
        public Task<IReadOnlyList<FanonTagDto>> GetEstablishedFanonTagsAsync() => throw new NotImplementedException();
        public Task<TagAdoptionPageDto?> GetMyAdoptionPageAsync(int targetTagId) => throw new NotImplementedException();
        public Task<IReadOnlyList<MyTagAdoptionSummaryDto>> GetMyAdoptionIndexAsync() => throw new NotImplementedException();
        public Task<TagChipDto?> FindOfficialTagByNameAsync(TagTypeEnum axis, string name) => Task.FromResult<TagChipDto?>(null);
    }
}
