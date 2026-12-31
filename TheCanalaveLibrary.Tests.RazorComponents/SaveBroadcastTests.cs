using System.Text.RegularExpressions;
using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Two parts of the screen that show the same thing and each read it for themselves, under the
/// <see cref="SaveBroadcast"/> that <c>MainLayout</c> cascades: what one saves the other shows, and a refusal of the
/// same goes. The bell went on counting what the notifications page had marked read, a list's page kept a story that its own card had taken off, and
/// the messages badge counted the conversation being read. Tier: RazorComponents (bUnit).
/// </summary>
public class SaveBroadcastTests : BunitContext
{
    private const int ListId = 7, Viewer = 3;

    // What the server holds.
    private readonly bool[] _read = new bool[14]; // by notification id: 12 is the newest at first, and the bell previews 5 to 12
    private int _newest = 12;
    private bool _notificationsOpen; // something, once pressed
    private readonly List<int> _onList = [1, 2, 3];
    private int _unreadConversations = 2;

    // What the next write, or read of a count, waits for before it is answered.
    private readonly Queue<Task> _writes = new(), _counts = new();
    private Task _feedAnswer = Task.CompletedTask; // what each read of the notifications page waits for
    private Exception? _listReadFailure;
    private bool _listDeleted;

    public SaveBroadcastTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        this.AddPersistentComponentState();
        this.AddAuthorization().SignInAs(Viewer);
        Services.AddSingleton<IToastService>(new ToastService());
        Services.AddSingleton<IReportSubmissionService>(new FakeReportSubmissionService());
        Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService("/sprites/themes"));
        Services.AddSingleton<IUserStoryInteractionReadService>(new FakeInteractionReadService());
        Services.AddSingleton<IUserStoryInteractionWriteService>(new FakeUserStoryInteractionWriteService());
    }

    private async Task WriteAsync(Action save)
    {
        if (_writes.TryDequeue(out Task? answer)) await answer;
        save();
    }

    private async Task<int> CountAsync(int count)
    {
        if (_counts.TryDequeue(out Task? answer)) await answer;
        return count;
    }

    private ScriptedProxy Script<T>() where T : class
    {
        Services.AddSingleton(ScriptedProxy.Create<T>(out ScriptedProxy script));
        return script;
    }

    private static void AssertRefused(IRenderedComponent<IComponent> cut, bool refused) =>
        cut.FindAll("[role='alert']").Count(a => a.TextContent.Contains("session has expired")).Should().Be(refused ? 1 : 0);

    // ── The bell and the notifications page ──────────────────────────────────────

    private (IRenderedComponent<NotificationBell> Bell, IRenderedComponent<NotificationsPage> Page) RenderNotifications()
    {
        NotificationDto[] rows(int size) => [.. Enumerable.Range(1, _newest).Reverse().Take(size)
            .Select(id => new NotificationDto(id, NotificationTypeEnum.NewFollowerOnYou, NotificationCategoryEnum.YourProfile,
                3, $"Follower{id}.", null, _notificationsOpen ? $"/user/{id}" : null, 3, _read[id], DateTime.UtcNow, Collapsed: false))];
        async Task<NotificationFeedDto> feedAsync(int size)
        {
            await _feedAnswer;
            return new(rows(size), _newest, _newest);
        }
        Script<INotificationWriteService>()
            .On(nameof(INotificationReadService.GetUnreadCountAsync), _ => CountAsync(rows(_newest).Count(n => !n.IsRead)))
            .On(nameof(INotificationReadService.GetFeedAsync), args => feedAsync((int)args[1]!))
            .On(nameof(INotificationReadService.GetNotificationsAsync), args => Task.FromResult(rows((int)args[1]!)))
            .On(nameof(INotificationWriteService.MarkAsReadAsync), args => WriteAsync(() => _read[(long)args[0]!] = true))
            .On(nameof(INotificationWriteService.MarkAllAsReadAsync), args => WriteAsync(() => Array.Fill(_read, true, 0, (int)(long)args[0]! + 1)));
        IRenderedComponent<CascadingValue<SaveBroadcast>> cut = Render<CascadingValue<SaveBroadcast>>(p => p
            .Add(c => c.Value, new SaveBroadcast()).AddChildContent<NotificationBell>().AddChildContent<NotificationsPage>());
        cut.Find("button").Click(); // the bell
        return (cut.FindComponent<NotificationBell>(), cut.FindComponent<NotificationsPage>());
    }

    private static void MarkRead(IRenderedComponent<IComponent> cut, long id) =>
        cut.FindAll("button").Single(b => b.TextContent.Contains(id == 0 ? "Mark all read" : $"Follower{id}.")).Click();

    private static int Unread(IRenderedComponent<IComponent> cut) =>
        cut.FindComponents<NotificationItem>().Count(item => !item.Instance.Notification.IsRead);

    private static string? Badge(IRenderedComponent<NotificationBell> bell) => bell.Find("button").GetAttribute("aria-label");

    [Theory]
    [InlineData(0, "Notifications", 0)]
    [InlineData(12, "11 unread notifications", 7)]
    [InlineData(1, "11 unread notifications", 8)] // older than those the bell previews
    public void WhatThePageMarksRead_IsReadInTheBell(long id, string badge, int unreadInTheBell)
    {
        (IRenderedComponent<NotificationBell> bell, IRenderedComponent<NotificationsPage> page) = RenderNotifications();

        MarkRead(page, id);

        Badge(bell).Should().Be(badge);
        Unread(bell).Should().Be(unreadInTheBell);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(12, 11)]
    public void WhatTheBellMarksRead_IsReadOnThePage(long id, int unreadOnThePage)
    {
        (IRenderedComponent<NotificationBell> bell, IRenderedComponent<NotificationsPage> page) = RenderNotifications();

        MarkRead(bell, id);

        Unread(page).Should().Be(unreadOnThePage);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, false, false)]
    public async Task OfTwoNotificationsPressed_OnlyTheLastOpens(bool firstInTheBell, bool lastInTheBell, bool lastAnsweredFirst)
    {
        _notificationsOpen = true;
        (IRenderedComponent<NotificationBell> bell, IRenderedComponent<NotificationsPage> page) = RenderNotifications();
        TaskCompletionSource first = new(), last = new();
        _writes.Enqueue(first.Task);
        _writes.Enqueue(last.Task);

        MarkRead(firstInTheBell ? bell : page, 12);
        MarkRead(lastInTheBell ? bell : page, 11);
        await bell.InvokeAsync((lastAnsweredFirst ? last : first).SetResult);
        await bell.InvokeAsync((lastAnsweredFirst ? first : last).SetResult);

        _read[11..13].Should().Equal(true, true);
        Services.GetRequiredService<BunitNavigationManager>().History.Should().ContainSingle().Which.Uri.Should().Be("/user/11");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OneThatCameInSince_IsNotMarkedWithAllThatWereShown_AndIsCounted(bool byTheBell)
    {
        (IRenderedComponent<NotificationBell> bell, IRenderedComponent<NotificationsPage> page) = RenderNotifications();
        _newest = 13;

        MarkRead(byTheBell ? bell : page, 0);

        _read.Skip(1).Should().Equal(Enumerable.Range(1, 13).Select(id => id <= 12));
        Badge(bell).Should().Be("1 unread notifications");
        Unread(bell).Should().Be(1);
        Unread(page).Should().Be(byTheBell ? 0 : 1, "the page reads again only after a mark of its own");
    }

    [Fact]
    public void WhatTheBellNeverShowed_StaysUnreadOnAPageThatShowsIt()
    {
        (IRenderedComponent<NotificationBell> bell, IRenderedComponent<NotificationsPage> page) = RenderNotifications();
        _newest = 13;
        page.FindButton("Oldest unread first").Click();

        MarkRead(bell, 0);

        Unread(page).Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASecondMarkAllRead_WhileTheFirstIsOnItsWay_SendsNothing_ThoughANewerOneIsShownByThen(bool byTheBell)
    {
        (IRenderedComponent<NotificationBell> bell, IRenderedComponent<NotificationsPage> page) = RenderNotifications();
        IRenderedComponent<IComponent> pressed = byTheBell ? bell : page;
        TaskCompletionSource write = new();
        _writes.Enqueue(write.Task);
        MarkRead(pressed, 0);
        _newest = 13;
        if (byTheBell) Services.GetRequiredService<NavigationManager>().NavigateTo("/series"); // the bell reads them again
        else page.FindButton("Oldest unread first").Click();
        pressed.Markup.Should().Contain("Follower13.");

        MarkRead(pressed, 0);

        _read.Should().NotContain(true);
        await pressed.InvokeAsync(() => write.SetException(new SessionExpiredException()));
        AssertRefused(pressed, true);
    }

    /// <summary>None while prerendering: the bell would read again for a request that has ended.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheLayoutPutsTheBroadcastOverItsHeaderAndThePage_OnceInteractive(bool interactive)
    {
        await using AnswerDesk desk = new();
        desk.SetRendererInfo(new RendererInfo(interactive ? "Server" : "Static", interactive));
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(MainLayout), new Dictionary<string, object?>
        {
            [nameof(MainLayout.Body)] = (RenderFragment)(body => { body.OpenComponent<NotificationsPage>(0); body.CloseComponent(); }),
        });
        await desk.SettleAsync();
        desk.Answers[nameof(INotificationReadService.GetUnreadCountAsync)] = 0;

        cut.FindButton("Mark all read").Click();
        await desk.SettleAsync();

        cut.FindAll("button[aria-label='Notifications']").Should().HaveCount(interactive ? 1 : 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACountAskedForBeforeThePageMarkedAllRead_IsNotShownAfterIt(bool theBellsFirst)
    {
        TaskCompletionSource count = new();
        if (theBellsFirst) _counts.Enqueue(count.Task);
        (IRenderedComponent<NotificationBell> bell, IRenderedComponent<NotificationsPage> page) = RenderNotifications();
        if (!theBellsFirst)
        {
            _counts.Enqueue(count.Task);
            Services.GetRequiredService<NavigationManager>().NavigateTo("/notifications"); // the bell counts them again
        }

        MarkRead(page, 0);
        await bell.InvokeAsync(count.SetResult);

        Badge(bell).Should().Be("Notifications");
        Unread(bell).Should().Be(0);
    }

    /// <summary>One control is refused <c>refused</c>, before the other saves <c>saved</c> or, answered <c>late</c>, only
    /// after it; 0 is Mark all read.</summary>
    public static TheoryData<bool, long, long, bool, bool> RefusedMarks()
    {
        TheoryData<bool, long, long, bool, bool> cases = [];
        foreach (bool byTheBell in new[] { true, false })
            foreach (bool late in new[] { true, false })
            {
                cases.Add(byTheBell, 12, 12, late, false);
                cases.Add(byTheBell, 12, 0, late, false);
                cases.Add(byTheBell, 0, 0, late, false);
                cases.Add(byTheBell, 12, 11, late, true);
                cases.Add(byTheBell, 0, 12, late, true);
            }
        return cases;
    }

    [Theory]
    [MemberData(nameof(RefusedMarks))]
    public async Task ARefusedMark_GoesOnceTheOtherControlHasSavedIt(bool byTheBell, long refused, long saved, bool late, bool stays)
    {
        (IRenderedComponent<NotificationBell> bell, IRenderedComponent<NotificationsPage> page) = RenderNotifications();
        IRenderedComponent<IComponent> first = byTheBell ? bell : page, second = byTheBell ? page : bell;
        TaskCompletionSource write = new();
        _writes.Enqueue(write.Task);

        MarkRead(first, refused);
        if (!late)
        {
            await first.InvokeAsync(() => write.SetException(new SessionExpiredException()));
            AssertRefused(first, true);
        }
        MarkRead(second, saved);
        if (late) await first.InvokeAsync(() => write.SetException(new SessionExpiredException()));

        AssertRefused(first, stays);
    }

    /// <summary>At once, not when the control has read its list again.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ARefusedMark_GoesOnceMarkAllReadOfTheSameControlIsSaved(bool byTheBell, bool late)
    {
        (IRenderedComponent<NotificationBell> bell, IRenderedComponent<NotificationsPage> page) = RenderNotifications();
        IRenderedComponent<IComponent> control = byTheBell ? bell : page;
        TaskCompletionSource own = new(), all = new();
        _writes.Enqueue(own.Task);
        _writes.Enqueue(all.Task);

        MarkRead(control, 12);
        MarkRead(control, 0);
        if (!late)
        {
            await control.InvokeAsync(() => own.SetException(new SessionExpiredException()));
            AssertRefused(control, true);
        }
        Task unanswered = new TaskCompletionSource().Task;
        _counts.Enqueue(unanswered);
        _feedAnswer = unanswered;
        await control.InvokeAsync(all.SetResult);
        if (late) await control.InvokeAsync(() => own.SetException(new SessionExpiredException()));

        AssertRefused(control, false);
        Unread(control).Should().Be(0);
    }

    /// <summary>The second press is the same mark as the first, whose refusal it does not bring back. Its own is said: it
    /// was made after the other control's save, so nothing on the screen answers it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARefusedMarkAllRead_IsNotSaidOnceTheOtherControlsIsSaved_AlsoAfterASecondPress(bool byTheBell)
    {
        (IRenderedComponent<NotificationBell> bell, IRenderedComponent<NotificationsPage> page) = RenderNotifications();
        IRenderedComponent<IComponent> control = byTheBell ? bell : page, other = byTheBell ? page : bell;
        TaskCompletionSource first = new(), second = new();
        _writes.Enqueue(first.Task);
        MarkRead(control, 0);
        MarkRead(other, 0);
        _writes.Enqueue(second.Task);
        MarkRead(control, 0);
        _writes.Should().BeEmpty("the second press is sent");

        await control.InvokeAsync(() => first.SetException(new SessionExpiredException()));
        AssertRefused(control, false);
        await control.InvokeAsync(() => second.SetException(new SessionExpiredException()));
        AssertRefused(control, true);
    }

    // ── A list's page and the menu of a card on it ───────────────────────────────

    private async Task<IRenderedComponent<CustomListPage>> RenderListWithMenuOfStory2Async()
    {
        Script<ICustomListWriteService>()
            .On(nameof(ICustomListReadService.GetListDetailAsync), _ => _listReadFailure is null
                ? Task.FromResult<CustomListDetailDto?>(_listDeleted ? null : new(ListId, "Shelf", false, DateTime.UtcNow, Viewer, "owner", _onList.Count))
                : Task.FromException<CustomListDetailDto?>(_listReadFailure))
            .On(nameof(ICustomListReadService.GetListHiddenMatureAsync), _ => Task.FromResult<IReadOnlyList<GatedMetadataDto>>([]))
            .On(nameof(ICustomListReadService.GetListStoryIdsAsync), _ => Task.FromResult<IReadOnlyList<int>>([.. _onList]))
            .On(nameof(ICustomListReadService.GetMyListMembershipsAsync), args =>
                Task.FromResult(new List<CustomListMembershipDto> { new(ListId, "Shelf", _onList.Contains((int)args[0]!)), new(8, "Other", false) }))
            .On(nameof(ICustomListWriteService.AddStoryAsync), args => WriteAsync(() => { if ((int)args[0]! == ListId) _onList.Add((int)args[1]!); }))
            .On(nameof(ICustomListWriteService.RemoveStoryAsync), args => WriteAsync(() => _onList.Remove((int)args[1]!)));
        Script<IStoryReadService>().On(nameof(IStoryReadService.GetListingsByIdsAsync), args => Task.FromResult(
            ((IReadOnlyList<int>)args[0]!).Select(id => StoryListingTestSupport.MakeStory(id)).ToArray()));
        IRenderedComponent<CustomListPage> page = Render<CascadingValue<SaveBroadcast>>(p => p
                .Add(c => c.Value, new SaveBroadcast()).AddChildContent<CustomListPage>(list => list.Add(c => c.ListId, ListId)))
            .FindComponent<CustomListPage>();
        await OpenMenuOf2Async(page);
        return page;
    }

    private static async Task OpenMenuOf2Async(IRenderedComponent<CustomListPage> page)
    {
        await page.FindAll("[aria-label='Story options']")[1].ClickAsync(new());
        await page.Find("[aria-label='Add to list']").ClickAsync(new());
    }

    private static string Cards(IRenderedComponent<CustomListPage> page) =>
        string.Join(' ', page.FindComponents<StoryCard>().Select(c => c.Instance.Story.StoryId))
        + " of " + Regex.Match(page.Markup, @"· (\d) stor").Groups[1].Value;

    private static void Tick(IRenderedComponent<CustomListPage> page, string list = "Shelf") => page.Find($"[aria-label='Toggle list {list}']").Click();

    private static void Remove2(IRenderedComponent<CustomListPage> page) => page.Find("[aria-label='Remove Story 2 from list']").Click();

    private static void Add2(IRenderedComponent<CustomListPage> page) => page.InvokeAsync(() =>
        page.FindComponent<StoryTitlePicker>().Instance.OnStorySelected.InvokeAsync(new StoryTitleSearchDto(2, "Story 2", null)));

    private static void CloseMenu(IRenderedComponent<CustomListPage> page) => page.Find("[data-flyout-catcher]").Click();

    /// <summary>Not before: a story taken off and put back would move on the page with its menu open, and lose the focus.</summary>
    [Fact]
    public async Task AStoryTakenOffThroughItsCard_LeavesTheListAndItsCount_OnceTheMenuIsClosed()
    {
        IRenderedComponent<CustomListPage> page = await RenderListWithMenuOfStory2Async();
        TaskCompletionSource other = new();

        Tick(page);
        page.Find("[aria-label='New list']").Click();
        page.Find("[aria-label='New list name']").Input("Half typed");
        _writes.Enqueue(other.Task);
        Tick(page, "Other");
        await page.InvokeAsync(() => other.SetException(new SessionExpiredException()));

        Cards(page).Should().Be("1 2 3 of 3");
        page.Find("[aria-label='New list name']").GetAttribute("value").Should().Be("Half typed");
        AssertRefused(page, true);
        CloseMenu(page);

        Cards(page).Should().Be("1 3 of 2");
    }

    [Fact]
    public async Task AStoryTakenOff_LeavesTheList_ThoughItsMenuWasClosedBeforeTheAnswer()
    {
        IRenderedComponent<CustomListPage> page = await RenderListWithMenuOfStory2Async();
        TaskCompletionSource write = new();
        _writes.Enqueue(write.Task);

        Tick(page);
        CloseMenu(page);
        await page.InvokeAsync(write.SetResult);

        Cards(page).Should().Be("1 3 of 2");
    }

    /// <summary>By another card's Remove, answered only once the menu is open: what is typed there is about the story, not
    /// about the list, which may have been deleted.</summary>
    [Theory]
    [InlineData(false, "2 3 of 1", "3 of 1")]
    [InlineData(true, "1 2 3 of 3", " of ")] // the page itself goes, so it stays whole until then
    public async Task ACardWithAnOpenMenu_OutlastsAReloadWithoutItsStory_UntilTheMenuIsClosed(bool listDeleted, string open, string closed)
    {
        IRenderedComponent<CustomListPage> page = await RenderListWithMenuOfStory2Async();
        CloseMenu(page);
        TaskCompletionSource write = new();
        _writes.Enqueue(write.Task);
        page.Find("[aria-label='Remove Story 1 from list']").Click();
        await OpenMenuOf2Async(page);
        page.Find("[aria-label='New list']").Click();
        page.Find("[aria-label='New list name']").Input("Half typed");
        _onList.Remove(2); // in another tab
        _listDeleted = listDeleted;

        await page.InvokeAsync(() =>
        {
            if (listDeleted) write.SetException(new KeyNotFoundException());
            else write.SetResult();
        });

        Cards(page).Should().Be(open);
        page.Find("[aria-label='New list name']").GetAttribute("value").Should().Be("Half typed");
        page.FindAll("[aria-label='Remove Story 2 from list']").Should().HaveCount(listDeleted ? 1 : 0, "it is off a list that is still there");
        page.FindAll("[role=alert]").Should().HaveCount(listDeleted ? 1 : 0);
        CloseMenu(page);

        Cards(page).Should().Be(closed);
        page.FindAll("[role=alert]").Should().HaveCount(listDeleted ? 1 : 0);
        page.Markup.Contains("This list doesn't exist").Should().Be(listDeleted);
    }

    [Fact]
    public async Task AStoryPutBackThroughItsCard_JoinsTheListAsItIsByThen()
    {
        _onList.Remove(3);
        IRenderedComponent<CustomListPage> page = await RenderListWithMenuOfStory2Async();
        _listReadFailure = new SessionExpiredException();
        Tick(page); // taken off, but the list cannot be read again, so the card stays
        CloseMenu(page);
        Cards(page).Should().Be("1 2 of 2");
        page.Markup.Should().Contain("Your action went through, but what this page shows is out of date.");
        _listReadFailure = null;
        _onList.Add(3);

        await OpenMenuOf2Async(page);
        Tick(page);
        CloseMenu(page);

        Cards(page).Should().Be("1 3 2 of 3");
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task ARefusedAddOrRemove_GoesOnceTheCardsMenuHasSavedTheSame(bool add, bool late)
    {
        IRenderedComponent<CustomListPage> page = await RenderListWithMenuOfStory2Async();
        if (add) Tick(page); // taken off, and put back below
        TaskCompletionSource write = new();
        _writes.Enqueue(write.Task);

        if (add) Add2(page);
        else Remove2(page);
        if (!late)
        {
            await page.InvokeAsync(() => write.SetException(new SessionExpiredException()));
            AssertRefused(page, true);
        }
        Tick(page);
        CloseMenu(page);
        if (late) await page.InvokeAsync(() => write.SetException(new SessionExpiredException()));

        AssertRefused(page, false);
        Cards(page).Should().Be(add ? "1 3 2 of 3" : "1 3 of 2");
    }

    /// <summary>The page takes a second press of the same until it has read the list again, and the first's refusal does
    /// not come back with it. The second's own is said.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARefusedAddOrRemove_IsNotSaidOnceTheCardsMenuHasSavedTheSame_AlsoAfterASecondPress(bool add)
    {
        IRenderedComponent<CustomListPage> page = await RenderListWithMenuOfStory2Async();
        if (add) Tick(page); // taken off, and put back below
        Action<IRenderedComponent<CustomListPage>> press = add ? Add2 : Remove2;
        TaskCompletionSource first = new(), second = new();
        _writes.Enqueue(first.Task);
        press(page);
        Tick(page);
        _listReadFailure = new InvalidOperationException(); // so the page shows the list as it was
        CloseMenu(page);
        _writes.Enqueue(second.Task);
        press(page);
        _writes.Should().BeEmpty("the second press is sent");

        await page.InvokeAsync(() => first.SetException(new SessionExpiredException()));
        AssertRefused(page, false);
        await page.InvokeAsync(() => second.SetException(new SessionExpiredException()));
        AssertRefused(page, true);
    }

    /// <summary>What the menu tells as it closes is what is stored by then, not a tick of its own that the page has
    /// undone since, for which the page would let go of a refusal that still holds.</summary>
    [Fact]
    public async Task AStoryPutBackByThePageUnderAnOpenMenu_IsTickedThere_AndNoLongerToldAsTakenOff()
    {
        IRenderedComponent<CustomListPage> page = await RenderListWithMenuOfStory2Async();
        Tick(page);

        Add2(page);
        page.Find("[aria-label='Toggle list Shelf']").TextContent.Should().Contain("✓");
        _writes.Enqueue(Task.FromException(new SessionExpiredException()));
        Remove2(page);
        CloseMenu(page);

        AssertRefused(page, true);
        Cards(page).Should().Be("1 3 2 of 3");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARefusedTick_GoesOnceThePageHasTakenTheStoryOff(bool late)
    {
        IRenderedComponent<CustomListPage> page = await RenderListWithMenuOfStory2Async();
        IRenderedComponent<AddToCustomListMenu> menu = page.FindComponent<AddToCustomListMenu>();
        TaskCompletionSource write = new();
        _writes.Enqueue(write.Task);

        Tick(page);
        if (!late)
        {
            await page.InvokeAsync(() => write.SetException(new SessionExpiredException()));
            AssertRefused(menu, true);
        }
        Remove2(page);
        if (late) await page.InvokeAsync(() => write.SetException(new SessionExpiredException()));

        AssertRefused(menu, false);
        menu.Find("[aria-label='Toggle list Shelf']").TextContent.Should().NotContain("✓");
    }

    // ── The messages badge and the messages page ─────────────────────────────────

    [Fact]
    public async Task AConversationOpened_LeavesTheBadge_WhateverACountAskedForBeforeItSays_AndAReplyCountsWhatCameInSince()
    {
        IMessagingWriteService service = ScriptedProxy.Create<IMessagingWriteService>(out ScriptedProxy script);
        script.On(nameof(IMessagingReadService.GetUnreadConversationCountAsync), _ => CountAsync(_unreadConversations))
            .On(nameof(IMessagingReadService.GetConversationsAsync), _ => Task.FromResult<IReadOnlyList<ConversationSummaryDto>>([]))
            .On(nameof(IMessagingReadService.GetConversationThreadAsync), _ => Task.FromResult(new ConversationThreadDto(1, "Hello", null, [], 0, false)))
            .On(nameof(IMessagingWriteService.MarkConversationReadAsync), _ => WriteAsync(() => _unreadConversations--))
            .On(nameof(IMessagingWriteService.SendMessageAsync), _ =>
                Task.FromResult(new MessageDto(1, 1, Viewer, "viewer", "/img/default-avatar.svg", "", DateTime.UtcNow, true)));
        Services.AddSingleton(service).AddSingleton<IMessagingReadService>(service);
        TaskCompletionSource count = new();
        _counts.Enqueue(count.Task);

        IRenderedComponent<CascadingValue<SaveBroadcast>> cut = Render<CascadingValue<SaveBroadcast>>(p => p
            .Add(c => c.Value, new SaveBroadcast()).AddChildContent<MessagesNavLink>()
            .AddChildContent<MessagesPage>(page => page.Add(c => c.ConversationId, 1)));

        cut.Find("a[href='/messages']").GetAttribute("aria-label").Should().Be("Messages — 1 unread");
        await cut.InvokeAsync(count.SetResult);
        cut.Find("a[href='/messages']").GetAttribute("aria-label").Should().Be("Messages — 1 unread");

        _unreadConversations = 3; // a message has come in since in this one, which the reply brings into the thread, and in another
        await cut.InvokeAsync(() => cut.FindComponent<MessageThread>().Instance.OnSendReply.InvokeAsync("<p>Hi</p>"));
        cut.Find("a[href='/messages']").GetAttribute("aria-label").Should().Be("Messages — 2 unread");
    }
}
