using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="RecommendationSection"/> (WU29). Covers: initial load;
/// empty-state message; cards rendered; authenticated user sees "Recommend" CTA;
/// anonymous user sees no CTA; already-recommended user sees no CTA; optimistic like
/// reconciliation; delete-confirm dialog fires service; Hidden-Gem toggle fires service.
///
/// <b>JS interop note:</b> JSInterop.Mode is Loose — EditorView inside RecommendationEditor
/// uses JS; tests assert service calls, not HTML content.
/// <b>Tier:</b> RazorComponents (bUnit, no host or DB).
/// </summary>
public class RecommendationSectionTests : BunitContext
{
    private readonly FakeRecommendationWriteService _fakeService = new();
    private readonly FakeUserStoryInteractionWriteService _fakeInteractions = new();
    private readonly FakeReportSubmissionService _reports = new();

    public RecommendationSectionTests()
    {
        Services.AddScoped<IRecommendationWriteService>(_ => _fakeService);
        Services.AddScoped<IUserStoryInteractionWriteService>(_ => _fakeInteractions);
        // The section hosts its own ReportDialog, which injects IReportSubmissionService.
        Services.AddScoped<IReportSubmissionService>(_ => _reports);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────

    private static RecommendationDto MakeRec(int id, int? storyId = null,
        bool isOwn = false, bool isLiked = false, bool isHighlighted = false,
        RecommendationStatusEnum status = RecommendationStatusEnum.Approved, string? note = null)
        => new(
            RecommendationId:       id,
            StoryId:                storyId ?? 99,
            Recommender:            new UserCardDto(42, "Writer", null, null, []),
            BodyHtml:               $"<p>Body {id}</p>",
            LikeCount:              0,
            IsHiddenGem:            false,
            IsHighlightedByAuthor:  isHighlighted,
            SuccessfulRecCount:     0,
            DatePosted:             DateTime.UtcNow,
            IsLikedByCurrentUser:   isLiked,
            IsOwnRecommendation:    isOwn,
            Status:                 status,
            RevisionRequestNote:    note);

    // ── Initial load ──────────────────────────────────────────────────────────────

    [Fact]
    public void RecommendationSection_OnRender_CallsGetForStoryWithCorrectId()
    {
        _fakeService.SetGetForStoryResult([]);

        Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 7));

        _fakeService.GetForStoryCalls.Should().ContainSingle()
            .Which.Should().Be(7, "GetForStoryAsync must be called with the section's StoryId");
    }

    // ── Three-state display ───────────────────────────────────────────────────────

    [Fact]
    public void RecommendationSection_EmptyResult_ShowsNoRecommendationsMessage()
    {
        _fakeService.SetGetForStoryResult([]);

        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1));

        cut.Markup.Should().Contain("No recommendations yet");
    }

    [Fact]
    public void RecommendationSection_WithRecs_RendersCards()
    {
        _fakeService.SetGetForStoryResult([MakeRec(1), MakeRec(2)]);

        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1));

        cut.Markup.Should().Contain("Body 1").And.Contain("Body 2");
    }

    // ── "Recommend" CTA gating ────────────────────────────────────────────────────

    [Fact]
    public void RecommendationSection_AuthenticatedNotRecommended_ShowsRecommendCTA()
    {
        _fakeService.SetGetForStoryResult([]);

        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.CurrentUserId, 77));

        cut.Markup.Should().Contain("Recommend this story",
            "authenticated users who haven't recommended yet see the CTA");
    }

    [Fact]
    public void RecommendationSection_Anonymous_NoRecommendCTA()
    {
        _fakeService.SetGetForStoryResult([]);

        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.CurrentUserId, (int?)null));

        cut.Markup.Should().NotContain("Recommend this story",
            "anonymous users must not see the CTA");
    }

    [Fact]
    public void RecommendationSection_AlreadyRecommended_NoRecommendCTA()
    {
        // The viewer's own recommendation is in the result set.
        _fakeService.SetGetForStoryResult([MakeRec(1, isOwn: true)]);

        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.CurrentUserId, 42));

        cut.Markup.Should().NotContain("Recommend this story",
            "users who already have a recommendation must not see the CTA again");
    }

    // The page's next render, as after a Read It Later, put the list that the full load restored back over the newer one.
    [Fact]
    public async Task RecommendationSection_SubmittedSinceARestoredLoad_StaysWithItsOpenEdit_OnceThePageRendersAgain()
    {
        await this.RestoreDeclarativeStateAsync<RecommendationSection>(
            (nameof(RecommendationSection.Recs), new List<RecommendationDto> { MakeRec(1) }));
        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.CurrentUserId, 42));
        _fakeService.GetForStoryCalls.Should().BeEmpty("the restore is real");
        await cut.Find("[aria-label='Write a recommendation for this story']").ClickAsync(new());
        _fakeService.SetGetForStoryResult([MakeRec(1), MakeRec(5, isOwn: true)]);
        RecommendationEditor editor = cut.FindComponent<RecommendationEditor>().Instance;
        await cut.InvokeAsync(() => editor.OnSave.InvokeAsync("<p>Great</p>"));
        cut.Markup.Should().Contain("Body 5");
        await cut.Find("[aria-label='Edit recommendation']").ClickAsync(new());
        RecommendationEditor edit = cut.FindComponent<RecommendationEditor>().Instance;

        cut.Render(p => p.Add(c => c.StoryIsReadItLater, true));

        cut.Markup.Should().Contain("Body 5");
        cut.FindComponent<RecommendationEditor>().Instance.Should().BeSameAs(edit, "it holds what is typed in it");
        cut.Markup.Should().NotContain("Recommend this story", "the viewer's recommendation is stored");
    }

    // ── Optimistic like ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Like recommendation", true)]
    [InlineData("Unlike recommendation", false)]
    public async Task RecommendationSection_LikeClick_SendsWhatTheButtonSaid(string label, bool isLiked)
    {
        _fakeService.SetGetForStoryResult([MakeRec(3, isLiked: !isLiked)]);

        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.CurrentUserId, 77));

        await cut.Find($"[aria-label='{label}']").ClickAsync(new());

        _fakeService.SetLikeCalls.Should().Equal((3, isLiked));
    }

    /// <summary>A second click took the first one's unconfirmed like as the state its refusal went back to,
    /// and the card it put back dropped what was saved meanwhile: a Hidden Gem, which changes the card in place,
    /// or an Author's Pick, whose reload also brings others' likes.</summary>
    [Theory]
    [InlineData(null, null, "0")]
    [InlineData("Designate as Hidden Gem", "Remove Hidden Gem", "0")]
    [InlineData("Add to Author's Picks", "Remove from Author's Picks", "5")]
    public async Task RecommendationSection_ARefusedLike_GoesBackToTheServersLike_WhateverHappenedMeanwhile(
        string? savedMeanwhile, string? shownAfter, string likes)
    {
        _fakeService.SetGetForStoryResult([MakeRec(3, isOwn: true)]);
        TaskCompletionSource<LikeResultDto> write = new();
        _fakeService.LikeWrite = write.Task;
        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.StoryAuthorId, 77)
            .Add(c => c.CurrentUserId, 77));

        Task first = cut.Find("[aria-label='Like recommendation']").ClickAsync(new());
        cut.Find("[aria-label='Unlike recommendation']").TextContent.Trim().Should().Be("1");
        Task second = cut.Find("[aria-label='Unlike recommendation']").ClickAsync(new());
        _fakeService.SetGetForStoryResult([MakeRec(3, isOwn: true, isHighlighted: true) with { LikeCount = 5 }]);
        if (savedMeanwhile is not null) await cut.Find($"[aria-label=\"{savedMeanwhile}\"]").ClickAsync(new());
        write.SetException(new SessionExpiredException());
        await Task.WhenAll(first, second);

        _fakeService.SetLikeCalls.Should().ContainSingle("a click is ignored while the recommendation's like is being saved");
        cut.Find("[aria-label='Like recommendation']").TextContent.Trim().Should().Be(likes);
        if (shownAfter is not null) cut.FindAll($"[aria-label=\"{shownAfter}\"]").Should().ContainSingle();
    }

    [Fact]
    public async Task RecommendationSection_ALikeStoredWithoutItsCount_KeepsTheCountShown()
    {
        _fakeService.SetGetForStoryResult([MakeRec(3) with { LikeCount = 3 }]);
        _fakeService.SetLikeResult(new LikeResultDto(LikeCount: null, IsLiked: true));
        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.CurrentUserId, 77));

        await cut.Find("[aria-label='Like recommendation']").ClickAsync(new());

        cut.Find("[aria-label='Unlike recommendation']").TextContent.Trim().Should().Be("4");
    }

    [Fact]
    public async Task RecommendationSection_AnAcceptedLike_LeavesNoEarlierRefusal()
    {
        _fakeService.SetGetForStoryResult([MakeRec(3)]);
        _fakeService.LikeWrite = Task.FromException<LikeResultDto>(new SessionExpiredException());
        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.CurrentUserId, 77));
        await cut.Find("[aria-label='Like recommendation']").ClickAsync(new());
        cut.FindAll("[role=alert]").Should().ContainSingle();

        _fakeService.LikeWrite = null;
        _fakeService.SetLikeResult(new LikeResultDto(1, true));
        await cut.Find("[aria-label='Like recommendation']").ClickAsync(new());

        cut.FindAll("[aria-label='Unlike recommendation']").Should().ContainSingle();
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    // ── Delete flow ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task RecommendationSection_DeleteConfirm_CallsDeleteAsync()
    {
        _fakeService.SetGetForStoryResult([MakeRec(5, isOwn: true)]);

        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.CurrentUserId, 42));

        // Click Delete on the card — this opens the ConfirmDialog.
        await cut.Find("[aria-label='Delete recommendation']").ClickAsync(new());
        // Use FindComponent<ConfirmDialog>() to scope the button search to the dialog only —
        // the card ALSO has a "Delete" button, so a flat FindAll would return the card's button
        // first and clicking it would just re-open the dialog rather than confirming. [0]=Cancel, [1]=Delete.
        IRenderedComponent<ConfirmDialog> dialog = cut.FindComponent<ConfirmDialog>();
        await dialog.FindAll("button")[1].ClickAsync(new());

        _fakeService.DeleteCalls.Should().ContainSingle()
            .Which.Should().Be(5, "DeleteAsync must be called with the recommendation id after confirm");
    }

    // ── Hidden-Gem toggle ─────────────────────────────────────────────────────────

    [Fact]
    public async Task RecommendationSection_HiddenGemToggle_CallsSetHiddenGem()
    {
        _fakeService.SetGetForStoryResult([MakeRec(7, isOwn: true)]);

        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.CurrentUserId, 42));

        await cut.Find("[aria-label*='Hidden Gem']").ClickAsync(new());

        _fakeService.SetHiddenGemCalls.Should().ContainSingle(
            "SetHiddenGemAsync must be called when the toggle is clicked");
        _fakeService.SetHiddenGemCalls[0].Id.Should().Be(7);
    }

    /// <summary>The accepted mark went to the card's place from before the write, so a reload meanwhile, here a refused
    /// like's, gave it to another member's card or had it reported as failed.</summary>
    [Theory]
    [InlineData(new[] { 7, 8 }, new[] { 7 })]
    [InlineData(new[] { 7 }, new[] { 7 })]
    [InlineData(new[] { 6, 8 }, new int[0])]
    public async Task RecommendationSection_AnAcceptedHiddenGem_MarksItsOwnCardAlone_WhateverWasReloadedMeanwhile(
        int[] reloaded, int[] marked)
    {
        _fakeService.SetGetForStoryResult([MakeRec(6), MakeRec(7, isOwn: true), MakeRec(8)]);
        TaskCompletionSource write = new();
        _fakeService.HiddenGemWrite = write.Task;
        _fakeService.LikeWrite = Task.FromException<LikeResultDto>(new KeyNotFoundException());
        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.CurrentUserId, 42));

        Task gem = cut.Find("[aria-label='Designate as Hidden Gem']").ClickAsync(new());
        _fakeService.SetGetForStoryResult([.. reloaded.Select(id => MakeRec(id, isOwn: id == 7))]);
        await cut.Find("[aria-label='Like recommendation']").ClickAsync(new());
        string refusedLike = cut.Find("[role=alert]").TextContent;
        write.SetResult();
        await gem;

        cut.FindComponents<RecommendationCard>().Select(c => c.Instance.Rec).Where(r => r.IsHiddenGem)
            .Select(r => r.RecommendationId).Should().Equal(marked);
        cut.Find("[role=alert]").TextContent.Should().Be(refusedLike, "the mark was accepted");
    }

    // ── Author lifecycle actions (WU-RecLifecycle) ────────────────────────────────

    /// <summary>Renders the section as the STORY AUTHOR (user 42) viewing someone else's rec.</summary>
    private IRenderedComponent<RecommendationSection> RenderAsStoryAuthor(RecommendationDto rec)
    {
        _fakeService.SetGetForStoryResult([rec]);
        return Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.StoryAuthorId, 42)
            .Add(c => c.CurrentUserId, 42));
    }

    [Fact]
    public async Task RecommendationSection_RequestRevisionConfirm_CallsServiceWithNote()
    {
        IRenderedComponent<RecommendationSection> cut = RenderAsStoryAuthor(MakeRec(11));

        await cut.Find("[aria-label='Request a revision of this recommendation']").ClickAsync(new());
        // The inline note panel opens (ModSubmissionsPage reject-panel pattern).
        cut.Find("textarea").Input("Please fix the spoiler.");
        await cut.FindAll("button").First(b => b.TextContent.Contains("Send revision request"))
            .ClickAsync(new());

        _fakeService.RequestRevisionCalls.Should().ContainSingle();
        _fakeService.RequestRevisionCalls[0].Id.Should().Be(11);
        _fakeService.RequestRevisionCalls[0].Note.Should().Be("Please fix the spoiler.");
    }

    [Fact]
    public async Task RecommendationSection_RemoveConfirm_CallsRemoveAsync()
    {
        IRenderedComponent<RecommendationSection> cut = RenderAsStoryAuthor(MakeRec(12));

        await cut.Find("[aria-label='Remove this recommendation from your story']").ClickAsync(new());
        // Second ConfirmDialog instance is the Remove dialog ([0] = delete-own). [0]=Cancel, [1]=Remove.
        IRenderedComponent<ConfirmDialog> dialog = cut.FindComponents<ConfirmDialog>()[1];
        await dialog.FindAll("button")[1].ClickAsync(new());

        _fakeService.RemoveCalls.Should().ContainSingle()
            .Which.Id.Should().Be(12, "RemoveAsync must be called after the author confirms");
    }

    /// <summary>Its recommender has corrected it since the page was read: the request names the text its note was begun on,
    /// also once another action's reload has brought the new one, and the next press the text the refusal has brought.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARevisionRequest_HoldsForTheTextItsNoteIsAbout_WhichStaysToBeSentAboutTheNewOne(bool reloadedMeanwhile)
    {
        RecommendationDto read = MakeRec(11), corrected = read with { BodyHtml = "<p>Corrected</p>" };
        const string note = "Please fix the spoiler.";
        IRenderedComponent<RecommendationSection> cut = RenderAsStoryAuthor(read);
        await cut.Find("[aria-label='Request a revision of this recommendation']").ClickAsync(new());
        cut.Find("textarea").Input(note);
        _fakeService.SetGetForStoryResult([corrected]);
        if (reloadedMeanwhile) await cut.Find("[aria-label=\"Add to Author's Picks\"]").ClickAsync(new());
        _fakeService.RequestRevisionThrows = new RecommendationValidationException(["Changed since you saw it."]);
        Func<Task> press = cut.FindButton("Send revision request").AsDrawn();

        await press();

        cut.Find("[role=alert]").TextContent.Should().Contain("Changed since you saw it.");
        cut.Markup.Should().Contain("<p>Corrected</p>");
        cut.Find("textarea").GetAttribute("value").Should().Be(note);
        await press(); // made before the browser had the refusal, so about the old text still
        _fakeService.RequestRevisionThrows = null;
        await cut.FindButton("Send revision request").ClickAsync(new());
        _fakeService.RequestRevisionCalls.Should().Equal((11, note, read.BodyHtml), (11, note, read.BodyHtml), (11, note, corrected.BodyHtml));
        cut.FindAll("textarea, [role=alert]").Should().BeEmpty();
    }

    /// <summary>Its story's author has asked for a revision since Edit was pressed: the edit names the request that the card
    /// showed then, also once another action's reload has brought the new one, and the next press the one the refusal has brought.</summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData("It names the culprit.", false)]
    public async Task AnEdit_AnswersTheRevisionRequestShownAsItWasOpened_AndStaysToAnswerTheNewOne(string? shown, bool reloadedMeanwhile)
    {
        const string note = "Reword the ending.", typed = "<p>Typed</p>";
        JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult(typed);
        RecommendationDto read = MakeRec(5, isOwn: true, status: shown is null ? RecommendationStatusEnum.Approved : RecommendationStatusEnum.NeedsRevision, note: shown);
        _fakeService.SetGetForStoryResult([read]);
        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.CurrentUserId, 42));
        await cut.Find("[aria-label='Edit recommendation']").ClickAsync(new());
        _fakeService.SetGetForStoryResult([read with { Status = RecommendationStatusEnum.NeedsRevision, RevisionRequestNote = note }]);
        if (reloadedMeanwhile)
        {
            _fakeService.SetHiddenGemThrows = new RecommendationValidationException(["Not live."]);
            await cut.Find("[aria-label='Designate as Hidden Gem']").ClickAsync(new());
            cut.Markup.Should().Contain(note);
        }
        _fakeService.EditThrows = new RecommendationValidationException(["Asked since you saw it."]);
        Func<Task> asDrawn() => cut.Find("[aria-label='Save Changes']").AsDrawn();
        Func<Task> press = asDrawn();

        await press();

        cut.Find("[role=alert]").TextContent.Should().Contain("Asked since you saw it.");
        cut.Markup.Should().Contain(note);
        cut.FindAll("[role=dialog]").Should().BeEmpty("the editor still holds the text");
        await press(); // made before the browser had the refusal
        _fakeService.EditThrows = null;
        await asDrawn()();
        _fakeService.EditCalls.Should().OnlyContain(e => e.RecommendationId == 5 && e.Text == typed);
        _fakeService.EditCalls.Select(e => e.RevisionNoteShown).Should().Equal(shown, shown, note);
        cut.FindComponents<RecommendationEditor>().Should().BeEmpty();
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    /// <summary>Also for a press made before the browser had the corrected text that another action's reload has brought.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARemoval_HoldsForTheTextTheCardShowed(bool reloadedMeanwhile)
    {
        RecommendationDto read = MakeRec(12), corrected = read with { BodyHtml = "<p>Corrected</p>" };
        IRenderedComponent<RecommendationSection> cut = RenderAsStoryAuthor(read);
        Func<Task> asDrawn() => cut.Find("[aria-label='Remove this recommendation from your story']").AsDrawn();
        async Task removeAsync(Func<Task> press)
        {
            await press();
            await cut.FindComponents<ConfirmDialog>()[1].FindAll("button")[1].ClickAsync(new());
        }
        Func<Task> first = asDrawn();
        _fakeService.SetGetForStoryResult([corrected]);
        if (reloadedMeanwhile) await cut.Find("[aria-label=\"Add to Author's Picks\"]").ClickAsync(new());
        _fakeService.RemoveThrows = new RecommendationValidationException(["Changed since you saw it."]);

        await removeAsync(first);

        cut.Find("[role=alert]").TextContent.Should().Contain("Changed since you saw it.");
        cut.Markup.Should().Contain("<p>Corrected</p>");
        await removeAsync(asDrawn());
        _fakeService.RemoveCalls.Should().Equal((12, read.BodyHtml), (12, corrected.BodyHtml));
    }

    [Fact]
    public async Task RecommendationSection_UnblockClick_CallsUnblockAsync()
    {
        IRenderedComponent<RecommendationSection> cut =
            RenderAsStoryAuthor(MakeRec(13, status: RecommendationStatusEnum.Rejected));

        await cut.Find("[aria-label='Unblock this recommendation and restore it']").ClickAsync(new());

        _fakeService.UnblockCalls.Should().ContainSingle()
            .Which.Should().Be(13, "UnblockAsync fires directly — no confirm needed for a reversible restore");
    }

    [Fact]
    public async Task RecommendationSection_StaleUnblockRefused_ReloadsAndKeepsTheRefusal()
    {
        IRenderedComponent<RecommendationSection> cut =
            RenderAsStoryAuthor(MakeRec(13, status: RecommendationStatusEnum.Rejected));
        // Another tab already unblocked it.
        _fakeService.SetGetForStoryResult([MakeRec(13)]);
        _fakeService.UnblockThrows = new RecommendationValidationException(["Only a removed recommendation can be unblocked."]);

        await cut.Find("[aria-label='Unblock this recommendation and restore it']").ClickAsync(new());

        _fakeService.GetForStoryCalls.Should().HaveCount(2, "a refusal reloads the list");
        cut.FindAll("[aria-label='Unblock this recommendation and restore it']").Should().BeEmpty(
            "the reloaded card is live, so it no longer offers Unblock");
        cut.Find("[role=alert]").TextContent.Should().Contain("Only a removed recommendation can be unblocked.");
    }

    [Fact]
    public async Task RecommendationSection_StaleSubmitRefused_ReloadsClosesComposerAndKeepsTheRefusal()
    {
        _fakeService.SetGetForStoryResult([]);
        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.CurrentUserId, 77));
        await cut.Find("[aria-label='Write a recommendation for this story']").ClickAsync(new());
        // Another tab already submitted this viewer's recommendation.
        _fakeService.SetGetForStoryResult([MakeRec(5, isOwn: true)]);
        _fakeService.SubmitThrows = new RecommendationValidationException(["You have already submitted a recommendation for this story."]);

        RecommendationEditor editor = cut.FindComponent<RecommendationEditor>().Instance;
        await cut.InvokeAsync(() => editor.OnSave.InvokeAsync("<p>Great</p>"));

        _fakeService.GetForStoryCalls.Should().HaveCount(2, "a refusal reloads the list");
        cut.Markup.Should().Contain("Body 5", "the recommendation that now exists shows");
        cut.FindComponents<RecommendationEditor>().Should().BeEmpty("the composer closes");
        cut.Find("[role=dialog] [role=alert]").TextContent.Should()
            .Contain("Your recommendation was not submitted. You have already submitted a recommendation for this story.");
        cut.Find("[role=dialog]").InnerHtml.Should().Contain("<p>Great</p>", "the text that went with the composer is given back");
        cut.FindButton("Close").Click();

        // Deleting that recommendation offers the composer again, closed.
        _fakeService.SetGetForStoryResult([]);
        await cut.Find("[aria-label='Delete recommendation']").ClickAsync(new());
        await cut.FindComponents<ConfirmDialog>()[0].FindAll("button")[1].ClickAsync(new());
        cut.Markup.Should().Contain("Recommend this story");
        cut.FindComponents<RecommendationEditor>().Should().BeEmpty();
    }

    [Fact]
    public async Task RecommendationSection_StaleEditRefused_ReloadsClosesTheEditorAndKeepsTheRefusal()
    {
        _fakeService.SetGetForStoryResult([MakeRec(5, isOwn: true)]);
        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.CurrentUserId, 42));
        await cut.Find("[aria-label='Edit recommendation']").ClickAsync(new());
        // The story author already removed it in another session.
        _fakeService.SetGetForStoryResult([MakeRec(5, isOwn: true, status: RecommendationStatusEnum.Rejected)]);
        _fakeService.EditThrows = new UnauthorizedAccessException("This recommendation was removed by the story author and can no longer be edited.");

        RecommendationEditor editor = cut.FindComponent<RecommendationEditor>().Instance;
        await cut.InvokeAsync(() => editor.OnSave.InvokeAsync("<p>Changed</p>"));

        _fakeService.GetForStoryCalls.Should().HaveCount(2, "a refusal reloads the list");
        cut.FindComponents<RecommendationEditor>().Should().BeEmpty("the editor of a removed card closes");
        cut.FindAll("[aria-label='Edit recommendation']").Should().BeEmpty("a removed card offers no Edit");
        cut.Find("[role=alert]").TextContent.Should().Contain(ExceptionPresenter.PermissionMessage);
        cut.Find("[role=dialog]").InnerHtml.Should().Contain("<p>Changed</p>", "the text that went with the editor is given back");
    }

    [Fact]
    public async Task RecommendationSection_StaleRevisionRequestRefused_ReloadsClosesThePanelAndKeepsTheRefusal()
    {
        IRenderedComponent<RecommendationSection> cut = RenderAsStoryAuthor(MakeRec(11));
        await cut.Find("[aria-label='Request a revision of this recommendation']").ClickAsync(new());
        cut.Find("textarea").Input("Please fix the spoiler.");
        // Another tab already removed it.
        _fakeService.SetGetForStoryResult([MakeRec(11, status: RecommendationStatusEnum.Rejected)]);
        _fakeService.RequestRevisionThrows = new UnauthorizedAccessException("This recommendation is removed. Unblock it before requesting a revision.");

        await cut.FindAll("button").First(b => b.TextContent.Contains("Send revision request")).ClickAsync(new());

        _fakeService.GetForStoryCalls.Should().HaveCount(2, "a refusal reloads the list");
        cut.FindAll("textarea").Should().BeEmpty("the revision panel of a removed card closes");
        cut.FindAll("[aria-label='Request a revision of this recommendation']").Should().BeEmpty();
        cut.FindAll("[aria-label='Unblock this recommendation and restore it']").Should().ContainSingle(
            "the reloaded card shows its removed state");
        cut.Find("[role=alert]").TextContent.Should().Contain(ExceptionPresenter.PermissionMessage);
    }

    [Fact]
    public async Task RecommendationSection_StaleHiddenGemRefused_ReloadsAndKeepsTheRefusal()
    {
        _fakeService.SetGetForStoryResult([MakeRec(7, isOwn: true)]);
        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.CurrentUserId, 42));
        // The story author already asked for a revision, so the card is no longer live.
        _fakeService.SetGetForStoryResult([MakeRec(7, isOwn: true, status: RecommendationStatusEnum.NeedsRevision, note: "Fix it")]);
        _fakeService.SetHiddenGemThrows = new RecommendationValidationException(["Only a live recommendation can be designated a Hidden Gem."]);

        await cut.Find("[aria-label='Designate as Hidden Gem']").ClickAsync(new());

        _fakeService.GetForStoryCalls.Should().HaveCount(2, "a refusal reloads the list");
        cut.FindAll("[aria-label='Designate as Hidden Gem']").Should().BeEmpty("a card out of live offers no Hidden Gem");
        cut.Find("[role=alert]").TextContent.Should().Contain("Only a live recommendation can be designated a Hidden Gem.");
    }

    [Fact]
    public async Task RecommendationSection_RefusalWhoseReloadFails_ShowsBothMessagesAndStopsLoading()
    {
        IRenderedComponent<RecommendationSection> cut =
            RenderAsStoryAuthor(MakeRec(13, status: RecommendationStatusEnum.Rejected));
        _fakeService.UnblockThrows = new RecommendationValidationException(["Only a removed recommendation can be unblocked."]);
        _fakeService.GetForStoryThrows = new HttpRequestException("network down");

        await cut.Find("[aria-label='Unblock this recommendation and restore it']").ClickAsync(new());

        string alert = cut.Find("[role=alert]").TextContent;
        alert.Should().Contain("Only a removed recommendation can be unblocked.", "the refusal is never replaced");
        alert.Should().Contain("The recommendations above are out of date.", "the failed reload is reported after it");
        cut.Markup.Should().NotContain("Loading recommendations", "a failed reload does not leave the section loading");
    }

    [Fact]
    public void RecommendationSection_PublicViewer_SeesNoAuthorLifecycleActions()
    {
        _fakeService.SetGetForStoryResult([MakeRec(14)]);

        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.StoryAuthorId, 42)
            .Add(c => c.CurrentUserId, 77)); // signed in, but not the story author

        cut.FindAll("[aria-label='Request a revision of this recommendation']").Should().BeEmpty();
        cut.FindAll("[aria-label='Remove this recommendation from your story']").Should().BeEmpty();
    }

    [Fact]
    public void RecommendationSection_StoryAuthor_SeesNoRecommendCTAOnOwnStory()
    {
        _fakeService.SetGetForStoryResult([]);

        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.StoryAuthorId, 42)
            .Add(c => c.CurrentUserId, 42));

        cut.Markup.Should().NotContain("Recommend this story",
            "self-recommendation is blocked server-side — don't offer an affordance that can only fail");
    }

    [Fact]
    public void RecommendationSection_RecommenderView_ShowsRevisionNote()
    {
        _fakeService.SetGetForStoryResult([
            MakeRec(15, isOwn: true, status: RecommendationStatusEnum.NeedsRevision, note: "trim the ending detail")]);

        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.CurrentUserId, 42));

        cut.Markup.Should().Contain("Revision requested",
            "the recommender sees their hidden rec's status");
        cut.Markup.Should().Contain("trim the ending detail",
            "the author's note is displayed inline on the card");
    }

    // ── Read It Later from a card (owner ruling, WU-InertFeatures) ─────────────

    [Fact]
    public async Task ReadItLater_Authenticated_CallsTheCardProducer_AndRaisesOnReadItLaterSaved()
    {
        _fakeService.SetGetForStoryResult([MakeRec(5)]);
        bool saved = false;
        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 99)
            .Add(c => c.CurrentUserId, 3)
            .Add(c => c.OnReadItLaterSaved, Microsoft.AspNetCore.Components.EventCallback.Factory.Create(this, () => saved = true)));

        await cut.Find("[aria-label='Save this story to Read It Later']").ClickAsync(new());

        _fakeInteractions.ReadItLaterFromRecommendationCalls.Should().Equal([5]);
        saved.Should().BeTrue("the page re-reads the viewer's state so the interaction panel shows the save");

        // The saved state is the page's, never latched by the section (review fixes): it shows once the
        // page's re-read hands the bit back down.
        cut.Find("[aria-label='Save this story to Read It Later']");
        cut.Render(p => p.Add(c => c.StoryIsReadItLater, true));
        cut.Find("[aria-label='Saved to Read It Later']").GetAttribute("aria-pressed").Should().Be("true");
    }

    [Fact]
    public async Task ReadItLater_ClearedElsewhere_ReEnablesTheButton()
    {
        // The page's interaction panel can clear the same bit; a latched "saved" here left the button
        // disabled over a story that was no longer saved, blocking the owner ruling's "a re-RIL after a clear starts
        // a new one".
        _fakeService.SetGetForStoryResult([MakeRec(5)]);
        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 99)
            .Add(c => c.CurrentUserId, 3)
            .Add(c => c.OnReadItLaterSaved, Microsoft.AspNetCore.Components.EventCallback.Factory.Create(this, () => { })));
        await cut.Find("[aria-label='Save this story to Read It Later']").ClickAsync(new());
        cut.Render(p => p.Add(c => c.StoryIsReadItLater, true));

        cut.Render(p => p.Add(c => c.StoryIsReadItLater, false)); // the panel un-saved it

        cut.Find("[aria-label='Save this story to Read It Later']").HasAttribute("disabled").Should().BeFalse();
    }

    [Fact]
    public async Task ReadItLater_Refused_ShowsTheRefusal_AndRaisesNothing()
    {
        _fakeService.SetGetForStoryResult([MakeRec(5)]);
        _fakeInteractions.ReadItLaterFromRecommendationThrows = new KeyNotFoundException();
        bool saved = false;
        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 99)
            .Add(c => c.CurrentUserId, 3)
            .Add(c => c.OnReadItLaterSaved, Microsoft.AspNetCore.Components.EventCallback.Factory.Create(this, () => saved = true)));

        await cut.Find("[aria-label='Save this story to Read It Later']").ClickAsync(new());

        saved.Should().BeFalse("a refused save gives the page nothing to re-read");
        cut.Find("[role=alert]").TextContent.Should().Contain(ExceptionPresenter.NotFoundMessage);
        cut.Find("[aria-label='Save this story to Read It Later']").HasAttribute("disabled").Should().BeFalse();
    }

    [Fact]
    public async Task ReadItLater_OnARecommendationSinceRemoved_ShowsTheRefusal_AndDropsTheCard()
    {
        _fakeService.SetGetForStoryResult([MakeRec(5)]);
        _fakeInteractions.ReadItLaterFromRecommendationThrows = new KeyNotFoundException();
        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 99)
            .Add(c => c.CurrentUserId, 3));
        _fakeService.SetGetForStoryResult([]);

        await cut.Find("[aria-label='Save this story to Read It Later']").ClickAsync(new());

        cut.Find("[role=alert]").TextContent.Should().Contain(ExceptionPresenter.NotFoundMessage);
        cut.FindAll("[aria-label='Save this story to Read It Later']").Should().BeEmpty();
    }

    [Fact]
    public async Task ReadItLater_Anonymous_NavigatesToLogin_WithoutCallingTheService()
    {
        _fakeService.SetGetForStoryResult([MakeRec(5)]);
        Microsoft.AspNetCore.Components.NavigationManager nav =
            Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();
        nav.NavigateTo("/story/99");
        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 99)); // CurrentUserId null = anonymous

        await cut.Find("[aria-label='Save this story to Read It Later']").ClickAsync(new());

        _fakeInteractions.ReadItLaterFromRecommendationCalls.Should().BeEmpty();
        nav.Uri.Should().Contain("/Account/Login?ReturnUrl=%2Fstory%2F99", "D3: an anonymous card click is a login nudge");
    }

    [Fact]
    public void ReadItLater_StoryAlreadySaved_RendersTheSavedState_AndReadNowLink()
    {
        _fakeService.SetGetForStoryResult([MakeRec(5)]);
        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 99)
            .Add(c => c.CurrentUserId, 3)
            .Add(c => c.StoryIsReadItLater, true));

        cut.Find("[aria-label='Saved to Read It Later']").HasAttribute("disabled").Should().BeTrue();
        cut.Find("a[href='/story/99/1?rec=5']");
    }

    // ── Report ──────────────────────────────────────────────────────

    [Fact]
    public async Task Report_SignedIn_OpensTheSectionsOwnDialog_OnOthersRecsOnly_AndFilesARecommendationReport()
    {
        _fakeService.SetGetForStoryResult([MakeRec(1), MakeRec(2, isOwn: true)]);
        _reports.Reasons = [new ReportReasonDto(1, "Spam", null)];

        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.CurrentUserId, 77));

        cut.FindAll("button[aria-label='Report this recommendation']").Should().ContainSingle(
            "Report shows on the other recommender's card and never on the viewer's own");

        cut.Find("button[aria-label='Report this recommendation']").Click();

        cut.Find("[role='dialog']").GetAttribute("aria-label").Should().Be("Report Content");
        cut.Markup.Should().Contain("Spam", "the dialog loaded the report reasons");

        await ReportDialogDriver.SubmitAsync(cut);
        _reports.Submitted.Should().ContainSingle().Which
            .Should().Match<SubmitReportRequest>(r => r.EntityType == ReportedEntityType.Recommendation && r.EntityId == 1);
    }

    [Fact]
    public void Report_Anonymous_IsNotOffered()
    {
        _fakeService.SetGetForStoryResult([MakeRec(1)]);

        IRenderedComponent<RecommendationSection> cut = Render<RecommendationSection>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.CurrentUserId, (int?)null));

        cut.FindAll("button[aria-label='Report this recommendation']").Should().BeEmpty(
            "the report endpoint requires auth");
    }
}
