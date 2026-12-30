using System.Reflection;
using System.Text.Json;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// What an editor hands <see cref="DraftAutosave"/> to keep, and puts back on a restore, is all that its form holds. The
/// editors kept their texts alone while the page said <c>Draft restored.</c>, so a story came back rated E with no tags
/// (2026-12-24). A property new to a form's view model fails here until it is filled below and the draft holds it, and so
/// does a new editor until it is listed. What a story's draft can no longer bring back is <see cref="StoryEditorPageTests"/>',
/// a chapter's <see cref="ChapterEditorPageErrorTests"/>'. Tier: RazorComponents (bUnit).
/// </summary>
public class RestoredDraftTests
{
    /// <param name="Fill">Gives each choice and each line of the form another value than it opens with.</param>
    /// <param name="NotOffered">The properties of a view model shared with another editor that this one's form does not show.</param>
    public sealed record Editor(Type Page, Route At, Action<IRenderedComponent<DynamicComponent>, EditorFormViewModel> Fill, params string[] NotOffered)
    {
        public override string ToString() => Page.Name;
    }

    // The texts are the rich-text editors', read from them and put back in them, and the cover is stored as it is picked.
    private static readonly string[] HeldElsewhere =
    [
        nameof(StoryPropertiesViewModel.LongDescription), nameof(StoryPropertiesViewModel.CoverArtRelativeUrl), nameof(BlogPostPropertiesViewModel.Content),
        nameof(ChapterEditorViewModel.ChapterText), nameof(ChapterEditorViewModel.TopAuthorsNote), nameof(ChapterEditorViewModel.BottomAuthorsNote),
    ];

    private static readonly List<TagChipDto> Tags =
    [
        new() { TagId = 1, TagName = "Sinnoh", TagTypeId = TagTypeEnum.Setting },
        new() { TagId = 2, TagName = "Drama", TagTypeId = TagTypeEnum.Genre },
        new() { TagId = 3, TagName = "Eevee", TagTypeId = TagTypeEnum.Character },
    ];

    private static readonly Editor BlogPost =new(typeof(BlogPostEditorPage), new() { ["BlogPostId"] = 9 }, (cut, form) =>
    {
        BlogPostPropertiesViewModel vm = (BlogPostPropertiesViewModel)form;
        (vm.Title, vm.Rating, vm.HasSpoilers, vm.IsPublished) = ("Typed", Rating.M, true, true);
        vm.StoryId = int.Parse(cut.FindAll("#blogpost-linked-story option").Last().GetAttribute("value")!);
    });

    public static TheoryData<Editor> Editors() => [.. All];

    private static readonly Editor[] All =
    [
        BlogPost,
        new(typeof(GroupBlogPostEditorPage), new() { ["GroupId"] = 5 }, (_, form) =>
        {
            BlogPostPropertiesViewModel vm = (BlogPostPropertiesViewModel)form;
            (vm.Title, vm.Rating, vm.HasSpoilers) = ("Typed", Rating.M, true);
        }, nameof(BlogPostPropertiesViewModel.StoryId), nameof(BlogPostPropertiesViewModel.IsPublished)),
        new(typeof(SiteAnnouncementEditorPage), new() { ["BlogPostId"] = 9 }, (_, form) =>
        {
            SiteAnnouncementPropertiesViewModel vm = (SiteAnnouncementPropertiesViewModel)form;
            (vm.Title, vm.IsPublished, vm.NotifyAllUsers) = ("Typed", true, true);
        }),
        new(typeof(ChapterEditorPage), new() { ["StoryId"] = 7, ["ChapterNumber"] = 1, ["VersionOrder"] = 1 }, (_, form) =>
        {
            ChapterEditorViewModel vm = (ChapterEditorViewModel)form;
            (vm.Title, vm.VersionName, vm.Rating) = ("Typed", "Typed too", Rating.M);
        }),
        new(typeof(StoryEditorPage), new() { ["StoryId"] = null }, (_, form) =>
        {
            StoryPropertiesViewModel vm = (StoryPropertiesViewModel)form;
            (vm.Title, vm.ShortDescription, vm.Rating, vm.PostApprovalStatus) = ("Typed", "Typed too", Rating.M, StoryStatusEnum.InProgress);
            vm.SelectedFlatTags =
            [
                new() { TagId = 1, TagTypeEnum = TagTypeEnum.Setting, Priority = TagPriority.Primary, CustomName = "Aethon" },
                new() { TagId = 2, TagTypeEnum = TagTypeEnum.Genre, Priority = TagPriority.Supporting, Nuance = "Slow" },
            ];
            vm.SelectedCharacters = [new() { CharacterTagId = 3, IsOc = true, CustomName = "Nina" }, new() { CharacterTagId = 3, Nuance = "Old" }];
            vm.SelectedPairings = [new() { PairingType = CharacterPairingType.Platonic, Priority = TagPriority.Supporting, MemberIndexes = [0, 1] }];
            vm.TagNames = Tags.ToDictionary(t => t.TagId, t => t.TagName);
            vm.ExternalLinks = [new() { ExternalPlatformId = 1, Url = "https://a.test/one" }];
            (vm.OriginalPublishedDate, vm.OriginalLastUpdatedDate) = (new DateOnly(2020, 1, 2), new DateOnly(2021, 3, 4));
        }),
    ];

    [Fact]
    public void EveryEditorThatKeepsADraft_IsListed() =>
        typeof(DraftAutosave).Assembly.GetTypes()
            .Where(t => t.GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Any(f => f.FieldType == typeof(DraftAutosave)))
            .Should().BeEquivalentTo(All.Select(e => e.Page));

    [Theory]
    [MemberData(nameof(Editors))]
    public async Task ADraft_BringsBackAllThatTheFormHeld(Editor editor)
    {
        await using AnswerDesk left = new(), opened = new() { Answers = { [nameof(ITagReadService.GetTagChipsByIdsAsync)] = Tags } };
        (Dictionary<string, string?> draft, Dictionary<string, string> held) = await LeaveAsync(left, editor);
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(opened, editor);

        IReadOnlyList<string> leftOut = await RestoreAsync(opened, cut, draft);

        Held(Form(cut), editor).Should().Equal(held);
        leftOut.Should().BeEmpty();
    }

    // A post's draft leaves out a Publish choice left alone, so the next save published a post by the choice of the draft
    // restored before it.
    [Theory]
    [MemberData(nameof(Editors))]
    public async Task ADraftRestoredAfterAnother_BringsBackAllThatTheFormHeld(Editor editor)
    {
        await using AnswerDesk left = new(), opened = new()
        {
            Answers =
            {
                [nameof(ITagReadService.GetTagChipsByIdsAsync)] = Tags,
                // No linked story: the one that the desk makes up is none of the author's.
                [nameof(IBlogPostWriteService.GetForEditAsync)] = new BlogPostEditDto(9, AnswerDesk.Viewer, "Title", "", Rating.E, false, null, IsPublished: false),
            },
        };
        (Dictionary<string, string?> other, _) = await LeaveAsync(left, editor);
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(opened, editor);
        Dictionary<string, string> held = Held(Form(cut), editor);
        Dictionary<string, string?> draft = await cut.DraftAsync();
        await RestoreAsync(opened, cut, other);

        await RestoreAsync(opened, cut, draft);

        Held(Form(cut), editor).Should().Equal(held);
    }

    // The page shows the form as it was, so that a title changed all the same would be saved unseen.
    [Theory]
    [MemberData(nameof(Editors))]
    public async Task ADraftNotRestored_LeavesTheFormAsItWas(Editor editor)
    {
        await using AnswerDesk left = new(), opened = new() { Answers = { [nameof(ITagReadService.GetTagChipsByIdsAsync)] = Tags } };
        (Dictionary<string, string?> draft, _) = await LeaveAsync(left, editor);
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(opened, editor);
        Dictionary<string, string> before = Held(Form(cut), editor);
        opened.JSInterop.SetupVoid("canalaveEditor.loadHtml", _ => true).SetException(new InvalidOperationException("A lost call."));

        await FluentActions.Awaiting(() => RestoreAsync(opened, cut, draft)).Should().ThrowAsync<InvalidOperationException>();

        Held(Form(cut), editor).Should().Equal(before);
    }

    // Each editor has to ask for the texts it opened with, or what it holds when the browser first answers counts as loaded.
    [Theory]
    [MemberData(nameof(Editors))]
    public async Task ATextTypedBeforeTheBrowserFirstAnswers_IsBackedUp_AndAnUntouchedOneIsNot(Editor editor)
    {
        await using AnswerDesk untouched = new(), typed = new();
        foreach ((AnswerDesk desk, string text) in new[] { (untouched, "<p>Loaded.</p>"), (typed, "<p>Typed.</p>") })
        {
            desk.JSInterop.Setup<string>("canalaveEditor.getLoadedHtml", _ => true).SetResult("<p>Loaded.</p>");
            desk.JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult(text);

            await (await OpenAsync(desk, editor)).BackUpDraftAsync();
        }

        untouched.JSInterop.Invocations["canalaveDeviceStore.save"].Should().BeEmpty();
        typed.JSInterop.Invocations["canalaveDeviceStore.save"].Should().ContainSingle().Which.Arguments[1].Should().BeOfType<string>()
            .Which.Should().Contain("Typed.").And.NotContain("Loaded.");
    }

    // Unticked by a draft from before, Publish had the next save take the published post down.
    [Theory]
    [InlineData(typeof(BlogPostEditorPage))]
    [InlineData(typeof(SiteAnnouncementEditorPage))]
    public async Task APublishChoiceLeftAlone_LeavesAPostPublishedSince_Published(Type page)
    {
        Editor editor = All.Single(e => e.Page == page);
        await using AnswerDesk left = new(), opened = new()
        {
            Answers =
            {
                [nameof(IBlogPostWriteService.GetForEditAsync)] = new BlogPostEditDto(9, AnswerDesk.Viewer, "Title", "", Rating.E, false, null, IsPublished: true),
                [nameof(IBlogPostWriteService.GetSiteAnnouncementForEditAsync)] = new SiteAnnouncementEditDto(9, null, "Title", "", IsPublished: true, false),
            },
        };
        Dictionary<string, string?> draft = await (await OpenAsync(left, editor)).DraftAsync();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(opened, editor);

        await RestoreAsync(opened, cut, draft);

        Held(Form(cut), editor)[nameof(BlogPostPropertiesViewModel.IsPublished)].Should().Be("true");
    }

    // Deleted, or taken down by a moderator, which leaves it its author's.
    [Fact]
    public async Task APostsLinkedStory_NoLongerOffered_IsLeftOut_AndNamed()
    {
        await using AnswerDesk left = new(), opened = new() { Answers = { [nameof(IStoryReadService.GetStoryIdsByAuthorAsync)] = new List<int>() } };
        (Dictionary<string, string?> draft, _) = await LeaveAsync(left, BlogPost);
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(opened, BlogPost);

        IReadOnlyList<string> leftOut = await RestoreAsync(opened, cut, draft);

        ((BlogPostPropertiesViewModel)Form(cut)).StoryId.Should().BeNull();
        leftOut.Should().ContainSingle().Which.Should().MatchRegex(@"linked story, Title \d+, which can no longer be picked\.$"); // as the desk makes titles up
    }

    /// <summary>Fills an editor's form, and answers with the draft kept of it and what the form then held.</summary>
    private static async Task<(Dictionary<string, string?> Draft, Dictionary<string, string> Held)> LeaveAsync(AnswerDesk desk, Editor editor)
    {
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, editor);
        EditorFormViewModel form = Form(cut);
        Dictionary<string, string> untouched = Held(form, editor);
        editor.Fill(cut, form);
        Dictionary<string, string> held = Held(form, editor);
        held.Intersect(untouched).Should().BeEmpty("a property left as it was shows nothing of whether the draft holds it");
        return (await cut.DraftAsync(), held);
    }

    private static async Task<IRenderedComponent<DynamicComponent>> OpenAsync(AnswerDesk desk, Editor editor)
    {
        IRenderedComponent<DynamicComponent> cut = desk.Open(editor.Page, editor.At);
        await desk.SettleAsync();
        return cut;
    }

    private static async Task<IReadOnlyList<string>> RestoreAsync(AnswerDesk desk, IRenderedComponent<DynamicComponent> cut, Dictionary<string, string?> draft)
    {
        Task<IReadOnlyList<string>> restoring = cut.InvokeAsync(() => cut.FindComponent<DraftAutosave>().Instance.OnRestore(draft));
        await desk.SettleAsync();
        return await restoring;
    }

    private static EditorFormViewModel Form(IRenderedComponent<DynamicComponent> cut)
    {
        object page = cut.FindComponent<DraftAutosave>().Instance.Fields.Target!;
        return (EditorFormViewModel)page.GetType().GetField("_viewModel", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
    }

    private static Dictionary<string, string> Held(EditorFormViewModel form, Editor editor) =>
        form.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(p => p.CanWrite && !HeldElsewhere.Contains(p.Name) && !editor.NotOffered.Contains(p.Name))
            .ToDictionary(p => p.Name, p => JsonSerializer.Serialize(p.GetValue(form)));
}
