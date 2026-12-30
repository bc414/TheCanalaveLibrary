using System.Reflection;
using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.LateAnswerTests;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// A write that ends in a navigation, answered once the reader has opened another page of the site: its handler outlives
/// the page, and leaves them where they are. While the page is open it goes on to its result. The move to another entity
/// of the same page is <see cref="LateAnswerTests"/>', and two notifications pressed one after the other are
/// <see cref="SaveBroadcastTests"/>'. Tier: RazorComponents (bUnit).
/// </summary>
public class LateNavigationTests
{
    /// <param name="Held">The call held back: the write, or a read that its handler makes after it.</param>
    public sealed record Leaving(Type Page, string Held, Route Route, Action<IRenderedComponent<DynamicComponent>> Press)
    {
        public override string ToString() => $"{Page.Name} {Held}{(Route.Count > 1 ? " of a version" : "")}";
    }

    public static TheoryData<Leaving> Leavings()
    {
        Route chapter = new() { ["StoryId"] = 7, ["ChapterNumber"] = 1, ["VersionOrder"] = 1 };
        Action<IRenderedComponent<DynamicComponent>> saveChapter = Raise<ChapterPropertiesForm>(f => f.OnValidSubmit.InvokeAsync());
        Action<IRenderedComponent<DynamicComponent>> savePost = Raise<BlogPostPropertiesForm>(f => f.OnValidSubmit.InvokeAsync());
        return
        [
            new(typeof(SeriesCreateEditPage), nameof(ISeriesWriteService.CreateSeriesAsync), [], Press("Create Series")),
            new(typeof(SeriesCreateEditPage), nameof(ISeriesWriteService.DeleteSeriesAsync), new() { ["SeriesId"] = 7 },
                cut => { Press("Delete this series")(cut); Press("Delete")(cut); }),
            new(typeof(GroupCreateEditPage), nameof(IGroupWriteService.CreateGroupAsync), [], Press("Create Group")),
            new(typeof(GroupCreateEditPage), nameof(IGroupWriteService.UpdateGroupAsync), new() { ["GroupId"] = 7 }, Press("Save Changes")),
            new(typeof(GroupBlogPostEditorPage), nameof(IBlogPostWriteService.CreateGroupBlogPostAsync), new() { ["GroupId"] = 7 }, savePost),
            new(typeof(BlogPostEditorPage), nameof(IBlogPostWriteService.CreateProfileBlogPostAsync), [], savePost),
            new(typeof(SiteAnnouncementEditorPage), nameof(IBlogPostWriteService.CreateSiteBlogPostAsync), [],
                Raise<SiteAnnouncementPropertiesForm>(f => f.OnValidSubmit.InvokeAsync())),
            new(typeof(ChapterEditorPage), nameof(IChapterWriteService.CreateChapterAsync), new() { ["StoryId"] = 7 }, saveChapter),
            new(typeof(ChapterEditorPage), nameof(IChapterReadService.GetChapterListAsync), new() { ["StoryId"] = 7 }, saveChapter),
            new(typeof(ChapterEditorPage), nameof(IChapterWriteService.UpdateChapterContentAsync), chapter, saveChapter),
            new(typeof(ChapterEditorPage), nameof(IChapterReadService.GetChapterForEditAsync), chapter, saveChapter),
            new(typeof(ChapterEditorPage), nameof(IChapterWriteService.AddAlternateVersionAsync), chapter, Press("+ Add alternate version")),
            new(typeof(StoryEditorPage), nameof(IStoryWriteService.CreateStoryAsync), [],
                Raise<StoryPropertiesForm>(f => f.OnValidSubmit.InvokeAsync())),
            new(typeof(StoryEditorPage), nameof(IStoryWriteService.DeleteStoryAsync), new() { ["StoryId"] = 7 },
                Raise<StoryDeleteDialog>(d => d.OnConfirmDelete.InvokeAsync())),
            new(typeof(CustomListPage), nameof(ICustomListWriteService.DeleteListAsync), new() { ["ListId"] = 7 },
                Raise<ConfirmDialog>(d => d.OnConfirm.InvokeAsync())),
            new(typeof(CustomListPage), nameof(ICustomListWriteService.CloneListAsync), new() { ["ListId"] = 7 }, cut =>
            {
                CustomListPage page = cut.FindComponent<CustomListPage>().Instance;
                page.Detail = page.Detail! with { OwnerUserId = 99 };
                cut.FindComponent<CustomListPage>().Render();
                Press("Clone to my lists")(cut);
            }),
            new(typeof(MessagesPage), nameof(IMessagingWriteService.SetArchivedAsync), new() { ["ConversationId"] = 7 },
                Raise<MessageThread>(t => t.OnToggleArchive.InvokeAsync(true))),
            new(typeof(MessagesPage), nameof(IMessagingWriteService.StartConversationAsync), [], cut =>
            {
                Press("New")(cut);
                Raise<ComposeConversationModal>(m => m.OnSubmit.InvokeAsync(("Someone", "A subject", "<p>A message</p>")))(cut);
            }),
            new(typeof(NotificationsPage), nameof(INotificationWriteService.MarkAsReadAsync), [],
                Raise<NotificationItem>(n => n.OnActivate.InvokeAsync())),
        ];
    }

    [Theory]
    [MemberData(nameof(Leavings), DisableDiscoveryEnumeration = true)]
    public async Task AWriteAnswered_GoesOnToItsResult_OnlyWhileItsPageIsOpen(Leaving leaving)
    {
        foreach (bool left in new[] { false, true })
        {
            await using AnswerDesk desk = new();
            desk.Answers[nameof(IChapterWriteService.CreateChapterAsync)] = 71; // one of the story's
            desk.Answers[nameof(IChapterWriteService.AddAlternateVersionAsync)] = 442L; // one of the chapter's
            IRenderedComponent<DynamicComponent> cut = desk.Open(leaving.Page, leaving.Route);
            await desk.SettleAsync();
            desk.HoldNext(leaving.Held);
            leaving.Press(cut);
            await desk.SettleAsync();
            desk.Held.Should().Be(leaving.Held, "the press asks for it");
            desk.Navigation.History.Should().BeEmpty();

            if (left)
            {
                await desk.DisposeComponentsAsync();
                desk.Navigation.NavigateTo("/groups");
            }
            await desk.ReleaseAsync();

            NavigationHistory move = desk.Navigation.History.Should().ContainSingle(left ? "the reader's own move is the only one" : "the page is still open").Subject;
            if (left) desk.Navigation.Uri.Should().EndWith("/groups");
            else move.Options.HistoryEntryState.Should().StartWith("result ", "a notification pressed in the bell meanwhile still opens");
        }
    }

    [Fact]
    public async Task AChaptersStart_MarkedOnceItsPageIsLeft_TakesNothingOffTheNextAddress()
    {
        await using AnswerDesk desk = new();
        desk.Navigation.NavigateTo("/story/6/1?rec=5");
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(ChapterReadingPage),
            new Route { ["StoryId"] = 6, ["ChapterNumber"] = 1, ["VersionOrder"] = null });
        await desk.SettleAsync();
        desk.HoldNext(nameof(IUserStoryInteractionWriteService.MarkStartedAsync));
        Raise<ChapterReadingPage>(p => p.OnScrollProgress(1f))(cut);
        await desk.SettleAsync();
        desk.Held.Should().NotBeNull();

        await desk.DisposeComponentsAsync();
        desk.Navigation.NavigateTo("/story/7?rec=8");
        await desk.ReleaseAsync();

        desk.Navigation.Uri.Should().EndWith("/story/7?rec=8");
    }

    [Theory]
    [InlineData(new string[0], true)]
    [InlineData(new[] { "/story/7/1" }, true)] // the page drops its own ?rec=
    [InlineData(new[] { "/groups" }, false)]
    [InlineData(new[] { "/groups", "/story/7/1?rec=5" }, false)] // back again
    [InlineData(new[] { "link /story/7/1?sort=1" }, false)]
    [InlineData(new[] { "result /series" }, true)] // of a save made before the press
    [InlineData(new[] { "result /series", "/groups" }, false)]
    public async Task ANotificationPressedInTheBell_Opens_OnlyWhileTheReaderHasGoneNowhereElse(string[] moves, bool opens)
    {
        await using AnswerDesk desk = new();
        desk.Navigation.NavigateTo("/story/7/1?rec=5");
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(NotificationBellInner), new Route());
        await PressHeldAsync(desk, cut);

        foreach (string move in moves)
        {
            string address = move.Split(' ')[^1];
            if (move.StartsWith("result ")) desk.Navigation.GoOnTo(address);
            else desk.Navigation.NavigateTo(address);
            if (move.StartsWith("link ")) // bUnit reports no move as a link's
                typeof(NavigationManager).GetMethod("NotifyLocationChanged", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(desk.Navigation, [true]);
        }
        string there = desk.Navigation.Uri;
        await desk.ReleaseAsync();

        if (opens) desk.Navigation.Uri.Should().Contain("/TargetUrl/");
        else desk.Navigation.Uri.Should().Be(there);
    }

    [Fact]
    public async Task ANotificationPressedInTheBell_StaysClosed_OnceTheReaderHasGoneBackToWhatASaveOpened()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(NotificationBellInner), new Route());
        desk.Navigation.GoOnTo("/series/7/edit");
        string? entry = desk.Navigation.HistoryEntryState;
        desk.Navigation.NavigateTo("/groups");
        await PressHeldAsync(desk, cut);

        desk.Navigation.NavigateTo("/series/7/edit", new NavigationOptions { HistoryEntryState = entry }); // as Back reports it
        await desk.ReleaseAsync();

        entry.Should().NotBeNull();
        desk.Navigation.Uri.Should().EndWith("/series/7/edit");
    }

    /// <summary>Opens the bell and presses its first notification, whose mark is held.</summary>
    private static async Task PressHeldAsync(AnswerDesk desk, IRenderedComponent<DynamicComponent> cut)
    {
        await desk.SettleAsync();
        cut.Find("button").Click();
        desk.HoldNext(nameof(INotificationWriteService.MarkAsReadAsync));
        Raise<NotificationItem>(n => n.OnActivate.InvokeAsync())(cut);
        await desk.SettleAsync();
    }
}
