using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="UserStoryInteractionPanel"/> (WU16). Covers:
/// - Detail context renders all 6 buttons in the locked enum-declaration order
///   (Favorite → Private Favorite → Following → Completed → Read It Later → Ignored).
/// - Listing context renders Fav/PrivFav/Follow/Complete as read-only (leaf shows only when active).
/// - Listing context blank-slate: ReadLater + Ignore are shown and clickable.
/// - Listing context non-blank-slate: ReadLater + Ignore hidden unless already active.
/// - IsOwnStory renders an Edit link and no interaction buttons.
/// - Optimistic toggle: clicking a button flips IsActive in local state before debounce fires.
///
/// <b>Not tested here:</b> The 2-second debounce flush and service persistence (covered by
/// <c>UserStoryInteractionServiceTests</c> in the Integration tier). Tailwind visual rendering
/// requires human sign-off.
/// </summary>
public class UserStoryInteractionPanelTests : BunitContext
{
    private readonly FakeUserStoryInteractionWriteService _fakeService = new();

    public UserStoryInteractionPanelTests()
    {
        Services.AddScoped<IUserStoryInteractionWriteService>(_ => _fakeService);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    // ── Detail context — all 6 clickable buttons in locked order ────────────────

    [Fact]
    public void Detail_AllFalseState_RendersAllSixButtons()
    {
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(1))
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail));

        cut.FindAll("button[aria-label]").Count.Should().Be(6,
            "all 6 interaction types are clickable in detail context");
    }

    [Fact]
    public void Detail_AllFalseState_ButtonsInLockedEnumDeclarationOrder()
    {
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(1))
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail));

        // Enum declaration order = button order:
        // Favorite → PrivateFavorite → Follow → Complete → ReadLater → Ignore
        string[] expectedLabels = ["Favorite", "Private Favorite", "Following", "Completed", "Read It Later", "Ignored"];
        var buttons = cut.FindAll("button[aria-label]");
        buttons.Select(b => b.GetAttribute("aria-label")).Should().Equal(expectedLabels,
            "the panel must iterate Enum.GetValues<UserStoryInteractionTypeEnum>() which yields the locked declaration order");
    }

    [Fact]
    public void Detail_AllFalseState_NoButtonsHaveAriaPressed()
    {
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(1))
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail));

        // Blazor renders aria-pressed="@bool" as a boolean HTML attribute:
        // absent when false, present when true. No button should have it when all bits are false.
        var buttons = cut.FindAll("button[aria-label]");
        buttons.All(b => !b.HasAttribute("aria-pressed")).Should().BeTrue(
            "all bits are false so no button should have aria-pressed (Blazor omits false bool attributes)");
    }

    [Fact]
    public void Detail_IsFavoriteTrue_FavoriteButtonHasAriaPressed()
    {
        var state = UserStoryInteractionStateDto.AllFalse(1) with { IsFavorite = true };
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 1)
            .Add(c => c.State, state)
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail));

        // Blazor renders bool true as the attribute being present (empty string value).
        IElement btn = cut.Find("button[aria-label='Favorite']");
        btn.HasAttribute("aria-pressed").Should().BeTrue(
            "IsFavorite=true → Favorite button should have aria-pressed present");
    }

    // ── Listing context — read-only badges + conditional ReadLater/Ignore ────────

    [Fact]
    public void Listing_BlankSlate_RendersOnlyReadLaterAndIgnoreButtons()
    {
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 2)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(2))
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Listing));

        // Fav/PrivFav/Follow/Complete are read-only and inactive → leaf renders nothing.
        // ReadLater + Ignore are clickable on blank-slate → rendered as <button>.
        var buttons = cut.FindAll("button[aria-label]");
        buttons.Count.Should().Be(2, "only ReadLater and Ignore are clickable on a blank-slate story");
        buttons.Select(b => b.GetAttribute("aria-label")).Should().Equal(["Read It Later", "Ignored"]);
    }

    [Fact]
    public void Listing_IsFavoriteTrue_NoReadLaterOrIgnoreButtons()
    {
        var state = UserStoryInteractionStateDto.AllFalse(2) with { IsFavorite = true };
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 2)
            .Add(c => c.State, state)
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Listing));

        // Story is not blank-slate (IsFavorite=true); ReadLater and Ignore are hidden unless active.
        cut.FindAll("button[aria-label]").Should().BeEmpty(
            "ReadLater and Ignore must hide when story is not blank-slate and neither is active");
    }

    [Fact]
    public void Listing_IsFavoriteTrue_FavoriteShownAsSpan()
    {
        var state = UserStoryInteractionStateDto.AllFalse(2) with { IsFavorite = true };
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 2)
            .Add(c => c.State, state)
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Listing));

        // Favorite is active and read-only in listing context → rendered as <span>.
        cut.Find("span[aria-label='Favorite']").Should().NotBeNull(
            "active read-only buttons render as <span> via the leaf rule");
    }

    [Fact]
    public void Listing_IsReadLaterTrue_ReadLaterActiveAndIgnoreStillShown()
    {
        var state = UserStoryInteractionStateDto.AllFalse(2) with { IsReadItLater = true };
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 2)
            .Add(c => c.State, state)
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Listing));

        // ReadLater is active → aria-pressed present.
        IElement readLater = cut.Find("button[aria-label='Read It Later']");
        readLater.HasAttribute("aria-pressed").Should().BeTrue(
            "IsReadItLater=true → ReadLater button should have aria-pressed present");

        // IsReadItLater=true does NOT break blank-slate (blank-slate only checks
        // Fav/HiddenFav/Follow/Complete/ActivelyReading). Ignore is still shown (blank-slate=true).
        cut.FindAll("button[aria-label='Ignored']").Count.Should().Be(1,
            "Ignore is still shown because IsReadItLater alone does not break blank-slate");
    }

    [Fact]
    public void Listing_IsCompletedTrue_ReadLaterAndIgnoreHidden()
    {
        var state = UserStoryInteractionStateDto.AllFalse(2) with { IsCompleted = true };
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 2)
            .Add(c => c.State, state)
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Listing));

        // IsCompleted=true → not blank-slate → ReadLater and Ignore hidden.
        cut.FindAll("button[aria-label]").Should().BeEmpty();
        // Complete is active → rendered as read-only <span>.
        cut.Find("span[aria-label='Completed']").Should().NotBeNull();
    }

    // ── IsOwnStory ───────────────────────────────────────────────────────────────

    [Fact]
    public void IsOwnStory_True_RendersEditLinkAndNoButtons()
    {
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 7)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(7))
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail)
            .Add(c => c.IsOwnStory, true));

        cut.Find("a").GetAttribute("href").Should().Contain("/story/7/edit");
        cut.FindAll("button").Should().BeEmpty("own story shows the edit link, not interaction buttons");
        cut.FindAll("span[aria-label]").Should().BeEmpty();
    }

    // ── Optimistic toggle ────────────────────────────────────────────────────────

    [Fact]
    public async Task Detail_ClickFavorite_ImmediatelyAddsAriaPressed_BeforeDebounce()
    {
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 3)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(3))
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail));

        // Blazor omits aria-pressed when false, so initially the attribute is absent.
        cut.Find("button[aria-label='Favorite']").HasAttribute("aria-pressed").Should().BeFalse();

        await cut.Find("button[aria-label='Favorite']")
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        // Optimistic update fires before the 2-second debounce; re-render reflects the toggle.
        cut.Find("button[aria-label='Favorite']").HasAttribute("aria-pressed").Should().BeTrue(
            "the panel applies the toggle optimistically via StateHasChanged() before debounce fires");
    }

    [Fact]
    public async Task Detail_ClickFavoriteOff_RemovesAriaPressed()
    {
        var state = UserStoryInteractionStateDto.AllFalse(3) with { IsFavorite = true };
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 3)
            .Add(c => c.State, state)
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail));

        // Initially active (aria-pressed present).
        cut.Find("button[aria-label='Favorite']").HasAttribute("aria-pressed").Should().BeTrue();

        await cut.Find("button[aria-label='Favorite']")
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        // After toggle off, attribute is removed.
        cut.Find("button[aria-label='Favorite']").HasAttribute("aria-pressed").Should().BeFalse();
    }

    [Fact]
    public async Task Listing_ClickReadLater_FlipsAndBecomesActive()
    {
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 4)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(4))
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Listing));

        cut.Find("button[aria-label='Read It Later']").HasAttribute("aria-pressed").Should().BeFalse();

        await cut.Find("button[aria-label='Read It Later']")
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        cut.Find("button[aria-label='Read It Later']").HasAttribute("aria-pressed").Should().BeTrue(
            "clicking ReadLater optimistically toggles it active before debounce fires");
    }

    // The browser of a circuit shows a button as it was until it has the first press's answer.
    [Fact]
    public async Task Detail_AButtonPressedAgainAsItWasDrawn_StaysOn()
    {
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 3)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(3))
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail));
        Func<Task> press = cut.Find("button[aria-label='Favorite']").AsDrawn();

        _ = press();
        _ = press();

        IsPressed(cut, "Favorite").Should().BeTrue();
        await this.LeaveAsync();
        _fakeService.SetStateCalls.Should().ContainSingle().Which.Update.Should().Be(new UserStoryInteractionStateUpdate(IsFavorite: true));
    }

    // Turned off, Read It Later goes from the card of a story that is marked otherwise, and Ignored moves up to its place.
    [Fact]
    public async Task Listing_AReadItLaterPressedAgainAsItWasDrawn_LeavesTheNextButtonAlone()
    {
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 3)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(3) with { IsCompleted = true, IsReadItLater = true, IsIgnored = true })
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Listing));
        Func<Task> press = cut.Find("button[aria-label='Read It Later']").AsDrawn();

        _ = press();
        cut.FindAll("button").Should().ContainSingle("Read It Later is gone");
        _ = press();

        IsPressed(cut, "Ignored").Should().BeTrue();
        await this.LeaveAsync();
        _fakeService.SetStateCalls.Should().ContainSingle().Which.Update.Should().Be(new UserStoryInteractionStateUpdate(IsReadItLater: false));
    }

    // ── Adopting a changed State (WU-InertFeatures) ───

    [Fact]
    public void Idle_AdoptsAChangedStateParameter()
    {
        // A recommendation card beside this panel saved the story for later (owner ruling); the
        // host re-read the state and passes it down.
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 5)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(5))
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail));

        cut.Render(p => p.Add(c => c.State, UserStoryInteractionStateDto.AllFalse(5) with { IsReadItLater = true }));

        cut.Find("button[aria-label='Read It Later']").HasAttribute("aria-pressed").Should().BeTrue(
            "an idle panel adopts the parent's changed state");
    }

    [Fact]
    public async Task Idle_AfterAFlushedToggle_IgnoresAnUnchangedStateParameter()
    {
        UserStoryInteractionStateDto initial = UserStoryInteractionStateDto.AllFalse(5);
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 5)
            .Add(c => c.State, initial)
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail));

        // The toggle's handler runs through its debounce and flush.
        await cut.Find("button[aria-label='Favorite']")
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        _fakeService.SetStateCalls.Should().ContainSingle();

        // A parent re-render with the SAME (now stale) value must not revert the flushed toggle.
        cut.Render(p => p.Add(c => c.State, initial));

        cut.Find("button[aria-label='Favorite']").HasAttribute("aria-pressed").Should().BeTrue();
    }

    [Fact]
    public async Task PendingToggle_StaysOnTopOfAChangedStateParameter_AndIsFlushedAlone()
    {
        // The card's save can also land inside this panel's debounce window.
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 5)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(5))
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail));

        Task pending = Task.CompletedTask;
        await cut.InvokeAsync(() => // one turn of the dispatcher, whose end the flush waits for
        {
            pending = ClickAsync(cut, "Favorite");

            cut.Render(p => p.Add(c => c.State, UserStoryInteractionStateDto.AllFalse(5) with { IsReadItLater = true }));

            IsPressed(cut, "Favorite").Should().BeTrue("the user's in-flight toggle wins over an incoming state while its flush is pending");
            IsPressed(cut, "Read It Later").Should().BeTrue();
        });

        await pending;
        _fakeService.SetStateCalls.Should().ContainSingle().Which.Update.Should().Be(
            new UserStoryInteractionStateUpdate(IsFavorite: true), "this panel's copy of any other bit may be old");
    }

    // ── Reporting an accepted flush to the host (WU-InertFeatures review fixes) ──

    [Fact]
    public async Task AcceptedFlush_RaisesOnStateSaved_WithTheBitsItWrote()
    {
        // The host's copy feeds other UI from the same bits (a recommendation card's "Saved for later");
        // without this report a Read It Later cleared here left that card disabled.
        UserStoryInteractionStateDto? reported = null;
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 5)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(5) with { IsReadItLater = true, IsFavorite = true })
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail)
            .Add(c => c.OnStateSaved, Microsoft.AspNetCore.Components.EventCallback.Factory
                .Create<UserStoryInteractionStateDto>(this, s => reported = s)));

        await cut.Find("button[aria-label='Read It Later']")
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        reported.Should().Be(UserStoryInteractionStateDto.AllFalse(5) with { IsFavorite = true });
    }

    [Fact]
    public async Task RefusedFlush_ReportsNothing()
    {
        _fakeService.SetStateThrows = new KeyNotFoundException();
        bool reported = false;
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 5)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(5))
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail)
            .Add(c => c.OnStateSaved, Microsoft.AspNetCore.Components.EventCallback.Factory
                .Create<UserStoryInteractionStateDto>(this, _ => reported = true)));

        await cut.Find("button[aria-label='Following']")
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        reported.Should().BeFalse("the server kept its old state, which the host already holds");
    }

    // ── A refused flush (WU-AccessGateSweep2 browser pass) ──────────────────────

    [Fact]
    public async Task RefusedFlush_RollsBackAndShowsTheRefusalInline()
    {
        // The story was hidden after the page loaded (a raise stays guarded — owner ruling), so
        // the server refuses with 404 → KeyNotFoundException. Before the fix the exception escaped
        // the handler and the page error boundary replaced the whole story page.
        _fakeService.SetStateThrows = new KeyNotFoundException();
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 7)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(7))
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail));

        Func<Task> click = () => cut.Find("button[aria-label='Following']")
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        await click.Should().NotThrowAsync("a refusal is shown, never rethrown into the error boundary");

        cut.Find("button[aria-label='Following']").HasAttribute("aria-pressed").Should().BeFalse(
            "the optimistic raise rolls back to the last state the server accepted");
        cut.Find("[role=alert]").TextContent.Should().Contain(ExceptionPresenter.NotFoundMessage);
    }

    [Fact]
    public async Task RefusedFlush_KeepsEarlierAcceptedToggles_AndTheNextToggleClearsTheError()
    {
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 7)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(7))
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail));

        // Accepted: Favorite on.
        await cut.Find("button[aria-label='Favorite']")
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        // Refused: Following on.
        _fakeService.SetStateThrows = new KeyNotFoundException();
        await cut.Find("button[aria-label='Following']")
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        cut.Find("button[aria-label='Favorite']").HasAttribute("aria-pressed").Should().BeTrue(
            "the rollback target is the last accepted state, not the page-load state");
        cut.Find("button[aria-label='Following']").HasAttribute("aria-pressed").Should().BeFalse();
        cut.FindAll("[role=alert]").Should().ContainSingle();

        // The next toggle starts clean.
        _fakeService.SetStateThrows = null;
        await cut.Find("button[aria-label='Favorite']")
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    // ── A toggle made while the one before it is being saved ────────────────────

    /// <summary>A save accepted after a newer click was dropped, so that click's refusal went back to before
    /// both.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the first answer comes only once the second toggle's debounce has run out
    public async Task ASavedToggle_SurvivesTheRefusalOfTheNextOne(bool firstAnswerIsSlow)
    {
        TaskCompletionSource firstWrite = new(), secondWrite = new();
        _fakeService.SetStateWrites.Enqueue(firstWrite.Task);
        _fakeService.SetStateWrites.Enqueue(secondWrite.Task);
        UserStoryInteractionStateDto favorited = UserStoryInteractionStateDto.AllFalse(7) with { IsFavorite = true };
        List<UserStoryInteractionStateDto> reported = [];
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 7)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(7))
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail)
            .Add(c => c.OnStateSaved, Microsoft.AspNetCore.Components.EventCallback.Factory
                .Create<UserStoryInteractionStateDto>(this, reported.Add)));

        Task first = ClickAsync(cut, "Favorite");
        WaitForFlushes(1);
        Task second = ClickAsync(cut, "Following");
        if (firstAnswerIsSlow)
        {
            await Task.Delay(UserStoryInteractionConstants.UserStoryInteractionDebounceMs + 500);
            _fakeService.SetStateCalls.Should().ContainSingle("a flush waits to know the outcome of the one before it");
        }
        firstWrite.SetResult();
        await first;
        reported.Should().Equal([favorited], "the host keeps its copy from every accepted flush");
        IsPressed(cut, "Following").Should().BeTrue("the newer toggle is still pending");

        WaitForFlushes(2);
        secondWrite.SetException(new KeyNotFoundException());
        await second;
        IsPressed(cut, "Favorite").Should().BeTrue("the server saved it");
        IsPressed(cut, "Following").Should().BeFalse();
        reported.Should().Equal(favorited);

        await ClickAsync(cut, "Completed");
        _fakeService.SetStateCalls[^1].Update.Should().Be(new UserStoryInteractionStateUpdate(IsCompleted: true),
            "neither the saved toggle nor the refused one is sent again");
    }

    [Fact]
    public async Task ARefusedToggle_SavedWithTheNextOne_LeavesNoMessage()
    {
        TaskCompletionSource firstWrite = new();
        _fakeService.SetStateWrites.Enqueue(firstWrite.Task);
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 7)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(7))
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail));

        Task first = ClickAsync(cut, "Favorite"), second = Task.CompletedTask;
        WaitForFlushes(1);
        await cut.InvokeAsync(() => // one turn of the dispatcher, whose end the second toggle's flush waits for
        {
            second = ClickAsync(cut, "Following");
            firstWrite.SetException(new SessionExpiredException());
            cut.FindAll("[role=alert]").Should().ContainSingle("the server has not saved the first toggle");
        });
        await first;

        await second;
        _fakeService.SetStateCalls[^1].Update.Should().Be(new UserStoryInteractionStateUpdate(IsFavorite: true, IsFollowed: true));
        IsPressed(cut, "Favorite").Should().BeTrue();
        IsPressed(cut, "Following").Should().BeTrue();
        cut.FindAll("[role=alert]").Should().BeEmpty("the second save carried the refused toggle too");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARefusedToggle_SavedByAnotherControl_LeavesNoMessage(bool refusedFirst)
    {
        TaskCompletionSource write = new();
        _fakeService.SetStateWrites.Enqueue(write.Task);
        UserStoryInteractionStateDto unmarked = UserStoryInteractionStateDto.AllFalse(7);
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 7)
            .Add(c => c.State, unmarked)
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail));
        Task click = ClickAsync(cut, "Read It Later");
        WaitForFlushes(1);

        if (refusedFirst)
        {
            write.SetException(new SessionExpiredException());
            await click;
            cut.Render(p => p.Add(c => c.State, unmarked with { IsFavorite = true }));
            cut.FindAll("[role=alert]").Should().ContainSingle("the story is still not saved");
        }
        cut.Render(p => p.Add(c => c.State, unmarked with { IsReadItLater = true })); // a recommendation card saved the story
        if (!refusedFirst)
        {
            write.SetException(new SessionExpiredException());
            await click;
        }

        IsPressed(cut, "Read It Later").Should().BeTrue();
        cut.FindAll("[role=alert]").Should().BeEmpty();
    }

    [Fact]
    public async Task ASavedToggle_IsNoLongerOnTopOfTheStateTheHostPassesNext()
    {
        // Read It Later is cleared here, the save re-enables a recommendation card's button, and the card saves the
        // story again while a newer toggle is still pending in this panel.
        TaskCompletionSource firstWrite = new();
        _fakeService.SetStateWrites.Enqueue(firstWrite.Task);
        UserStoryInteractionStateDto forLater = UserStoryInteractionStateDto.AllFalse(7) with { IsReadItLater = true };
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 7)
            .Add(c => c.State, forLater)
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail));
        Task first = ClickAsync(cut, "Read It Later");
        WaitForFlushes(1);
        Task second = ClickAsync(cut, "Following");
        firstWrite.SetResult();
        await first;

        cut.Render(p => p.Add(c => c.State, UserStoryInteractionStateDto.AllFalse(7))); // the host's copy of the save
        cut.Render(p => p.Add(c => c.State, forLater));
        IsPressed(cut, "Read It Later").Should().BeTrue();

        await second;
        _fakeService.SetStateCalls[^1].Update.Should().Be(new UserStoryInteractionStateUpdate(IsFollowed: true),
            "a false Read It Later would clear the card's save and its attribution");
    }

    [Fact]
    public async Task AStatePassedWhileAFlushIsInFlight_OutlivesItsAcceptance()
    {
        TaskCompletionSource write = new();
        _fakeService.SetStateWrites.Enqueue(write.Task);
        UserStoryInteractionStateDto forLater = UserStoryInteractionStateDto.AllFalse(7) with { IsReadItLater = true };
        List<UserStoryInteractionStateDto> reported = [];
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 7)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(7))
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail)
            .Add(c => c.OnStateSaved, Microsoft.AspNetCore.Components.EventCallback.Factory
                .Create<UserStoryInteractionStateDto>(this, reported.Add)));
        Task click = ClickAsync(cut, "Favorite");
        WaitForFlushes(1);

        cut.Render(p => p.Add(c => c.State, forLater)); // a recommendation card saved the story
        write.SetResult();
        await click;

        IsPressed(cut, "Favorite").Should().BeTrue();
        IsPressed(cut, "Read It Later").Should().BeTrue();
        reported.Should().Equal([forLater with { IsFavorite = true }], "the host's copy must not lose the card's save");
    }

    [Fact]
    public async Task RefusedFlush_RollsBackToAStateTheHostPassedMeanwhile()
    {
        // A recommendation card saved the story for later while this toggle was pending.
        _fakeService.SetStateThrows = new KeyNotFoundException();
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 7)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(7))
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail));

        Task pending = ClickAsync(cut, "Following");
        cut.Render(p => p.Add(c => c.State, UserStoryInteractionStateDto.AllFalse(7) with { IsReadItLater = true }));
        await pending;

        IsPressed(cut, "Following").Should().BeFalse();
        IsPressed(cut, "Read It Later").Should().BeTrue("the card saved it");
    }

    [Fact]
    public async Task Disposal_FlushesAPendingToggle_OnlyAfterTheFlushInFlight()
    {
        TaskCompletionSource firstWrite = new();
        _fakeService.SetStateWrites.Enqueue(firstWrite.Task);
        List<UserStoryInteractionStateDto> reported = [];
        IRenderedComponent<UserStoryInteractionPanel> cut = Render<UserStoryInteractionPanel>(p => p
            .Add(c => c.StoryId, 7)
            .Add(c => c.State, UserStoryInteractionStateDto.AllFalse(7))
            .Add(c => c.Context, UserStoryInteractionDisplayContext.Detail)
            .Add(c => c.OnStateSaved, Microsoft.AspNetCore.Components.EventCallback.Factory
                .Create<UserStoryInteractionStateDto>(this, reported.Add)));
        _ = ClickAsync(cut, "Favorite");
        WaitForFlushes(1);
        _ = ClickAsync(cut, "Following");

        Task disposed = this.LeaveAsync();
        _fakeService.SetStateCalls.Should().ContainSingle("sent together, the older write could land last and undo the newer");
        firstWrite.SetResult();
        await disposed;

        WaitForFlushes(2);
        _fakeService.SetStateCalls[^1].Update.Should().Be(new UserStoryInteractionStateUpdate(IsFollowed: true));
        reported[^1].Should().Be(UserStoryInteractionStateDto.AllFalse(7) with { IsFavorite = true, IsFollowed = true },
            "a host that outlives the panel may show the story again");
    }

    private static Task ClickAsync(IRenderedComponent<UserStoryInteractionPanel> cut, string label) =>
        cut.Find($"button[aria-label='{label}']").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

    private static bool IsPressed(IRenderedComponent<UserStoryInteractionPanel> cut, string label) =>
        cut.Find($"button[aria-label='{label}']").HasAttribute("aria-pressed");

    // A flush renders nothing when it starts, so there is no render for bUnit's own waits to check on.
    private void WaitForFlushes(int count) =>
        SpinWait.SpinUntil(() => _fakeService.SetStateCalls.Count >= count, BunitContext.DefaultWaitTimeout)
            .Should().BeTrue("flush {0} is sent", count);
}
