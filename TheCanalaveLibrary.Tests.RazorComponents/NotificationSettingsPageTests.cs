using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="NotificationSettingsPage"/> — the page's first bUnit coverage,
/// added with its "Private messages" section (owner ruling, WU-PrivateMessageEmail 2026-10-13: the
/// page is the one home of every optional email, each section read from its owning domain's service).
/// Pins that the section renders an Email toggle and no Collapsed toggle, reflects and writes
/// Messaging's value (never a notification setting), rolls back and explains a refused write, and
/// leaves the category rows as they were. Semantic output and service calls only, no CSS assertions
/// (testing.md §"What belongs in RazorComponents"). Tier: RazorComponents (bUnit, no host or DB).
/// </summary>
public class NotificationSettingsPageTests : BunitContext
{
    private const string PmToggleSelector = "input[aria-label='Email me about new private messages']";

    private readonly FakeNotificationWriteService _notifications = new()
    {
        Settings =
        [
            new NotificationSettingDto(NotificationTypeEnum.NewFollowerOnYou, NotificationCategoryEnum.YourProfile,
                "New Follower", "Someone followed you.", EmailEnabled: true, Collapsed: false),
        ],
    };

    private readonly FakeMessagingWriteService _messaging = new();

    public NotificationSettingsPageTests()
    {
        Services.AddScoped<INotificationWriteService>(_ => _notifications);
        Services.AddScoped<IMessagingWriteService>(_ => _messaging);
        this.AddAuthorization().SetAuthorized("TestUser");
    }

    private static IElement PrivateMessagesSection(IRenderedComponent<NotificationSettingsPage> cut) =>
        cut.Find("section[aria-labelledby='pm-email-heading']");

    [Fact]
    public void ThePrivateMessagesSection_HasAnEmailToggle_AndNoCollapsedToggle()
    {
        IRenderedComponent<NotificationSettingsPage> cut = Render<NotificationSettingsPage>();

        IElement section = PrivateMessagesSection(cut);
        section.QuerySelector("h2")!.TextContent.Trim().Should().Be("Private messages");
        section.QuerySelectorAll("input[type='checkbox']").Should().ContainSingle(
            "Collapsed is a notification-panel concern with no meaning for messages");
        section.TextContent.Should().Contain("Email").And.NotContain("Collapsed");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheToggle_ReflectsMessagingsOwnValue(bool stored)
    {
        _messaging.NewMessageEmailEnabled = stored;

        IRenderedComponent<NotificationSettingsPage> cut = Render<NotificationSettingsPage>();

        cut.Find(PmToggleSelector).HasAttribute("checked").Should().Be(stored);
        cut.Find(PmToggleSelector).GetAttribute("data-stores-at-once").Should().Be($"{stored}", "a lost change is put back to this");
        _messaging.GetNewMessageEmailCalls.Should().Be(1);
    }

    [Fact]
    public void Unchecking_WritesThroughMessaging_NotTheNotificationSettings()
    {
        IRenderedComponent<NotificationSettingsPage> cut = Render<NotificationSettingsPage>();

        cut.Find(PmToggleSelector).Change(false);

        _messaging.SetNewMessageEmailCalls.Should().Equal(false);
        _notifications.SettingCalls.Should().BeEmpty();
        cut.Find(PmToggleSelector).HasAttribute("checked").Should().BeFalse();
    }

    [Fact]
    public void ARefusedWrite_RollsTheToggleBack_AndSaysWhyInline()
    {
        _messaging.SetNewMessageEmailException = new SessionExpiredException();
        IRenderedComponent<NotificationSettingsPage> cut = Render<NotificationSettingsPage>();

        cut.Find(PmToggleSelector).Change(false);

        cut.Find(PmToggleSelector).HasAttribute("checked").Should().BeTrue("the write was refused, so the stored value stands");
        IElement section = PrivateMessagesSection(cut);
        section.QuerySelector("[role='alert']").Should().NotBeNull("a refusal is shown beside the toggle, not by the page boundary");
        section.QuerySelectorAll("a").Should().Contain(a => a.TextContent.Trim() == "Sign in");
    }

    [Fact]
    public void ARefusedCategoryToggle_ShowsTheSettingAsItWas_AndSaysWhyBesideIt()
    {
        _notifications.WriteFailure = new SessionExpiredException();
        IRenderedComponent<NotificationSettingsPage> cut = Render<NotificationSettingsPage>();
        IElement emailToggle() => cut.Find("section[aria-labelledby='cat-" + (int)NotificationCategoryEnum.YourProfile + "'] input[type='checkbox']");

        emailToggle().Change(false);

        emailToggle().HasAttribute("checked").Should().BeTrue("the write was refused, so the stored value stands");
        IElement row = cut.Find("section[aria-labelledby='cat-" + (int)NotificationCategoryEnum.YourProfile + "']");
        row.QuerySelector("[role='alert']").Should().NotBeNull("a refusal is shown beside the toggle, not by the page boundary");
        row.QuerySelectorAll("a").Should().Contain(a => a.TextContent.Trim() == "Sign in");
    }

    /// <summary>A refusal put the row back as it was drawn at the click, which already showed the other
    /// box's change while that was still being saved.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TwoQuickChangesToOneRow_EachBoxEndsAtWhatTheServerAccepted(bool emailRefused, bool collapsedRefused)
    {
        _notifications.Settings =
        [
            .. _notifications.Settings,
            new NotificationSettingDto(NotificationTypeEnum.NewVouchOnYou, NotificationCategoryEnum.YourProfile,
                "New Vouch", "Someone vouched for you.", EmailEnabled: true, Collapsed: false),
        ];
        TaskCompletionSource emailWrite = new(), collapsedWrite = new();
        _notifications.Writes.Enqueue(emailWrite.Task);
        _notifications.Writes.Enqueue(collapsedWrite.Task);
        IRenderedComponent<NotificationSettingsPage> cut = Render<NotificationSettingsPage>();
        IReadOnlyList<IElement> boxes() =>
            cut.FindAll("section[aria-labelledby='cat-" + (int)NotificationCategoryEnum.YourProfile + "'] input[type='checkbox']");
        // Email and Collapsed of the changed row, then of the other row, which stays as it was.
        void shouldShow(bool email, bool collapsed) => cut.WaitForAssertion(() =>
        {
            boxes().Select(b => b.HasAttribute("checked")).Should().Equal(email, collapsed, true, false);
            boxes().Select(b => b.GetAttribute("data-stores-at-once")).Should().Equal([$"{email}", $"{collapsed}", "True", "False"],
                "lost-changes.js puts a box back to this where a dropped connection took its change");
        });
        static void end(TaskCompletionSource write, bool refused)
        {
            if (refused) write.SetException(new SessionExpiredException()); else write.SetResult();
        }

        boxes()[0].Change(false);
        boxes()[1].Change(true);
        shouldShow(email: false, collapsed: true);
        _notifications.SettingCalls.Should().ContainSingle("one write at a time, so two clicks on one box land in order");

        end(emailWrite, emailRefused);
        shouldShow(email: emailRefused, collapsed: true);
        end(collapsedWrite, collapsedRefused);
        shouldShow(email: emailRefused, collapsed: !collapsedRefused);

        _notifications.SettingCalls.Should().Equal(
            [
                (NotificationTypeEnum.NewFollowerOnYou, false, null),
                (NotificationTypeEnum.NewFollowerOnYou, null, true),
            ],
            "a box sends its own value alone: the page's copy of the other may be old");
        cut.FindAll("[role='alert']").Should().HaveCount(emailRefused || collapsedRefused ? 1 : 0);
    }

    /// <summary>The message was cleared by a click alone, and this refusal comes after the last one.</summary>
    [Fact]
    public void ARefusedChange_FollowedByASavedOneToTheSameBox_LeavesNoMessage()
    {
        TaskCompletionSource firstWrite = new(), secondWrite = new();
        _notifications.Writes.Enqueue(firstWrite.Task);
        _notifications.Writes.Enqueue(secondWrite.Task);
        IRenderedComponent<NotificationSettingsPage> cut = Render<NotificationSettingsPage>();
        IElement emailToggle() => cut.Find("section[aria-labelledby='cat-" + (int)NotificationCategoryEnum.YourProfile + "'] input[type='checkbox']");

        emailToggle().Change(false);
        emailToggle().Change(true);
        firstWrite.SetException(new SessionExpiredException());
        cut.WaitForAssertion(() => cut.FindAll("[role='alert']").Should().ContainSingle());

        secondWrite.SetResult();
        cut.WaitForAssertion(() => cut.FindAll("[role='alert']").Should().BeEmpty("the box is saved as it was last left"));
        emailToggle().HasAttribute("checked").Should().BeTrue();
    }

    [Fact]
    public void TheToggle_IsDisabledWhileAWriteIsInFlight()
    {
        _messaging.SetNewMessageEmailGate = new TaskCompletionSource();
        IRenderedComponent<NotificationSettingsPage> cut = Render<NotificationSettingsPage>();

        cut.Find(PmToggleSelector).Change(false);
        cut.Find(PmToggleSelector).HasAttribute("disabled").Should().BeTrue("one write at a time");

        _messaging.SetNewMessageEmailGate.SetResult();
        cut.WaitForAssertion(() => cut.Find(PmToggleSelector).HasAttribute("disabled").Should().BeFalse());
        _messaging.SetNewMessageEmailCalls.Should().Equal(false);
    }

    [Fact]
    public void TheNotificationCategoryRows_StillRender()
    {
        IRenderedComponent<NotificationSettingsPage> cut = Render<NotificationSettingsPage>();

        cut.Markup.Should().Contain("New Follower");
        cut.FindAll("section").Should().HaveCount(2, "one notification category plus Private messages");
    }
}
