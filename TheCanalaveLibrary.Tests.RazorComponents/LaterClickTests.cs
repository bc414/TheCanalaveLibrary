using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.LateAnswerTests;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// An answer that comes after the next click undoes nothing that click did: of two reads of one list, count or status
/// the later one asked for stays shown; an accepted save closes or clears only the box it was made from, never what was
/// opened, typed or picked in it since; and a refusal never shows in a box or under a tab opened since. Each case holds
/// one answer back at the <see cref="AnswerDesk"/> and gives it out last. The moves from one entity to another, and
/// the reads whose answers differ by what they are asked for, are <see cref="LateAnswerTests"/>'.
/// Tier: RazorComponents (bUnit).
/// </summary>
public class LaterClickTests
{
    private static Action<IRenderedComponent<DynamicComponent>> Click(string selector) => cut => cut.Find(selector).Click();
    private static Action<IRenderedComponent<DynamicComponent>> Type(string selector, string text) => cut => cut.Find(selector).Input(text);
    private static Action<IRenderedComponent<DynamicComponent>> Change(string selector, string value) => cut => cut.Find(selector).Change(value);

    private static Action<IRenderedComponent<DynamicComponent>> Choose(string select, int nth) => cut =>
        cut.Find(select).Change(cut.Find(select).QuerySelectorAll("option")[nth].GetAttribute("value"));

    private static Action<IRenderedComponent<DynamicComponent>> InTurn(params Action<IRenderedComponent<DynamicComponent>>[] acts) => cut =>
    {
        foreach (Action<IRenderedComponent<DynamicComponent>> act in acts) act(cut);
    };

    private static Action<IRenderedComponent<DynamicComponent>> SaveTag(string name) => Raise<TagEditorForm>(f =>
        f.OnSave.InvokeAsync(new TagEditorFormResult { TagName = name, TagTypeId = TagTypeEnum.Character }));

    private static Action<IRenderedComponent<DynamicComponent>> SaveNewTag(string name) => InTurn(Press("+ New Tag"), SaveTag(name));

    private static Func<IRenderedComponent<DynamicComponent>, string?> Value(string selector) => cut =>
        cut.FindAll(selector).FirstOrDefault()?.GetAttribute("value");

    private static Func<IRenderedComponent<DynamicComponent>, string?> Text(string selector) => cut =>
        cut.FindAll(selector).FirstOrDefault()?.TextContent;

    // The component's one box.
    private static void Tick(IRenderedComponent<DynamicComponent> cut) => cut.Find("input[type=checkbox]").Change(true);
    private static string? Ticked(IRenderedComponent<DynamicComponent> cut) => cut.Find("input[type=checkbox]").HasAttribute("checked") ? "ticked" : null;

    // ── Two reads of one thing ──────────────────────────────────────────────────────

    /// <param name="Newer">What the server holds by the second read.</param>
    public sealed record Reread(Type Component, Route Parameters, string Method, object Newer,
        Action<IRenderedComponent<DynamicComponent>> First, Action<IRenderedComponent<DynamicComponent>> Second)
    {
        public override string ToString() => Component.Name;
    }

    public static TheoryData<Reread> Rereads()
    {
        Route story = new() { ["StoryId"] = 7 };
        Action<IRenderedComponent<DynamicComponent>> visit(string page) => cut =>
            cut.Services.GetRequiredService<NavigationManager>().NavigateTo(page);
        // As the page asks for one after an import, and the panel after a delete that was sent before it.
        Action<IRenderedComponent<DynamicComponent>> reload = Raise<ChapterManagerPanel>(p => p.ReloadAsync());

        return
        [
            new(typeof(NotificationBell), [], "GetUnreadCountAsync", 0, visit("/groups"), visit("/series")),
            new(typeof(AccountStatusBanner), [], "GetMyAccountStatusAsync", new AccountStatusDto(AccountStatusEnum.Banned, null),
                visit("/groups"), visit("/series")),
            new(typeof(TagDirectoryPage), [], "GetTagDirectoryAsync", new List<TagDirectoryGroupDto>(), SaveNewTag("First"), SaveNewTag("Second")),
            new(typeof(ChapterManagerPanel), story, "GetChapterListAsync", Array.Empty<ChapterListEntryDto>(), reload, reload),
            new(typeof(StoryArcManagerPanel), story, "GetArcsForStoryAsync", Array.Empty<StoryArcDto>(), PressNth("Save", 0), PressNth("Save", 1)),
            new(typeof(AddToCustomListMenu), story, "GetMyListMembershipsAsync", new List<CustomListMembershipDto> { new(5, "The only list", true) },
                Click("[aria-label='Add to list']"), InTurn(Click("[aria-label='Add to list']"), Click("[aria-label='Add to list']"))),
            new(typeof(MessagesPage), [], "GetConversationsAsync", Array.Empty<ConversationSummaryDto>(),
                Press("Archived"), InTurn(Press("Inbox"), Press("Archived"))),
        ];
    }

    [Theory]
    [MemberData(nameof(Rereads), DisableDiscoveryEnumeration = true)]
    public async Task AnEarlierReadAnsweredLast_LeavesWhatTheLaterOneBrought(Reread reread)
    {
        foreach (Exception? fault in new Exception?[] { null, new InvalidOperationException("A fault.") })
        {
            await using AnswerDesk desk = new();
            desk.Answers["GetUnreadCountAsync"] = 4;
            IRenderedComponent<DynamicComponent> cut = desk.Open(reread.Component, reread.Parameters);
            await desk.SettleAsync();
            desk.HoldNext(reread.Method, fault);
            reread.First(cut);
            await desk.SettleAsync();
            desk.Held.Should().Be(reread.Method, "the first click asks for it");
            string before = AnswerDesk.Shows(cut);

            desk.Answers[reread.Method] = reread.Newer;
            reread.Second(cut);
            await desk.SettleAsync();
            string shown = AnswerDesk.Shows(cut);
            shown.Should().NotBe(before, "the later read brings something newer");
            await desk.ReleaseAsync();

            AnswerDesk.Shows(cut).Should().Be(shown, fault is null ? "it was asked for first" : "its fault goes with it");
        }
    }

    // The first list is gone when it is ticked, so the lists are read again; the second one's tick is saved while they are.
    [Fact]
    public async Task ATickSavedWhileTheListsAreReadAgain_Stays()
    {
        const string read = nameof(ICustomListReadService.GetMyListMembershipsAsync);
        await using AnswerDesk desk = new();
        desk.Answers[read] = new List<CustomListMembershipDto> { new(1, "Gone", false), new(2, "Kept", false) };
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(AddToCustomListMenu), new Route { ["StoryId"] = 7 });
        Click("[aria-label='Add to list']")(cut);
        await desk.SettleAsync();
        desk.RefuseNext(nameof(ICustomListWriteService.AddStoryAsync), new KeyNotFoundException());
        desk.HoldNext(read);
        Click("[aria-label='Toggle list Gone']")(cut);
        await desk.SettleAsync();
        desk.Held.Should().Be(read);
        Click("[aria-label='Toggle list Kept']")(cut);
        await desk.SettleAsync();
        cut.Find("[aria-label='Toggle list Kept']").TextContent.Should().Contain("✓");

        desk.Answers[read] = new List<CustomListMembershipDto> { new(2, "Kept", true) };
        await desk.ReleaseAsync();

        cut.Find("[aria-label='Toggle list Kept']").TextContent.Should().Contain("✓", "the answer was older than the tick");
        cut.FindAll("[aria-label='Toggle list Gone']").Should().BeEmpty();
    }

    // The comments are read again after a post; the like is accepted while they are.
    [Fact]
    public async Task ALikeSavedWhileTheCommentsAreReadAgain_Stays()
    {
        const string read = nameof(ICommentReadService.GetGroupCommentsAsync), unlike = "[aria-label='Unlike comment']";
        CommentPageDto page(bool liked) => new([new(1, null, 9, "Someone", null, "<p>Text</p>", DateTime.UtcNow, liked ? 1 : 0, false, liked, null)], 1);
        await using AnswerDesk desk = new();
        desk.Answers[read] = page(liked: false);
        desk.Answers[nameof(ICommentWriteService.SetLikeAsync)] = new LikeResultDto(1, true);
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CommentSection), new Route { ["GroupId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer });
        await desk.SettleAsync();
        desk.HoldNext(read);
        Raise<CommentEditor>(e => e.OnSave.InvokeAsync("<p>Posted</p>"))(cut);
        await desk.SettleAsync();
        desk.Held.Should().Be(read);
        Click("[aria-label='Like comment']")(cut);
        await desk.SettleAsync();
        cut.FindAll(unlike).Should().ContainSingle();

        desk.Answers[read] = page(liked: true);
        await desk.ReleaseAsync();

        cut.FindAll(unlike).Should().ContainSingle("the answer was older than the like");
    }

    // Each mark is refused, its chapter being gone, and has the chapters read again.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChaptersReadAgainAfterARefusedMark_AnsweredLast_LeaveWhatALaterReadBrought(bool fails)
    {
        const string read = nameof(IChapterReadService.GetChapterListAsync), mark = nameof(IChapterReadMarkWriteService.SetChapterReadAsync);
        ChapterListEntryDto chapter(int number) => new(number, number, $"Chapter {number}", 100, true, null, false, 0f, []);
        await using AnswerDesk desk = new();
        desk.Answers[read] = new[] { chapter(1), chapter(2), chapter(3) };
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(StoryPage), new Route { ["StoryId"] = 7 });
        await desk.SettleAsync();
        async Task markAsync(int nth)
        {
            desk.RefuseNext(mark, new KeyNotFoundException());
            cut.FindAll("[aria-label='Mark read or unread']")[nth].Click();
            await desk.SettleAsync();
        }
        desk.Answers[read] = new[] { chapter(1), chapter(2) };
        desk.HoldNext(read, fails ? new InvalidOperationException("A fault.") : null);
        await markAsync(2);
        desk.Held.Should().Be(read);
        desk.Answers[read] = new[] { chapter(1) };
        await markAsync(1);

        await desk.ReleaseAsync();

        cut.FindAll("[aria-label='Mark read or unread']").Should().ContainSingle("the other two chapters are gone");
        cut.Find("[role=alert]").TextContent.Trim().Should().Be(ExceptionPresenter.NotFoundMessage, "the chapters have been read again");
    }

    // A reply given up by the browser only once its conversation was left has the list read again after it.
    [Fact]
    public async Task AFailedListRead_LeavesTheConversationOpenedWithIt_OnceALaterReadHasBegun()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(MessagesPage), new Route { ["ConversationId"] = 6 });
        await desk.SettleAsync();
        EventCallback<string> replyInTheFirst = cut.FindComponent<MessageThread>().Instance.OnSendReply;
        desk.HoldNext(nameof(IMessagingWriteService.GetConversationsAsync), new InvalidOperationException("A fault."));
        AnswerDesk.Move(cut, new Route { ["ConversationId"] = 7 });
        await desk.SettleAsync();
        desk.Held.Should().NotBeNull();
        _ = cut.InvokeAsync(() => replyInTheFirst.InvokeAsync("<p>A reply</p>"));
        await desk.SettleAsync();

        await desk.ReleaseAsync(); // throws what reaches no catch

        cut.FindComponent<MessageThread>().Instance.Thread.Should().NotBeNull();
    }

    [Fact]
    public async Task ArchivedConversationsStillBeingRead_AreNotSaidToLoadOverTheInbox()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(MessagesPage), new Route());
        await desk.SettleAsync();
        desk.HoldNext(nameof(IMessagingWriteService.GetConversationsAsync));

        Press("Archived")(cut);
        cut.Markup.Should().Contain("Loading&hellip;");
        Press("Inbox")(cut);

        cut.Markup.Should().NotContain("Loading&hellip;");
        cut.FindComponents<ConversationListItem>().Should().NotBeEmpty();
    }

    /// <param name="Accepted">An action whose re-read is overtaken by that of <paramref name="Later"/>, which fails.</param>
    /// <param name="Refused">The write of <paramref name="Later"/> that is refused, null where it writes nothing.</param>
    public sealed record Overtaken(Type Component, string Read, Action<IRenderedComponent<DynamicComponent>> Accepted,
        Action<IRenderedComponent<DynamicComponent>> Later, string? Refused = null)
    {
        public override string ToString() => Component.Name;
    }

    public static TheoryData<Overtaken> OvertakenReloads() =>
    [
        new(typeof(TagDirectoryPage), "GetTagDirectoryAsync", SaveNewTag("First"),
            InTurn(Raise<TagDirectorySection>(s => s.OnEditTag.InvokeAsync(s.Group.Nodes[0].Tag)), SaveTag("Second")), "UpdateTagAsync"),
        // As the story editor asks for one after an import, and after a chapter's move.
        new(typeof(ChapterManagerPanel), "GetChapterListAsync", InTurn(Press("Delete"), Raise<ConfirmDialog>(d => d.OnConfirm.InvokeAsync())),
            Raise<ChapterManagerPanel>(p => p.ReloadAsync(confirmed: true))),
        new(typeof(StoryArcManagerPanel), "GetChapterListAsync", InTurn(Press("Delete"), Raise<ConfirmDialog>(d => d.OnConfirm.InvokeAsync())),
            Raise<StoryArcManagerPanel>(p => p.ReloadChaptersAsync(arcsShifted: false))),
    ];

    [Theory]
    [MemberData(nameof(OvertakenReloads), DisableDiscoveryEnumeration = true)]
    public async Task AnAcceptedAction_IsSaidToHaveGoneThrough_WhenALaterReloadFailsInItsReloadsPlace(Overtaken overtaken)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(overtaken.Component,
            overtaken.Component == typeof(TagDirectoryPage) ? new Route() : new Route { ["StoryId"] = 7 });
        await desk.SettleAsync();
        desk.HoldNext(overtaken.Read);
        overtaken.Accepted(cut);
        await desk.SettleAsync();
        desk.Held.Should().Be(overtaken.Read);

        desk.RefuseNext(overtaken.Refused ?? overtaken.Read, overtaken.Refused is null ? new SessionExpiredException() : new KeyNotFoundException());
        overtaken.Later(cut);
        if (overtaken.Refused is not null) desk.RefuseNext(overtaken.Read, new SessionExpiredException()); // the read after that refusal
        await desk.SettleAsync();
        await desk.ReleaseAsync();

        cut.FindAll("[role=alert]").Where(a => a.TextContent.Contains("Your action went through")).Should().ContainSingle()
            .Which.TextContent.Should().Contain("out of date").And.Contain(new SessionExpiredException().Message);
    }

    // ── An accepted save, and what was opened, typed or picked since ────────────────

    /// <param name="Kept">What the box holds, null or empty once it is closed or cleared.</param>
    public sealed record Save(string Name, Type Component, Route Parameters, string Write, Action<IRenderedComponent<DynamicComponent>> Act,
        Action<IRenderedComponent<DynamicComponent>> Since, Func<IRenderedComponent<DynamicComponent>, string?> Kept,
        Action<IRenderedComponent<DynamicComponent>>? Before = null)
    {
        public override string ToString() => $"{Component.Name} {Name}";
    }

    public static TheoryData<Save> Saves()
    {
        Route story = new() { ["StoryId"] = 7 };
        Route list = new() { ["ListId"] = 7 };
        Route chapter = new() { ["StoryId"] = 7, ["ChapterNumber"] = 1, ["VersionOrder"] = 1 };
        Route group = new() { ["GroupId"] = 7 };
        Route user = new() { ["UserId"] = 7 };
        const string newList = "[aria-label='New list name']", listName = "[aria-label='List name']", folder = "#new-folder-name",
            folderName = "input[aria-label^='Rename ']", note = "textarea[id^='revision-note']", reason = "#auto-approve-reason",
            picker = "[aria-labelledby='group-add-story-label'] input", selection = "input[type=text]";
        Action<IRenderedComponent<DynamicComponent>> import(int words) =>
            Raise<ChapterFileImport>(f => f.OnImported.InvokeAsync(new ImportedChapterDraft(null, "<p>Text.</p>", words, [])));
        Action<IRenderedComponent<DynamicComponent>> askRevision(int nth) =>
            RaiseNth<RecommendationCard>(nth, c => c.OnRequestRevision.InvokeAsync(c.Rec));
        Action<IRenderedComponent<DynamicComponent>> pickUser(int id, string name) =>
            Raise<UserPicker>(p => p.OnUserSelected.InvokeAsync(new(id, name, null, null, [])));
        Action<IRenderedComponent<DynamicComponent>> pickStory(int id, string title) =>
            Raise<StoryTitlePicker>(p => p.OnStorySelected.InvokeAsync(new(id, title, "author")));
        static string? besideChange(IRenderedComponent<DynamicComponent> cut) =>
            cut.FindAll("button").FirstOrDefault(b => b.TextContent.Trim() == "Change")?.PreviousElementSibling?.TextContent;
        Action<IRenderedComponent<DynamicComponent>> openRename(int nth) => InTurn(
            cut => cut.FindAll("button[aria-label='More actions']")[nth].Click(), Press("Rename / edit note"));

        Save renamedList = new("rename typed in", typeof(CustomListPage), list, "RenameListAsync",
            InTurn(Press("Rename"), Type(listName, "First"), Press("Save")), Type(listName, "Second"), Value(listName));
        Save revision = new("revision note typed in", typeof(RecommendationSection), AcceptedActionReloadTests.AuthorsRecs, "RequestRevisionAsync",
            InTurn(askRevision(0), Type(note, "First"), Press("Send revision request")), Type(note, "Second"), Value(note),
            AcceptedActionReloadTests.Cards(RecommendationStatusEnum.Approved));
        Save autoApprove = new("auto-approve reason typed in", typeof(ModUsersPage), user, "SetCanAutoApproveAsync",
            InTurn(Press("Restore auto-approve"), Change(reason, "First"), Press("Confirm")), Change(reason, "Second"), Value(reason));
        Save addedStory = new("story picker typed in", typeof(GroupPage), group, "AddStoryAsync",
            InTurn(Press("+ Add Story"), pickStory(1, "First")), Type(picker, "Second"), cut => cut.FindAll(picker).FirstOrDefault()?.GetAttribute("placeholder"));
        Save applied = new("rename opened", typeof(SavedTagSelectionLoadFlyout), [], "GetSelectionDetailAsync",
            PressNth("Apply", 0), InTurn(openRename(1), Type(selection, "Second")), Value(selection), Press("Load saved"));

        return
        [
            new("name typed", typeof(MyListsPage), [], "CreateListAsync",
                InTurn(Type(newList, "First"), Click("[aria-label='Create list']")), Type(newList, "Second"), Value(newList)),
            new("Public ticked", typeof(MyListsPage), [], "CreateListAsync",
                InTurn(Type(newList, "First"), Click("[aria-label='Create list']")), Tick, Ticked),
            new("spoiler ticked", typeof(CommentSection), new() { ["ChapterId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer }, "PostChapterCommentAsync",
                Raise<CommentEditor>(e => e.OnSave.InvokeAsync("<p>First</p>")), Tick, Ticked),
            new("name typed", typeof(AddToCustomListMenu), story, "CreateListAsync",
                InTurn(Click("[aria-label='New list']"), Type(newList, "First"), Click("[aria-label='Create list and add story']")),
                Type(newList, "Second"), Value(newList), Click("[aria-label='Add to list']")),
            renamedList,
            renamedList with { Name = "rename opened anew", Since = InTurn(Press("Cancel"), Press("Rename")) },
            new("file imported", typeof(ChapterEditorPage), chapter, "AddAlternateVersionAsync", Press("Add as new version"), import(20),
                cut => Regex.Match(cut.Markup, @"Imported \d+ words").Value, import(10)),
            revision,
            revision with { Name = "revision note opened anew", Since = InTurn(Press("Cancel"), askRevision(0), Type(note, "Second")) },
            revision with { Name = "revision note opened for another", Since = InTurn(askRevision(1), Type(note, "Second")) },
            autoApprove,
            autoApprove with { Name = "auto-approve opened anew", Since = InTurn(Press("Restore auto-approve"), Change(reason, "Second")) },
            new("user picked", typeof(MyAcknowledgmentsPage), [], "RequestAcknowledgmentAsync",
                InTurn(Choose("#ack-story", 1), Choose("#ack-role", 1), pickUser(41, "First"), Press("Send Credit")),
                InTurn(Press("Change"), pickUser(42, "Second")), Text("[aria-labelledby='ack-credit-label'] span.flex-1")),
            new("story picked", typeof(MyStoryLineagesPage), [], "RequestLineageAsync",
                InTurn(Choose("#lineage-source-story", 1), Choose("#lineage-type", 1), pickStory(41, "First"), Press("Request Link")),
                InTurn(Press("Change"), pickStory(42, "Second")), Text("[aria-labelledby='lineage-target-story-label'] span.flex-1")),
            addedStory,
            addedStory with { Name = "story picker opened anew", Since = InTurn(Press("Cancel"), Press("+ Add Story")) },
            new("folder name typed", typeof(GroupFolderManagementPage), group, "CreateFolderAsync",
                InTurn(Type(folder, "First"), Press("Create Folder")), Type(folder, "Second"), Value(folder)),
            new("folder rename typed in", typeof(GroupFolderManagementPage), group, "RenameFolderAsync",
                InTurn(Press("Rename"), Type(folderName, "First"), Press("Save")), Type(folderName, "Second"), Value(folderName)),
            new("story picked", typeof(SeriesCreateEditPage), new() { ["SeriesId"] = 7 }, "AddStoryAsync",
                InTurn(Choose("#series-add-story", 1), Press("Add")), Choose("#series-add-story", 2), Value("#series-add-story")),
            // Change is still there to be pressed until a circuit's browser has the button disabled.
            new("recipient picked", typeof(ModSpotlightPage), [], "GrantSlotAsync", InTurn(pickUser(41, "First"), Press("Grant slot")),
                InTurn(SecondPressTests.AsStillEnabled, Press("Change"), pickUser(42, "Second")), besideChange),
            new("Mature ticked", typeof(ModSpotlightPage), [], "GrantSlotAsync", InTurn(pickUser(41, "First"), Press("Grant slot")), Tick, Ticked),
            new("story picked", typeof(SpotlightRedemptionPage), [], "RedeemSlotAsync",
                InTurn(pickStory(41, "First"), cut => cut.Find("input[name='spotlight-block']").Change(true), Press("Book the spotlight")),
                InTurn(SecondPressTests.AsStillEnabled, Press("Change"), pickStory(42, "Second")), besideChange),
            applied,
            applied with { Name = "opened anew", Since = InTurn(Press("Close"), Press("Load saved")), Kept = cut => cut.FindAll("input[type=search]").FirstOrDefault()?.GetAttribute("placeholder") },
        ];
    }

    [Theory]
    [MemberData(nameof(Saves), DisableDiscoveryEnumeration = true)]
    public async Task AnAcceptedSave_ClosesOrClearsItsOwnBox_AndLeavesWhatWasDoneInItSince(Save save)
    {
        async Task<(string? Since, string? AtLast)> keepsAsync(bool goesOn)
        {
            await using AnswerDesk desk = new();
            IRenderedComponent<DynamicComponent> cut = desk.Open(save.Component, save.Parameters);
            await desk.SettleAsync();
            save.Before?.Invoke(cut);
            await desk.SettleAsync();
            desk.HoldNext(save.Write);
            save.Act(cut);
            await desk.SettleAsync();
            desk.Held.Should().Be(save.Write, "the click asks for it");
            if (goesOn) save.Since(cut);
            await desk.SettleAsync();
            string? since = save.Kept(cut);
            await desk.ReleaseAsync();
            return (since, save.Kept(cut));
        }

        (await keepsAsync(goesOn: false)).AtLast.Should().BeNullOrEmpty("the save was the box's own");
        (string? since, string? atLast) = await keepsAsync(goesOn: true);
        since.Should().NotBeNullOrEmpty();
        atLast.Should().Be(since);
    }

    [Fact]
    public async Task ThePublicTick_GoesWithTheListItWasPutFor_ThoughTheNextOnesNameIsTypedByThen()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(MyListsPage), new Route());
        await desk.SettleAsync();
        Type("[aria-label='New list name']", "First")(cut);
        Tick(cut);
        desk.HoldNext(nameof(ICustomListWriteService.CreateListAsync));
        Click("[aria-label='Create list']")(cut);
        Type("[aria-label='New list name']", "Second")(cut);

        await desk.ReleaseAsync();

        desk.Calls.Should().Contain("CreateListAsync(First, True)");
        cut.Find("[aria-label='New list name']").GetAttribute("value").Should().Be("Second");
        Ticked(cut).Should().BeNull("a new list is private unless it is asked to be public");
    }

    [Fact]
    public async Task AWeekPickedWhileASpotlightIsBooked_IsTheNextSlots()
    {
        static SpotlightBlockDto weekOf(DateTime start) => new(start, start.AddDays(7), 0, 3);
        const string week = "input[name='spotlight-block']";
        await using AnswerDesk desk = new();
        desk.Answers["GetBlockAvailabilityAsync"] = new[] { weekOf(new(2026, 7, 6)), weekOf(new(2026, 7, 13)) };
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SpotlightRedemptionPage), new Route());
        await desk.SettleAsync();
        void pickAStory() => Raise<StoryTitlePicker>(p => p.OnStorySelected.InvokeAsync(new(41, "A story", "author")))(cut);
        pickAStory();
        cut.FindAll(week)[0].Change(true);
        desk.HoldNext(nameof(ISpotlightWriteService.RedeemSlotAsync));
        Press("Book the spotlight")(cut);
        cut.FindAll(week)[1].Change(true);

        await desk.ReleaseAsync();
        pickAStory();

        cut.FindAll(week).Select(w => w.HasAttribute("checked")).Should().Equal(false, true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatIsChangedInAPoll_WhileItsVoteIsOnItsWay_IsStillToBeSent(bool retract)
    {
        PollDto poll(params int[] voted) => new(7, "Favorite region", null, DateTime.UtcNow.AddDays(-1), null, AllowMultiple: true,
            PollResultsVisibility.Always, PollAnonymityMode.VoterChoice, 1, "author", false, 3, PollStatus.Open, true, true, voted, false, 1,
            [new(70, "Sinnoh", 0, 1, []), new(71, "Johto", 1, 0, []), new(72, "Kanto", 2, 0, [])]);
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(PollView),
            new Route { ["Poll"] = retract ? poll(70) : poll(), ["CurrentUserId"] = AnswerDesk.Viewer });
        bool[] ticks() => [.. cut.FindAll("input[type=checkbox]").Select(b => b.HasAttribute("checked"))]; // the last hides the name
        void tick(int nth, bool on = true) => cut.FindAll("input[type=checkbox]")[nth].Change(on);
        desk.Answers["VoteAsync"] = retract ? poll() : poll(70);
        if (!retract) tick(0);
        desk.HoldNext("VoteAsync");
        Press(retract ? "Retract vote" : "Vote")(cut);
        if (!retract)
        {
            tick(2);
            tick(3);
        }

        await desk.ReleaseAsync();

        ticks().Should().Equal(retract ? [false, false, false, false] : [true, false, true, true]);
        if (retract) return;
        Press("Update vote")(cut);
        await desk.SettleAsync();
        desk.Arguments.OfType<int[]>().Last().Should().BeEquivalentTo([70, 72]);
        desk.Calls.Last(c => c.StartsWith("VoteAsync")).Should().EndWith("True, VoterChoice)");
    }

    // ── A refusal answered once its box or its tab was left ─────────────────────────

    [Fact]
    public async Task ARefusedApproval_WaitsUnderItsOwnTab()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModSubmissionsPage), new Route());
        await desk.SettleAsync();
        desk.HoldNext(nameof(IModerationWriteService.ApproveStoryAsync), new ModerationValidationException(["Already handled."]));
        Press("Approve")(cut);
        Press("Imports")(cut);
        await desk.ReleaseAsync();
        cut.Markup.Should().NotContain("Already handled.", "it is about no row of this tab");

        Press("Approve")(cut);
        await desk.SettleAsync();
        Press("Stories")(cut);
        cut.Find("[role=alert]").TextContent.Should().Contain("Already handled.", "an action on the other tab says nothing of it");
        Press("Imports")(cut);
        Press("Stories")(cut);
        cut.Markup.Should().NotContain("Already handled.", "it has been seen");
    }

    [Fact]
    public async Task ARefusedRevisionRequest_IsNotSaidToBeTheOneOpenedSince()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(RecommendationSection), AcceptedActionReloadTests.AuthorsRecs);
        await desk.SettleAsync();
        AcceptedActionReloadTests.Cards(RecommendationStatusEnum.Approved)(cut);
        Action<IRenderedComponent<DynamicComponent>> ask = Raise<RecommendationCard>(c => c.OnRequestRevision.InvokeAsync(c.Rec));
        InTurn(ask, Type("textarea", "First"))(cut);
        desk.HoldNext(nameof(IRecommendationWriteService.RequestRevisionAsync), new SessionExpiredException());
        InTurn(Press("Send revision request"), Press("Cancel"), ask, Type("textarea", "Second"))(cut);

        await desk.ReleaseAsync();

        cut.Find("[role=alert]").TextContent.Should().Contain("Your revision request was not sent.");
        cut.FindAll("[role=dialog] p").Should().Contain(p => p.TextContent == "First", "its note is given back");
        cut.Find("textarea").GetAttribute("value").Should().Be("Second");
    }

    // The panel goes with the recommendation, and what was typed there while the request was on its way with it.
    [Theory]
    [InlineData(false, "First, and more")]
    [InlineData(true, "First\n\nFirst, and more")]
    public async Task ARevisionRequestRefusedSinceItsRecommendationIsGone_GivesBackWhatWasTypedSinceToo(bool openedAnew, string givenBack)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(RecommendationSection), AcceptedActionReloadTests.AuthorsRecs);
        await desk.SettleAsync();
        AcceptedActionReloadTests.Cards(RecommendationStatusEnum.Approved)(cut);
        Action<IRenderedComponent<DynamicComponent>> ask = Raise<RecommendationCard>(c => c.OnRequestRevision.InvokeAsync(c.Rec));
        InTurn(ask, Type("textarea", "First"))(cut);
        desk.HoldNext(nameof(IRecommendationWriteService.RequestRevisionAsync), new KeyNotFoundException());
        Press("Send revision request")(cut);
        if (openedAnew) InTurn(Press("Cancel"), ask)(cut);
        Type("textarea", "First, and more")(cut);

        await desk.ReleaseAsync();

        cut.FindAll("textarea").Should().BeEmpty();
        cut.FindAll("[role=dialog] p").Should().Contain(p => p.TextContent == givenBack);
    }

    [Fact]
    public async Task ARefusedAutoApproveChange_IsToldInANotice_WhenItsFormWasOpenedAnew()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModUsersPage), new Route { ["UserId"] = 7 });
        await desk.SettleAsync();
        desk.HoldNext(nameof(IModerationWriteService.SetCanAutoApproveAsync), new SessionExpiredException());
        InTurn(Press("Restore auto-approve"), Change("#auto-approve-reason", "First"), Press("Confirm"),
            Press("Restore auto-approve"), Change("#auto-approve-reason", "Second"))(cut);

        await desk.ReleaseAsync();

        cut.Find("[role=dialog]").TextContent.Should().Contain("Auto-approve was not changed for");
        cut.FindAll("[role=dialog] p").Should().Contain(p => p.TextContent == "First", "its reason is given back");
        cut.Find("#auto-approve-reason").GetAttribute("value").Should().Be("Second");
    }

    // ── What was asked for one kind, tag, name or tab ───────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnImportReadForOneKind_IsNotOfferedUnderAnother(bool fails)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = OpenImport(desk);
        desk.HoldNext(nameof(IContentImportService.ParseDocumentAsync), fails ? new ImportException("Not readable.") : null);
        Upload(cut, "story.md");
        desk.Held.Should().NotBeNull();

        ChooseKind(cut, 2);
        cut.Markup.Should().NotContain("Reading…", "a file of the kind chosen now can be picked");
        await desk.ReleaseAsync();

        cut.FindAll("input[aria-label='Chapter title']").Should().BeEmpty();
        cut.Markup.Should().NotContain("Not readable.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(typeof(SessionExpiredException))]
    [InlineData(typeof(UnansweredCreateException))]
    public async Task AnImportReadWhileAnotherIsCreated_StaysOnOffer(Type? failure)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = OpenImport(desk);
        Upload(cut, "story.md");
        await desk.SettleAsync();
        desk.HoldNext(nameof(IChapterWriteService.CreateImportedChaptersAsync), failure is null ? null : failure == typeof(SessionExpiredException) ? new SessionExpiredException() : new UnansweredCreateException(recognized: true));
        cut.FindComponent<ImportReviewPanel>().FindAll("button").Last().Click();
        await desk.SettleAsync();
        ChooseKind(cut, 2);
        Upload(cut, "book.epub");
        await desk.SettleAsync();
        cut.FindAll("input[aria-label='Chapter title']").Should().NotBeEmpty();

        await desk.ReleaseAsync();

        cut.FindAll("input[aria-label='Chapter title']").Should().NotBeEmpty("they are the next import's");
        cut.Markup.Should().Contain(failure is null ? "created as drafts"
            : failure == typeof(SessionExpiredException) ? "Your earlier import was not saved." : "Your earlier import may have been saved.");
    }

    private static IRenderedComponent<DynamicComponent> OpenImport(AnswerDesk desk)
    {
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(StoryChapterImport), new Route { ["StoryId"] = 7 });
        cut.Find("button").Click();
        return cut;
    }

    private static void ChooseKind(IRenderedComponent<DynamicComponent> cut, int nth) =>
        cut.FindAll("input[name='import-mode']")[nth].Change(true);

    // Not bUnit's UploadFiles, which waits for the answer.
    internal static void Upload(IRenderedComponent<DynamicComponent> cut, string name, int nth = 0) =>
        RaiseNth<InputFile>(nth, f => f.OnChange.InvokeAsync(new InputFileChangeEventArgs([new PickedFile(name)])))(cut);

    private sealed record PickedFile(string Name) : IBrowserFile
    {
        public DateTimeOffset LastModified => default;
        public long Size => 0;
        public string ContentType => "";
        public Stream OpenReadStream(long maxAllowedSize, CancellationToken cancellationToken) => new MemoryStream();
    }

    [Fact]
    public async Task ASpriteWarning_OutlastsTheAnswerToATagSavedBeforeIt()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(TagDirectoryPage), new Route());
        await desk.SettleAsync();
        desk.HoldNext(nameof(ITagWriteService.UpdateTagAsync));
        desk.Answers[nameof(ITagWriteService.UpdateTagAsync)] = null;
        InTurn(Raise<TagDirectorySection>(s => s.OnEditTag.InvokeAsync(s.Group.Nodes[0].Tag)), SaveTag("First"))(cut);
        desk.Answers[nameof(ITagWriteService.CreateTagAsync)] = new TagSaveResult(9, "No sprite was found.");
        SaveNewTag("Second")(cut);
        await desk.SettleAsync();
        cut.Markup.Should().Contain("No sprite was found.");

        await desk.ReleaseAsync();

        cut.Markup.Should().Contain("No sprite was found.");
    }

    [Fact]
    public async Task AnArchivingAnsweredOnceTheArchivedTabWasOpened_LeavesItOpen()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(MessagesPage), new Route { ["ConversationId"] = 7 });
        await desk.SettleAsync();
        desk.HoldNext(nameof(IMessagingWriteService.SetArchivedAsync));
        Raise<MessageThread>(t => t.OnToggleArchive.InvokeAsync(true))(cut);
        Press("Archived")(cut);
        await desk.SettleAsync();

        await desk.ReleaseAsync();

        IElement archived = cut.FindAll("button").First(b => b.TextContent.Trim() == "Archived");
        archived.ClassName.Should().Contain("bg-(--color-action)");
        desk.Calls.Last(c => c.StartsWith("GetConversationsAsync")).Should().Contain("Archived", "the list open is read again too");
    }
}
