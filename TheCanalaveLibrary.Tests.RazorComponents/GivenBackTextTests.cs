using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.LateAnswerTests;
using static TheCanalaveLibrary.Tests.RazorComponents.SecondPressTests;
using Act = System.Action<Bunit.IRenderedComponent<Microsoft.AspNetCore.Components.DynamicComponent>>;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// What is typed in a panel or a box that its own refusal closes, or that goes with its row when another action has the
/// page read again, is given back in a <see cref="NoticeDialog"/>: a moderator's reason, the notes for a group's new admin
/// and a renamed selection's note were each lost with it (2026-12-27), and so were a list's and a folder's new name. One that its Cancel closed first is
/// <see cref="ClosedDialogTests"/>', a comment's or a recommendation's <see cref="LateTextTests"/>'.
/// Tier: RazorComponents (bUnit).
/// </summary>
public class GivenBackTextTests
{
    private const string Refused = "Refused by the server.", Typed = "What was typed";

    /// <param name="Open">Opens the box and types <see cref="Typed"/> in it.</param>
    /// <param name="Write">What <paramref name="Save"/> sends.</param>
    /// <param name="Gone">What the page reads once the row has gone.</param>
    /// <param name="NotDone">What the notice of the refusal says.</param>
    /// <param name="Other">Another row's action, which has the page read again.</param>
    public sealed record Box(Type Component, Route Parameters, Act[] Open, Act Save, string Write, string Read, object? Gone,
        string NotDone, Act Other)
    {
        public override string ToString() => $"{Component.Name} {Write}";
    }

    public static TheoryData<Box> Boxes() => [.. All()];

    // The other pages take no action while one is on its way.
    public static TheoryData<Box> BoxesBesideAnotherAction() =>
        [.. All().Where(b => b.Component == typeof(SavedTagSelectionLoadFlyout) || b.Component == typeof(GroupPage))];

    private static List<Box> All()
    {
        Act reason = cut => cut.Find("textarea").Change(Typed);
        Act imports = Press("Imports");
        return
        [
            new(typeof(ModSubmissionsPage), [], [Press("Reject"), reason], Press("Confirm reject"), "RejectStoryAsync",
                "GetPendingSubmissionsAsync", Array.Empty<StorySubmissionQueueItemDto>(), "\"Title 1\" was not rejected.", PressNth("Approve", 1)),
            new(typeof(ModSubmissionsPage), [], [imports, Press("Reject"), reason], Press("Confirm reject"), "RejectAccountVerificationAsync",
                "GetPendingAccountVerificationsAsync", new List<PendingAccountVerificationDto>(), "The PlatformName 1 account of UserName 1 was not rejected.",
                PressNth("Approve", 1)),
            new(typeof(ModSubmissionsPage), [], [imports, PressNth("Reject", 2), reason], Press("Confirm reject"), "RejectLinkVerificationAsync",
                "GetPendingLinkVerificationsAsync", new List<PendingLinkVerificationDto>(), "The PlatformName 1 link of \"StoryTitle 1\" was not rejected.",
                PressNth("Approve", 3)),
            new(typeof(SavedTagSelectionLoadFlyout), [], [Press("Load saved"), Click("[aria-label='More actions']"), Press("Rename / edit note"),
                    cut => cut.Find("textarea").Input(Typed)], Press("Save"), "UpdateAsync",
                "GetMySelectionsAsync", new List<SavedTagSelectionSummaryDto>(), "Renaming a saved tag selection did not go through for \"Nickname 1\".", cut =>
                {
                    cut.FindAll("[aria-label='More actions']")[1].Click();
                    Press("Make public")(cut);
                }),
            new(typeof(GroupPage), new() { ["GroupId"] = 7 },
                [cut => cut.Find("select[id^='group-rescue-member']").Change(cut.Find("select[id^='group-rescue-member'] option:last-child").GetAttribute("value")),
                    cut => cut.Find("textarea[id^='group-rescue-notes']").Input(Typed)], Press("Assign as admin"), "AssignGroupAdminAsync",
                "GetByIdAsync", null, "The admin was not assigned.", Press("Leave")),
            new(typeof(ModUsersPage), new() { ["UserId"] = 7 }, [Press("Warn"), reason], Press("Confirm"), "ApplyAccountActionToUserAsync",
                "GetUserModerationHistoryAsync", null, "was not taken.", ChangeAutoApprove("Another reason")),
        ];
    }

    private static Act ChangeAutoApprove(string reason) => cut =>
    {
        cut.FindAll("button").Single(b => b.TextContent.Contains("auto-approve")).Click();
        cut.Find("#auto-approve-reason").Change(reason);
        PressNth("Confirm", 0)(cut);
    };

    [Theory]
    [MemberData(nameof(Boxes), DisableDiscoveryEnumeration = true)]
    public async Task ARefusalThatClosesItsBox_SaysWhatWasNotDone_AndGivesTheTextBack(Box box)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, box);
        desk.RefuseNext(box.Write, new KeyNotFoundException(Refused));
        RowGoes(desk, cut, box);

        box.Save(cut);
        await desk.SettleAsync();

        cut.FindAll("[role=alert]").Should().ContainSingle().Which.TextContent.Should().Contain(box.NotDone);
        GivenBack(cut).Should().Equal(Typed);
        cut.FindAll("textarea").Should().NotContain(t => t.GetAttribute("value") == Typed);
    }

    [Theory]
    [MemberData(nameof(Boxes), DisableDiscoveryEnumeration = true)]
    public async Task ABoxWhoseRowAnothersReloadFindsGone_GivesItsTextBack(Box box)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, box);
        RowGoes(desk, cut, box);

        box.Other(cut);
        await desk.SettleAsync();

        GivenBack(cut).Should().Equal(Typed);
        cut.FindAll("textarea").Should().NotContain(t => t.GetAttribute("value") == Typed);
    }

    [Theory]
    [MemberData(nameof(BoxesBesideAnotherAction), DisableDiscoveryEnumeration = true)]
    public async Task ABoxWhoseRowGoesWhileItsSaveIsOnItsWay_GivesItsTextBackOnce(Box box)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, box);
        desk.HoldNext(box.Write, new SessionExpiredException());
        box.Save(cut);
        RowGoes(desk, cut, box);
        box.Other(cut);
        await desk.SettleAsync();
        GivenBack(cut).Should().BeEmpty("its save may yet be accepted");

        await desk.ReleaseAsync();

        GivenBack(cut).Should().Equal(Typed);
        cut.Find("[role=dialog] [role=alert]").TextContent.Should().Contain(new SessionExpiredException().Message);
        cut.FindComponents<NoticeDialog>().Sum(n => n.SignInLinks()).Should().Be(1);
    }

    // The moderator has decided otherwise. Asked for again meanwhile, the row is still there, and the old reason is not for it.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AReason_GoesWithTheRowItsModeratorApproves(int queue)
    {
        foreach (bool askedAgain in new[] { false, true })
        {
            Box box = All()[queue];
            await using AnswerDesk desk = new();
            IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, box);
            if (!askedAgain) desk.Answers[box.Read] = box.Gone;

            PressNth("Approve", queue == 2 ? 2 : 0)(cut);
            await desk.SettleAsync();

            cut.FindAll("[role=dialog]").Should().BeEmpty();
            cut.FindAll("textarea").Should().BeEmpty();
        }
    }

    [Fact]
    public async Task AnAutoApproveChange_RefusedSinceItsAccountIsGone_GivesTheOtherReasonBackToo()
    {
        Box box = All().Single(b => b.Component == typeof(ModUsersPage));
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, box);
        desk.RefuseNext("SetCanAutoApproveAsync", new KeyNotFoundException());
        RowGoes(desk, cut, box);

        ChangeAutoApprove($"{Typed} in the form")(cut);
        await desk.SettleAsync();

        GivenBack(cut).Should().BeEquivalentTo(Typed, $"{Typed} in the form");
        cut.FindAll("[role=alert]").Should().ContainSingle(a => a.TextContent.Contains("Auto-approve was not changed"));
    }

    // Come back to, the page has another panel for the same group.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheNotesForAGroupsAdmin_RefusedOnceThePageWasLeft_AreGivenBackWhereItWasComeBackTo_OrLogged(bool comeBack)
    {
        foreach (Exception refusal in new Exception[] { new KeyNotFoundException(Refused), new SessionExpiredException() })
        {
            Box box = All().Single(b => b.Component == typeof(GroupPage));
            await using AnswerDesk desk = new();
            IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, box);
            desk.HoldNext(box.Write, refusal);
            box.Save(cut);
            AnswerDesk.Move(cut, new Route { ["GroupId"] = 8 });
            await desk.SettleAsync();
            if (comeBack) AnswerDesk.Move(cut, box.Parameters);
            await desk.SettleAsync();

            await desk.ReleaseAsync();

            GivenBack(cut).Should().Equal(comeBack ? [Typed] : []);
            desk.Log.Entries.Count(e => e.Message.Contains("Assigning an admin failed after its group's page was left")).Should().Be(comeBack ? 0 : 1);
        }
    }

    // The account's row stays, as its member has changed it.
    [Fact]
    public async Task AReasonAboutAnAccountThatHasChanged_IsGivenBack_WhenItsApprovalIsRefused()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, All()[1]);
        desk.RefuseNext("ApproveAccountVerificationAsync", new ExternalVerificationValidationException([Refused]));

        Press("Approve")(cut);
        await desk.SettleAsync();

        GivenBack(cut).Should().Equal(Typed);
        cut.FindAll("[role=alert]").Should().Contain(a => a.TextContent.Contains(Refused));
    }

    // The box opened anew holds another text, and its row goes too.
    [Fact]
    public async Task ASelectionsRename_OpenedAnewWhileItIsSaved_GivesBothTextsBack_OnceItsRowIsGone()
    {
        Box box = All()[3];
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, box);
        desk.HoldNext(box.Write, new KeyNotFoundException());
        box.Save(cut);
        Click("[aria-label='More actions']")(cut);
        Press("Rename / edit note")(cut);
        cut.Find("textarea").Input("What was typed since");
        desk.Answers[box.Read] = box.Gone;

        await desk.ReleaseAsync();

        GivenBack(cut).Should().BeEquivalentTo(Typed, "What was typed since");
    }

    // ── The report queue ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("No action", "ResolveNoActionAsync")]
    [InlineData("Hide content", "ResolveWithRemovalAsync")]
    [InlineData("Warn user", "ApplyAccountActionAsync")]
    public async Task AnActionOnAReport_RefusedOnceItIsResolved_GivesWhatWasTypedBack(string action, string write)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModReportsPage), new Route());
        await desk.SettleAsync();
        ModReportsPage page = cut.FindComponent<ModReportsPage>().Instance;
        page.Reports = [page.Reports![0] with { EntityType = ReportedEntityType.Story }]; // a report of a user hides no content
        cut.FindComponent<ModReportsPage>().Render();
        Press("Act")(cut);
        cut.Find("#action-notes").Change("Notes");
        desk.RefuseNext(write, new ModerationValidationException([Refused]));
        desk.Answers["GetReportQueueAsync"] = Array.Empty<ReportQueueItemDto>();

        Press(action)(cut);
        if (action == "Warn user")
        {
            cut.Find("textarea").Change("A reason");
            Press("Confirm")(cut);
        }
        await desk.SettleAsync();

        cut.FindAll("textarea").Should().BeEmpty();
        cut.Find("[role=dialog] [role=alert]").TextContent.Should().Contain($"Your action on the report of \"TargetLabel 1\" was not taken. {Refused}");
        cut.FindAll("[role=dialog] p").Should().Contain(p => p.TextContent == (action == "Warn user" ? "A reason\n\nNotes" : "Notes"));
    }

    // Once the report is resolved, by this action or by another moderator's, nothing more can be done on it.
    [Theory]
    [InlineData("the session has expired", "Since", Typed)]
    [InlineData("resolved by another", null, $"{Typed}\n\nSince")]
    [InlineData("accepted", null, "Since")]
    public async Task AnActionOnAReport_AnsweredWithItsPanelOpenedAnew_LosesNoNotesButThoseItTook(string answer, string? stillOpen, string givenBack)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ModReportsPage), new Route());
        await desk.SettleAsync();
        Press("Act")(cut);
        cut.Find("#action-notes").Change(Typed);
        desk.HoldNext("ResolveNoActionAsync", answer switch
        {
            "accepted" => null,
            "resolved by another" => new ModerationValidationException([Refused]),
            _ => new SessionExpiredException(),
        });
        Press("No action")(cut);
        Press("Cancel")(cut);
        Press("Act")(cut);
        cut.Find("#action-notes").Change("Since");
        if (stillOpen is null) desk.Answers["GetReportQueueAsync"] = Array.Empty<ReportQueueItemDto>();

        await desk.ReleaseAsync();

        cut.FindAll("#action-notes").Select(n => n.GetAttribute("value")).Should().Equal(stillOpen is null ? [] : [stillOpen]);
        cut.FindAll("[role=alert]").Should().ContainSingle();
        cut.FindAll("[role=dialog] p").Should().ContainSingle(p => p.TextContent == givenBack);
    }

    // ── A fanon group's link panel ──────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ANewTagsName_IsGivenBack_OnceItsLinkPanelHasGone(bool linkedMeanwhile)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(FanonAxisPage), new Route { ["AxisSlug"] = "characters" });
        await desk.SettleAsync();
        FanonAxisPage page = cut.FindComponent<FanonAxisPage>().Instance;
        List<FanonGroupDto> linked = page.Groups!;
        page.Groups = [.. linked.Select(g => g with { LinkedTargetTag = null })];
        cut.FindComponent<FanonAxisPage>().Render();
        Press("Link to tag…")(cut);
        cut.Find("[placeholder='New tag name']").Change(Typed);
        desk.HoldNext("LinkGroupAsync", linkedMeanwhile ? new TagValidationException(Refused) : new SessionExpiredException());
        Press($"Create “{Typed}” and notify")(cut);
        if (linkedMeanwhile) desk.Answers["GetGroupsAsync"] = linked;
        else // opened again for the same group
        {
            Press("Cancel")(cut);
            Press("Link to tag…")(cut);
        }

        await desk.ReleaseAsync();

        cut.FindAll("[role=alert]").Should().ContainSingle().Which.TextContent.Should().Contain("was not linked.");
        GivenBack(cut).Should().Equal(Typed);
    }

    // ── A list's new name ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Rename")]
    [InlineData("Cancel")]
    [InlineData(null)] // the refusal finds the list gone
    public async Task AListsNewName_RefusedOnceItsBoxHasGone_IsGivenBack(string? press)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(CustomListPage), new Route { ["ListId"] = 7 });
        await desk.SettleAsync();
        Press("Rename")(cut);
        cut.Find("[aria-label='List name']").Input(Typed);
        desk.HoldNext("RenameListAsync", press is null ? new KeyNotFoundException() : new SessionExpiredException());
        Press("Save")(cut);
        if (press is null) desk.Answers["GetListDetailAsync"] = null;
        else Press(press)(cut);

        await desk.ReleaseAsync();

        cut.FindAll("[role=alert]").Should().ContainSingle().Which.TextContent.Should().Contain("The list's new name was not saved.");
        GivenBack(cut).Should().Equal(Typed);
        cut.FindAll("[aria-label='List name']").Should().HaveCount(press == "Rename" ? 1 : 0);
    }

    // ── A folder's name ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("RenameFolderAsync", false)]
    [InlineData("RenameFolderAsync", true)]
    [InlineData("CreateFolderAsync", false)]
    [InlineData("CreateFolderAsync", true)]
    public async Task AFoldersName_WhoseRefusalTakesItsBoxAway_IsGivenBack(string write, bool noLongerAdmin)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(GroupFolderManagementPage), new Route { ["GroupId"] = 7 });
        await desk.SettleAsync();
        bool isRename = write == "RenameFolderAsync";
        string folder = cut.FindComponent<GroupFolderManagementPage>().Instance.Group!.FolderTree[0].Name;
        if (isRename) Press("Rename")(cut);
        cut.Find(isRename ? "input[aria-label^='Rename ']" : "#new-folder-name").Input(Typed);
        desk.RefuseNext(write, noLongerAdmin ? new UnauthorizedAccessException() : new KeyNotFoundException());
        if (!isRename && !noLongerAdmin) desk.Answers["GetByIdAsync"] = null; // the group is gone, not only the parent folder

        Press(isRename ? "Save" : "Create Folder")(cut);
        await desk.SettleAsync();

        cut.Find("[role=dialog] [role=alert]").TextContent.Should().Contain(isRename ? $"The new name of \"{folder}\" was not saved." : "The new folder was not created.");
        GivenBack(cut).Should().Equal(Typed);
        cut.FindAll("input").Should().NotContain(i => i.GetAttribute("value") == Typed);
    }

    // ── An imported text ────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnImportRefusedOnceAnotherIsOnOffer_SaysThatItIsTheEarlierOne()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ChapterEditorPage), new Route { ["StoryId"] = 7, ["ChapterNumber"] = 1, ["VersionOrder"] = 1 });
        await desk.SettleAsync();
        Act import = Raise<ChapterFileImport>(i => i.OnImported.InvokeAsync(new(null, "<p>Imported</p>", 1, [])));
        import(cut);
        desk.HoldNext("AddAlternateVersionAsync", new UnansweredCreateException(recognized: true));
        Press("Add as new version")(cut);
        import(cut);

        await desk.ReleaseAsync();

        cut.Find("[role=alert]").TextContent.Should().Contain("The text imported before the one now on offer may have been added as a new version.");
        cut.FindAll("button").Should().Contain(b => b.TextContent.Trim() == "Add as new version", "the later one is still on offer");
    }

    private static async Task<IRenderedComponent<DynamicComponent>> OpenAsync(AnswerDesk desk, Box box)
    {
        IRenderedComponent<DynamicComponent> cut = desk.Open(box.Component, box.Parameters);
        await desk.SettleAsync();
        foreach (Act step in box.Open)
        {
            step(cut);
            await desk.SettleAsync();
        }
        return cut;
    }

    // A group stays and has an admin.
    private static void RowGoes(AnswerDesk desk, IRenderedComponent<DynamicComponent> cut, Box box) =>
        desk.Answers[box.Read] = box.Component == typeof(GroupPage) ? cut.FindComponent<GroupPage>().Instance.Group! with { AdminCount = 1 } : box.Gone;

    private static IEnumerable<string> GivenBack(IRenderedComponent<DynamicComponent> cut) =>
        cut.FindAll("[role=dialog] p").Select(p => p.TextContent).Where(p => p.StartsWith(Typed));
}
