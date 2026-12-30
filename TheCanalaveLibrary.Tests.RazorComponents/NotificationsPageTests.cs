using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="NotificationsPage"/>'s controls when what they ask for is refused. Tier: RazorComponents (bUnit).
/// </summary>
public class NotificationsPageTests : BunitContext
{
    /// <summary>The refusal once replaced the whole page.</summary>
    [Theory]
    [InlineData("By category")]
    [InlineData("Oldest unread first")]
    public void ARefusedLoad_KeepsTheFeedAndItsControls_AndSaysWhy(string control)
    {
        FakeNotificationWriteService fake = new()
        {
            Notifications = [new NotificationDto(7, NotificationTypeEnum.NewFollowerOnYou, NotificationCategoryEnum.YourProfile,
                3, "AuthorAlpha", null, "/user/3", 3, IsRead: false, DateTime.UtcNow, Collapsed: false)],
        };
        Services.AddSingleton<INotificationWriteService>(fake);
        IRenderedComponent<NotificationsPage> cut = Render<NotificationsPage>();
        string? selected = cut.FindButton("By date").ClassName, unselected = cut.FindButton(control).ClassName;
        fake.FeedFailure = new SessionExpiredException();

        cut.FindButton(control).Click();

        cut.Find("[role='alert']").TextContent.Should().Contain("session has expired");
        cut.SignInLinks().Should().Be(1);
        cut.FindComponents<NotificationItem>().Should().ContainSingle();
        cut.FindButton("By date").ClassName.Should().Be(selected);
        cut.FindButton(control).ClassName.Should().Be(unselected);

        fake.FeedFailure = null;
        cut.FindButton(control).Click();

        cut.FindButton(control).ClassName.Should().Be(selected);
        cut.SignInLinks().Should().Be(0, "an accepted load clears the refusal");
    }

    /// <summary>The refusal once put back the row as it was at the click, unread, over the feed Mark all read
    /// had reloaded, and was said though the row was read.</summary>
    [Fact]
    public void ARefusedMarkRead_LeavesWhatMarkAllReadSaved()
    {
        NotificationDto unread = new(7, NotificationTypeEnum.NewFollowerOnYou, NotificationCategoryEnum.YourProfile,
            3, "AuthorAlpha", null, "/user/3", 3, IsRead: false, DateTime.UtcNow, Collapsed: false);
        FakeNotificationWriteService fake = new() { Notifications = [unread] };
        TaskCompletionSource write = new();
        fake.Writes.Enqueue(write.Task);
        Services.AddSingleton<INotificationWriteService>(fake);
        IRenderedComponent<NotificationsPage> cut = Render<NotificationsPage>();

        cut.FindComponent<NotificationItem>().Find("button").Click();
        fake.Notifications = [unread with { IsRead = true }];
        cut.FindButton("Mark all read").Click();
        write.SetException(new SessionExpiredException());

        cut.WaitForAssertion(() => Services.GetRequiredService<NavigationManager>().Uri.Should().EndWith("/user/3"));
        cut.FindAll("[role='alert']").Should().BeEmpty();
        cut.FindComponent<NotificationItem>().Instance.Notification.IsRead.Should().BeTrue();
    }
}
