using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Regression tests for <see cref="NotificationBell"/> (WU-TagFanon). The bell is
/// an injection-free AuthorizeView wrapper: an ANONYMOUS render must construct nothing that
/// resolves notification services — that gap is exactly what let an anonymous WASM render call
/// the RequireAuthorization() endpoint and crash the chrome error boundary (fixed 2026-07-13,
/// previously unpinned). Tier: RazorComponents (bUnit).
/// </summary>
public class NotificationBellTests : BunitContext
{
    [Fact]
    public void AnonymousRender_ProducesNothing_AndResolvesNoServices()
    {
        // Deliberately NO INotificationReadService/WriteService registration: if the anonymous
        // path constructed NotificationBellInner, bUnit would throw missing-service.
        this.AddAuthorization(); // defaults to unauthenticated

        IRenderedComponent<NotificationBell> cut = Render<NotificationBell>();

        cut.Markup.Trim().Should().BeEmpty("an anonymous viewer gets no bell and no service resolution");
    }

    [Fact]
    public void AuthorizedRender_ShowsUnreadBadge_FromTheFake()
    {
        FakeNotificationWriteService fake = new() { UnreadCount = 4 };
        Services.AddSingleton<INotificationReadService>(fake);
        Services.AddSingleton<INotificationWriteService>(fake);
        // NotificationBellInner injects PersistentComponentState (manual persistence API — it is
        // MainLayout chrome and must not use [PersistentState]; see PersistentStateTestSupport).
        this.AddPersistentComponentState();
        this.AddAuthorization().SetAuthorized("SeedReader");

        IRenderedComponent<NotificationBell> cut = Render<NotificationBell>();

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("4", "the unread badge renders from the read service"));
    }

    [Fact]
    public void AuthorizedRender_Navigates_RefreshesUnreadCount()
    {
        // WU-AccountEnforcement: NotificationBellInner's header comment always claimed "refresh
        // on mount / navigation", but nothing ever subscribed to LocationChanged — a notification
        // landing mid-session (e.g. the account-status moderator notifications
        // AccountStatusBanner now surfaces alongside) stayed invisible until the next full page
        // load. This pins the fix: a second in-app navigation must re-query the count.
        FakeNotificationWriteService fake = new() { UnreadCount = 2 };
        Services.AddSingleton<INotificationReadService>(fake);
        Services.AddSingleton<INotificationWriteService>(fake);
        Services.AddLogging();
        this.AddPersistentComponentState();
        this.AddAuthorization().SetAuthorized("SeedReader");

        IRenderedComponent<NotificationBell> cut = Render<NotificationBell>();
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("2"));

        // A moderator-fired notification lands server-side between the initial mount and the
        // next in-app navigation.
        fake.UnreadCount = 5;
        Services.GetRequiredService<NavigationManager>().NavigateTo("/somewhere-else");

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("5"));
    }

    [Fact]
    public void ARefusedMarkRead_KeepsTheCountAndTheFlyout_AndSaysWhyInIt()
    {
        // An expired session's refusal once escaped ActivateAsync into MainLayout's chrome boundary.
        FakeNotificationWriteService fake = new()
        {
            UnreadCount = 1,
            Notifications = [new NotificationDto(7, NotificationTypeEnum.NewFollowerOnYou, NotificationCategoryEnum.YourProfile,
                3, "AuthorAlpha", null, "/user/3", 3, IsRead: false, DateTime.UtcNow, Collapsed: false)],
            WriteFailure = new SessionExpiredException(),
        };
        Services.AddSingleton<INotificationReadService>(fake);
        Services.AddSingleton<INotificationWriteService>(fake);
        this.AddPersistentComponentState();
        this.AddAuthorization().SetAuthorized("SeedReader");
        IRenderedComponent<NotificationBell> cut = Render<NotificationBell>();
        cut.WaitForAssertion(() => cut.Find("button[aria-label='1 unread notifications']"));

        cut.Find("button[aria-label='1 unread notifications']").Click();
        cut.FindAll("button").Single(b => b.TextContent.Contains("AuthorAlpha")).Click();

        cut.FindAll("button").Should().Contain(b => b.TextContent.Trim() == "Mark all read", "the flyout stays open");
        cut.Find("[role='alert']").TextContent.Should().Contain(new SessionExpiredException().Message);
        cut.FindAll("a").Should().Contain(a => a.TextContent.Trim() == "Sign in");
        Services.GetRequiredService<NavigationManager>().Uri.Should().NotContain("/user/3");
    }

    /// <summary>A refusal put the count back to what it was at the click, which another row's unconfirmed
    /// click had already lowered.</summary>
    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(false, true, 2)]
    [InlineData(true, false, 2)]
    [InlineData(true, true, 3)]
    public void TwoQuickMarkReads_TheBadgeEndsAtWhatTheServerAccepted(bool firstRefused, bool secondRefused, int unread)
    {
        static NotificationDto row(long id, string who) => new(id, NotificationTypeEnum.NewFollowerOnYou,
            NotificationCategoryEnum.YourProfile, 3, who, null, null, 3, IsRead: false, DateTime.UtcNow, Collapsed: false);
        FakeNotificationWriteService fake = new()
        {
            UnreadCount = 3,
            Notifications = [row(7, "AuthorAlpha"), row(8, "AuthorBeta"), row(9, "AuthorGamma")],
        };
        TaskCompletionSource firstWrite = new(), secondWrite = new();
        fake.Writes.Enqueue(firstWrite.Task);
        fake.Writes.Enqueue(secondWrite.Task);
        Services.AddSingleton<INotificationReadService>(fake);
        Services.AddSingleton<INotificationWriteService>(fake);
        this.AddPersistentComponentState();
        this.AddAuthorization().SetAuthorized("SeedReader");
        IRenderedComponent<NotificationBell> cut = Render<NotificationBell>();
        cut.WaitForElement("button[aria-label='3 unread notifications']").Click();
        void click(string who) => cut.FindAll("button").Single(b => b.TextContent.Contains(who)).Click();
        static void end(TaskCompletionSource write, bool refused)
        {
            if (refused) write.SetException(new SessionExpiredException()); else write.SetResult();
        }

        click("AuthorAlpha");
        click("AuthorBeta");
        end(firstWrite, firstRefused);
        end(secondWrite, secondRefused);

        cut.WaitForElement($"button[aria-label='{unread} unread notifications']");
    }
}
