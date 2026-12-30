using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.LateAnswerTests;
using static TheCanalaveLibrary.Tests.RazorComponents.SecondPressTests;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// An editor of something that is there already stays open once its save was accepted, says so and links to what was saved
/// (<see cref="SavedNotice"/>). The three with a rich text loaded their own page anew instead, without a word, which took
/// away what was typed beside the form, and the series' went to the address it was already on (2026-12-27). What the
/// story's shows of the story once it is saved is <see cref="StoryEditorPageTests"/>'. Tier: RazorComponents (bUnit).
/// </summary>
public class SavedNoticeTests
{
    /// <param name="Write">What the save calls.</param>
    /// <param name="ReaderUrl">What was saved, as readers see it.</param>
    /// <param name="Beside">A field outside the form, whose text has a save of its own.</param>
    /// <param name="Typing">Types in that field.</param>
    public sealed record Editor(Type Page, string Id, string Write, string ReaderUrl, string? Beside = null,
        params Action<IRenderedComponent<DynamicComponent>>[] Typing)
    {
        public override string ToString() => $"{Page.Name} {Beside}";
    }

    public static TheoryData<Editor> Editors()
    {
        const string arc = "[placeholder^='Arc title']", chapter = "[aria-label='Chapter title']", question = "input[maxlength='256']";
        return
        [
            new(typeof(StoryEditorPage), "StoryId", "UpdateStoryAsync", "/story/7", arc, Type(arc, "Typed")),
            new(typeof(StoryEditorPage), "StoryId", "UpdateStoryAsync", "/story/7", chapter, Press("Import chapters… ▾"),
                cut => LaterClickTests.Upload(cut, "story.md", nth: 1), cut => cut.Find(chapter).Change("Typed")),
            new(typeof(BlogPostEditorPage), "BlogPostId", "UpdateBlogPostAsync", "/blog/7", question, Press("Add Poll"),
                cut => cut.Find(question).Change("Typed")),
            new(typeof(SiteAnnouncementEditorPage), "BlogPostId", "UpdateSiteBlogPostAsync", "/blog/7"),
            new(typeof(SeriesCreateEditPage), "SeriesId", "UpdateSeriesAsync", "/series/7"),
        ];
    }

    private static void Save(IRenderedComponent<DynamicComponent> cut)
    {
        if (cut.FindAll("form").FirstOrDefault() is { } form) form.Submit();
        else Press("Save Changes")(cut);
    }

    [Theory]
    [MemberData(nameof(Editors))]
    public async Task AnAcceptedSave_SaysSo_AndLeavesThePageAsItIs(Editor editor)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(editor.Page, new Route { [editor.Id] = 7 });
        await desk.SettleAsync();
        foreach (Action<IRenderedComponent<DynamicComponent>> step in editor.Typing)
        {
            step(cut);
            await desk.SettleAsync();
        }

        Save(cut);
        await desk.SettleAsync();

        desk.Navigation.History.Should().BeEmpty("a document loaded anew has none of what is typed");
        cut.Find("[data-saved] [role=alert]").TextContent.Trim().Should().Be(SavedNotice.Saved);
        cut.Find("[data-saved] a").GetAttribute("href").Should().Be(editor.ReaderUrl);
        if (editor.Beside is not null) cut.Find(editor.Beside).GetAttribute("value").Should().Be("Typed");

        desk.HoldNext(editor.Write, new SessionExpiredException());
        Save(cut);
        await desk.SettleAsync();
        desk.Held.Should().Be(editor.Write, "the form can be saved again");
        cut.FindAll("[data-saved]").Should().BeEmpty("this save has no answer yet");
        await desk.ReleaseAsync();
        cut.FindAll("[data-saved]").Should().BeEmpty("it was refused");
    }

    // The form itself refuses it, below a word of the last one's success or beside a refusal whose reason may be put right by now.
    [Theory]
    [InlineData(typeof(StoryEditorPage), "StoryId", "#story-title", "UpdateStoryAsync")]
    [InlineData(typeof(BlogPostEditorPage), "BlogPostId", "#blogpost-title", "UpdateBlogPostAsync")]
    [InlineData(typeof(SiteAnnouncementEditorPage), "BlogPostId", "#site-announcement-title", "UpdateSiteBlogPostAsync")]
    public async Task ASaveWithoutATitle_TakesTheWordOfTheLastOneAway(Type page, string id, string title, string write)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, new Route { [id] = 7 });
        await desk.SettleAsync();
        Save(cut);
        await desk.SettleAsync();
        cut.FindAll("[data-saved]").Should().ContainSingle();

        cut.Find(title).Change("");
        Save(cut);
        await desk.SettleAsync();

        cut.FindAll("[data-saved]").Should().BeEmpty();
        desk.Calls.Should().ContainSingle(c => c.StartsWith("Update"));

        cut.Find(title).Change("Typed");
        desk.RefuseNext(write, new SessionExpiredException());
        Save(cut);
        await desk.SettleAsync();
        cut.Markup.Should().Contain(new SessionExpiredException().Message);

        cut.Find(title).Change("");
        Save(cut);
        await desk.SettleAsync();

        cut.Markup.Should().NotContain(new SessionExpiredException().Message);
        desk.Calls.Count(c => c.StartsWith("Update")).Should().Be(2);
    }

    // The page loaded anew compared the form with what was stored by then.
    [Theory]
    [InlineData(typeof(BlogPostEditorPage), "#blogpost-title")]
    [InlineData(typeof(SiteAnnouncementEditorPage), "#site-announcement-title")]
    public async Task ADraftKeptAfterASave_HoldsNoneOfWhatWasSaved(Type page, string title)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, new Route { ["BlogPostId"] = 7 });
        await desk.SettleAsync();
        cut.Find("#is-published").Change(true);
        (await cut.DraftAsync())["IsPublished"].Should().Be("True");

        Save(cut);
        await desk.SettleAsync();

        await cut.BackUpDraftAsync();
        desk.JSInterop.Invocations["canalaveDeviceStore.save"].Should().BeEmpty("nothing was typed since");
        cut.Find(title).Change("Typed since");
        await cut.BackUpDraftAsync();
        desk.JSInterop.Invocations["canalaveDeviceStore.save"].Should().ContainSingle();
        (await cut.DraftAsync())["IsPublished"].Should().BeNull("another tab may take the post back before the draft is restored");
    }

    // Only its author can open a draft's page, while every moderator can edit it.
    [Theory]
    [InlineData(AnswerDesk.Viewer, false, true)]
    [InlineData(AnswerDesk.Viewer + 1, true, true)]
    [InlineData(AnswerDesk.Viewer + 1, false, false)]
    public async Task AnAnnouncement_IsLinkedTo_WhereItsPageOpens(int author, bool published, bool linked)
    {
        await using AnswerDesk desk = new();
        desk.Answers[nameof(IBlogPostReadService.GetSiteAnnouncementForEditAsync)] =
            new SiteAnnouncementEditDto(7, author, "A title", "<p>Text</p>", IsPublished: !published, NotifyAllUsers: false);
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(SiteAnnouncementEditorPage), new Route { ["BlogPostId"] = 7 });
        await desk.SettleAsync();

        cut.Find("#is-published").Change(published);
        Save(cut);
        await desk.SettleAsync();

        cut.FindAll("[data-saved] a").Should().HaveCount(linked ? 1 : 0);
    }

    // The save is accepted all the same, while its page is gone for its author too. The page loaded anew said so by its answer.
    [Theory]
    [InlineData(typeof(BlogPostEditorPage), nameof(IBlogPostReadService.GetForEditAsync), "the post")]
    [InlineData(typeof(SiteAnnouncementEditorPage), nameof(IBlogPostReadService.GetSiteAnnouncementForEditAsync), "the announcement")]
    public async Task APostTakenDownSince_IsSaidToBe_AndNotLinkedTo_UntilItIsBack(Type page, string read, string what)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, new Route { ["BlogPostId"] = 7 });
        await desk.SettleAsync();
        desk.Answers[read] = null;

        Save(cut);
        await desk.SettleAsync();
        cut.Find("[data-saved] [role=alert]").TextContent.Trim().Should().Be(SavedNotice.SavedUnseen(what));
        cut.FindAll("[data-saved] a").Should().BeEmpty();

        desk.Answers.Remove(read);
        Save(cut);
        await desk.SettleAsync();
        cut.Find("[data-saved] [role=alert]").TextContent.Trim().Should().Be(SavedNotice.Saved);
        cut.FindAll("[data-saved] a").Should().ContainSingle();

        desk.RefuseNext(read, new InvalidOperationException("A fault."));
        Save(cut);
        await desk.SettleAsync();
        cut.FindAll("[role=alert]").Should().ContainSingle("the save is stored whatever becomes of the read after it")
            .Which.TextContent.Trim().Should().Be(SavedNotice.Saved);
    }
}
