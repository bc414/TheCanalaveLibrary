using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="NotificationsPage"/>'s view, order and page controls when the feed they ask for is refused: the
/// refusal once replaced the whole page. Tier: RazorComponents (bUnit).
/// </summary>
public class NotificationsPageTests : BunitContext
{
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
}
