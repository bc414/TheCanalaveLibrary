using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.AcceptedActionReloadTests;
using static TheCanalaveLibrary.Tests.RazorComponents.LateAnswerTests;
using static TheCanalaveLibrary.Tests.RazorComponents.SecondPressTests;
using Act = System.Action<Bunit.IRenderedComponent<Microsoft.AspNetCore.Components.DynamicComponent>>;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Cancel takes away the message of the refused save it gives up, and no other: an editor whose message shows outside it
/// once closed alone, so the page went on refusing a text that was gone, and one that cleared the page's messages took
/// away the refusal of another action. Each case refuses the editor's save at the <see cref="AnswerDesk"/>, for an expired
/// session unless it names another reason, and another action of the same page with a fault. An editor whose message shows
/// only inside it is not listed. Tier: RazorComponents (bUnit).
/// </summary>
public class CancelledEditorTests
{
    /// <param name="Other">Another action whose refusal shows beside the editor's.</param>
    /// <param name="Anew">Opens the editor anew, for something else or empty, which gives up what was typed as well.</param>
    /// <param name="Waits">The page takes no other action while the editor's save is on its way.</param>
    /// <param name="NotSaved">What the message says was not saved once the editor is gone, where it does.</param>
    public sealed record Editor(Type Component, Route Parameters, string Write, Act[] Open, Act Save, Act Cancel,
        string OtherWrite, Act Other, Act? Anew = null, bool Waits = false, Exception? Reason = null, string NotSaved = "")
    {
        public Exception Refusal => Reason ?? new SessionExpiredException();

        public string Message => ExceptionPresenter.GetUserMessage(Refusal);

        public override string ToString() => $"{Component.Name} {Write} {Refusal.GetType().Name}";
    }

    private static readonly Act PressCancel = Press("Cancel"), LabelledCancel = Click("[aria-label='Cancel']");

    private static List<Editor> All()
    {
        Route comments = new() { ["GroupId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer };
        Route reader = new() { ["StoryId"] = 7, ["CurrentUserId"] = AnswerDesk.Viewer };
        Route author = new(reader) { ["StoryAuthorId"] = AnswerDesk.Viewer };
        Act reply(int nth) => RaiseNth<CommentItem>(nth, c => c.OnReply.InvokeAsync(c.Comment.CommentId));
        Act edit(int nth) => RaiseNth<CommentItem>(nth, c => c.OnEdit.InvokeAsync(c.Comment.CommentId));
        Act likeComment = Raise<CommentItem>(c => c.OnToggleLike.InvokeAsync((c.Comment.CommentId, !c.Comment.IsLikedByCurrentUser)));
        Act recs(bool own) => Change<RecommendationSection>(s =>
            s.Recs = [Rec with { IsOwnRecommendation = own }, Rec with { RecommendationId = 9, IsOwnRecommendation = false }]);
        Act likeRec = Raise<RecommendationCard>(c => c.OnLike.InvokeAsync((c.Rec.RecommendationId, !c.Rec.IsLikedByCurrentUser)));
        Act saveRec = Raise<RecommendationEditor>(e => e.OnSave.InvokeAsync("<p>Typed</p>"));
        Act askRevision(int nth) => cut =>
        {
            RaiseNth<RecommendationCard>(nth, c => c.OnRequestRevision.InvokeAsync(c.Rec))(cut);
            cut.Find("textarea").Input("typed");
        };
        Act onSelection(int nth, string action) => cut =>
        {
            cut.FindAll("[aria-label='More actions']")[nth].Click();
            Press(action)(cut);
        };
        Act pickStory = Raise<StoryTitlePicker>(p => p.OnStorySelected.InvokeAsync(new(1, "A story", "author")));
        Act removeStory = cut =>
        {
            Press("Remove from group")(cut);
            Press("Remove")(cut);
        };
        Act import = Raise<ChapterFileImport>(i => i.OnImported.InvokeAsync(new("A title", "<p>Text</p>", 1, [])));
        Act createFolder = cut =>
        {
            cut.Find("#new-folder-name").Input("A folder");
            Press("Create Folder")(cut);
        };

        // These two catch what the text itself is refused for apart from the rest.
        Editor submit = new(typeof(RecommendationSection), reader, "SubmitAsync", [recs(own: false), Press("Recommend this story")], saveRec,
            LabelledCancel, "SetLikeAsync", likeRec, NotSaved: "Your recommendation was not submitted.");
        Editor renameFolder = new(typeof(GroupFolderManagementPage), new() { ["GroupId"] = 7 }, "RenameFolderAsync", [Press("Rename")], Press("Save"),
            PressCancel, "CreateFolderAsync", createFolder, Press("Rename"), Waits: true);

        return
        [
            submit, submit with { Reason = new RecommendationValidationException(["Too long."]) },
            renameFolder, renameFolder with { Reason = new GroupValidationException(["That name is taken."]) },
            new(typeof(CommentSection), comments, "PostGroupCommentAsync", [reply(0)], Raise<CommentEditor>(e => e.OnSave.InvokeAsync("<p>Typed</p>")),
                LabelledCancel, "SetLikeAsync", likeComment, reply(1), NotSaved: "Your reply to AuthorUsername 7841 was not posted."),
            new(typeof(CommentSection), comments, "EditCommentAsync", [edit(0)], Raise<CommentItem>(c => c.OnEditSave.InvokeAsync("<p>Typed</p>")),
                LabelledCancel, "SetLikeAsync", likeComment, edit(1), NotSaved: "Your edit of \"CommentText 7841\" was not saved."),
            new(typeof(RecommendationSection), reader, "EditAsync", [recs(own: true), Raise<RecommendationCard>(c => c.OnEdit.InvokeAsync(c.Rec.RecommendationId))],
                saveRec, LabelledCancel, "SetLikeAsync", likeRec, NotSaved: "Your edit was not saved."),
            new(typeof(RecommendationSection), author, "RequestRevisionAsync", [recs(own: false), askRevision(0)], Press("Send revision request"),
                PressCancel, "SetLikeAsync", likeRec, askRevision(1), NotSaved: "Your revision request was not sent."),
            new(typeof(SavedTagSelectionLoadFlyout), [], "UpdateAsync", [Press("Load saved"), onSelection(0, "Rename / edit note")], Press("Save"),
                PressCancel, "UpdateAsync", onSelection(1, "Make public"), onSelection(1, "Rename / edit note"),
                NotSaved: "Renaming a saved tag selection did not go through for \"Nickname 1\"."),
            new(typeof(CustomListPage), new() { ["ListId"] = 7 }, "RenameListAsync", [Press("Rename")], Press("Save"),
                PressCancel, "SetListVisibilityAsync", Press("Make public"), Press("Rename"), NotSaved: "The list's new name was not saved."),
            new(typeof(GroupPage), new() { ["GroupId"] = 7 }, "AddStoryAsync", [Press("+ Add Story")], pickStory,
                PressCancel, "RemoveStoryAsync", removeStory, NotSaved: "\"A story\" was not added."),
            new(typeof(GroupPage), new() { ["GroupId"] = 7 }, "AddStoryAsync", [Press("+ Add Story")], pickStory,
                PressNth("Cancel", 1), "RemoveStoryAsync", removeStory, NotSaved: "\"A story\" was not added."),
            new(typeof(ChapterEditorPage), new() { ["StoryId"] = 7, ["ChapterNumber"] = 1, ["VersionOrder"] = 1 }, "AddAlternateVersionAsync",
                [import], Press("Add as new version"), PressCancel, "SetPublishedAsync", Press("Publish"), import,
                NotSaved: "The imported text was not added as a new version."),
            new(typeof(ModReportsPage), [], "ApplyAccountActionAsync", [TwoToClaim, Press("Act"), Press("Warn user")],
                Raise<AccountActionPanel>(p => p.OnConfirm.InvokeAsync(new("A reason", null))), PressCancel, "ClaimReportAsync", Press("Claim"),
                NotSaved: "Your action on the report of \"TargetLabel 1\" was not taken."),
        ];
    }

    public static TheoryData<Editor> Editors() => [.. All()];

    public static TheoryData<Editor> OpenedAnew() => [.. All().Where(e => e.Anew is not null)];

    public static TheoryData<Editor> OpenedForAnother() => [.. All().Where(e => e.Anew is not null && !e.Waits)];

    public static TheoryData<Editor> LeftWhileSaving() => [.. All().Where(e => !e.Waits)];

    [Theory]
    [MemberData(nameof(Editors), DisableDiscoveryEnumeration = true)]
    public Task Cancel_TakesTheMessageOfItsRefusedSaveAway(Editor editor) => TakesTheMessageAwayAsync(editor, editor.Cancel);

    [Theory]
    [MemberData(nameof(OpenedAnew), DisableDiscoveryEnumeration = true)]
    public Task OpeningTheEditorAnew_TakesTheMessageOfItsRefusedSaveAway(Editor editor) => TakesTheMessageAwayAsync(editor, editor.Anew!);

    private static async Task TakesTheMessageAwayAsync(Editor editor, Act leave)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, editor);
        desk.RefuseNext(editor.Write, editor.Refusal);
        editor.Save(cut);
        await desk.SettleAsync();
        cut.FindAll("[role=alert]").Should().ContainSingle().Which.TextContent.Should().Contain(editor.Message);

        leave(cut);
        await desk.SettleAsync();

        cut.FindAll("[role=alert]").Should().BeEmpty("what was refused has been given up");
        cut.SignInLinks().Should().Be(0);
    }

    [Theory]
    [MemberData(nameof(Editors), DisableDiscoveryEnumeration = true)]
    public async Task Cancel_LeavesTheMessageOfAnotherAction(Editor editor)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, editor);
        InvalidOperationException fault = new("A fault.");
        if (!editor.Waits)
        {
            desk.HoldNext(editor.OtherWrite, fault);
            editor.Other(cut);
        }
        desk.RefuseNext(editor.Write, editor.Refusal);
        editor.Save(cut);
        await desk.SettleAsync();
        cut.Find("[role=alert]").TextContent.Should().Contain(editor.Message);
        if (editor.Waits)
        {
            desk.RefuseNext(editor.OtherWrite, fault);
            editor.Other(cut);
            await desk.SettleAsync();
        }
        else await desk.ReleaseAsync();

        editor.Cancel(cut);

        cut.FindAll("[role=alert]").Should().ContainSingle().Which.TextContent.Should().Contain(ExceptionPresenter.GenericMessage)
            .And.NotContain(editor.Message);
        cut.SignInLinks().Should().Be(0);
    }

    [Theory]
    [MemberData(nameof(OpenedForAnother), DisableDiscoveryEnumeration = true)]
    public async Task Cancel_LeavesTheMessageOfAnEditorLeftWhileItWasSaving(Editor editor)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, editor);
        desk.HoldNext(editor.Write, editor.Refusal);
        editor.Save(cut);
        editor.Anew!(cut);
        await desk.ReleaseAsync();

        editor.Cancel(cut);

        cut.FindAll("[role=alert]").Should().ContainSingle("the first one's text is not saved, and this Cancel is the second one's")
            .Which.TextContent.Should().Contain(editor.Message);
    }

    [Theory]
    [MemberData(nameof(LeftWhileSaving), DisableDiscoveryEnumeration = true)]
    public async Task OpeningTheEditorAgain_TakesAwayTheMessageThatCameAfterItsCancel(Editor editor)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, editor);
        desk.HoldNext(editor.Write, editor.Refusal);
        editor.Save(cut);
        foreach (AngleSharp.Dom.IElement waiting in cut.FindAll("button[disabled]").Where(b => b.TextContent.Trim() == "Cancel"))
            waiting.RemoveAttribute("disabled"); // which reaches a circuit's browser a round trip after the click
        editor.Cancel(cut);
        await desk.ReleaseAsync();
        cut.FindAll("[role=alert]").Should().ContainSingle("the text is not saved, and its editor is gone")
            .Which.TextContent.Should().Contain($"{editor.NotSaved} {editor.Message}".TrimStart());

        // A notice, which gives the text back, is over the page until it is closed.
        cut.FindComponents<NoticeDialog>().SelectMany(n => n.FindAll("button")).SingleOrDefault()?.Click();
        editor.Open[^1](cut);

        cut.FindAll("[role=alert]").Should().BeEmpty("the editor opens on another text");
        cut.SignInLinks().Should().Be(0);
    }

    private static async Task<IRenderedComponent<DynamicComponent>> OpenAsync(AnswerDesk desk, Editor editor)
    {
        IRenderedComponent<DynamicComponent> cut = desk.Open(editor.Component, editor.Parameters);
        await desk.SettleAsync();
        foreach (Act step in editor.Open)
        {
            step(cut);
            await desk.SettleAsync();
        }
        return cut;
    }
}
