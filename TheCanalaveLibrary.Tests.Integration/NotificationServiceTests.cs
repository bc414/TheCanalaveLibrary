using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Integration tests for <see cref="INotificationProducer"/>, <see cref="INotificationWriteService"/> and
/// <see cref="INotificationReadService"/> (WU22).
///
/// <para><b>What's tested:</b>
/// <list type="bullet">
///   <item>Generation — <c>NotifyNewFollowerAsync</c>/<c>NotifyNewVouchAsync</c> create correct rows.</item>
///   <item>Create-core invariants — drop-self (notifying oneself is a no-op) and dedup
///   (duplicate unread notification for the same type+source+related is skipped).</item>
///   <item>Read — <c>GetUnreadCountAsync</c>, <c>GetNotificationsAsync</c> (order, pagination).</item>
///   <item>Mutations — <c>MarkAsReadAsync</c> (single), <c>MarkAllAsReadAsync</c>.</item>
///   <item>Settings — <c>GetSettingsAsync</c> returns defaults; <c>SetSettingAsync</c> upserts and
///   deletes the sparse row when values return to default.</item>
///   <item>End-to-end — <c>FollowAsync</c> (through <c>ServerFollowingWriteService</c>) creates
///   a <c>NewFollowerOnYou</c> notification row for the target.</item>
/// </list>
/// </para>
///
/// Tier: <b>Integration</b> (real Testcontainers Postgres via <see cref="PostgresFixture"/>).
/// </summary>
[Collection("Postgres")]
public class NotificationServiceTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _actorId;
    private int _recipientId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _actorId = await SeedUserAsync();
        _recipientId = await SeedUserAsync();
        SetActiveUser(_actorId);
    }

    // ── NotifyNewFollowerAsync ───────────────────────────────────────────────────

    [Fact]
    public async Task NotifyNewFollowerAsync_CreatesNotificationForRecipient()
    {
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);

        Notification? row = await GetNotificationAsync(
            _recipientId, NotificationTypeEnum.NewFollowerOnYou, _actorId, _actorId);

        row.Should().NotBeNull("a NewFollowerOnYou notification must be created for the recipient");
        row!.IsRead.Should().BeFalse("newly created notifications are unread");
        row.SourceUserId.Should().Be(_actorId);
        row.RelatedEntityId.Should().Be(_actorId, "relatedEntityId is the follower's user id");
    }

    // ── NotifyNewVouchAsync ──────────────────────────────────────────────────────

    [Fact]
    public async Task NotifyNewVouchAsync_CreatesNotificationForRecipient()
    {
        await CallNotifyNewVouchAsync(_recipientId, _actorId);

        Notification? row = await GetNotificationAsync(
            _recipientId, NotificationTypeEnum.NewVouchOnYou, _actorId, _actorId);

        row.Should().NotBeNull("a NewVouchOnYou notification must be created for the recipient");
        row!.SourceUserId.Should().Be(_actorId);
        row.RelatedEntityId.Should().Be(_actorId, "relatedEntityId is the voucher's user id");
    }

    // ── Create-core: drop-self ────────────────────────────────────────────────────

    [Fact]
    public async Task NotifyNewFollowerAsync_DropsSelf_WhenRecipientEqualsSource()
    {
        // Scenario: actor notifies themselves (drop-self invariant).
        await CallNotifyNewFollowerAsync(_actorId, _actorId);

        Notification? row = await GetNotificationAsync(
            _actorId, NotificationTypeEnum.NewFollowerOnYou, _actorId, _actorId);

        row.Should().BeNull("drop-self: a user is never notified of their own action");
    }

    // ── Create-core: dedup ────────────────────────────────────────────────────────

    [Fact]
    public async Task NotifyNewFollowerAsync_Dedup_SecondCallSkippedWhileFirstUnread()
    {
        // First notification — should create.
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);

        // Second call with the same type + source + related — should be skipped (unread exists).
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);

        int count = await CountNotificationsAsync(
            _recipientId, NotificationTypeEnum.NewFollowerOnYou, _actorId);

        count.Should().Be(1, "dedup: second notification for the same unread event is skipped");
    }

    [Fact]
    public async Task NotifyNewFollowerAsync_AfterMarkAsRead_NewNotificationIsCreated()
    {
        // First notification, then mark it read, then re-notify — should create a new row.
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);
        SetActiveUser(_recipientId);
        await CallMarkAllAsReadAsync();

        SetActiveUser(_actorId);
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);

        int count = await CountNotificationsAsync(
            _recipientId, NotificationTypeEnum.NewFollowerOnYou, _actorId);

        count.Should().Be(2,
            "dedup only skips when an *unread* notification exists; a re-notify after marking read must produce a new row");
    }

    // ── GetUnreadCountAsync ──────────────────────────────────────────────────────

    [Fact]
    public async Task GetUnreadCountAsync_ReflectsUnreadNotifications()
    {
        // Seed two notifications for the recipient by two different actors.
        int actorB = await SeedUserAsync("NS-B");
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);
        await CallNotifyNewFollowerAsync(_recipientId, actorB);

        SetActiveUser(_recipientId);
        int count = await CallGetUnreadCountAsync();

        count.Should().BeGreaterThanOrEqualTo(2,
            "at least the two just-seeded notifications must be counted as unread");
    }

    [Fact]
    public async Task GetUnreadCountAsync_Anonymous_ReturnsZero()
    {
        Factory.Services.GetRequiredService<FakeActiveUserContext>().UserId = null;
        Factory.Services.GetRequiredService<FakeActiveUserContext>().IsAuthenticated = false;

        int count = await CallGetUnreadCountAsync();
        count.Should().Be(0);
    }

    // ── GetNotificationsAsync ────────────────────────────────────────────────────

    [Fact]
    public async Task GetNotificationsAsync_ReturnsNewestFirst()
    {
        int actorB = await SeedUserAsync("NS-C");

        // Two notifications for the recipient. Pin their timestamps explicitly — back-to-back
        // writes can land on the same instant (Windows' ~15 ms clock tick), so asserting on
        // creation order requires setting DateCreated, not sleeping and hoping the clock advanced.
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);
        await CallNotifyNewVouchAsync(_recipientId, actorB);
        await SetNotificationDateCreatedAsync(
            _recipientId, NotificationTypeEnum.NewFollowerOnYou, _actorId, DateTime.UtcNow.AddMinutes(-10));
        await SetNotificationDateCreatedAsync(
            _recipientId, NotificationTypeEnum.NewVouchOnYou, actorB, DateTime.UtcNow.AddMinutes(-5));

        SetActiveUser(_recipientId);
        NotificationDto[] dtos = await CallGetNotificationsAsync(page: 1, pageSize: 10);

        // Both should be present; the vouch (created last) must appear first.
        dtos.Should().ContainSingle(n =>
            n.NotificationTypeId == NotificationTypeEnum.NewVouchOnYou &&
            n.SourceUserId == actorB);

        int vouchIndex = Array.FindIndex(dtos, n =>
            n.NotificationTypeId == NotificationTypeEnum.NewVouchOnYou);
        int followIndex = Array.FindIndex(dtos, n =>
            n.NotificationTypeId == NotificationTypeEnum.NewFollowerOnYou &&
            n.SourceUserId == _actorId);

        vouchIndex.Should().BeGreaterThanOrEqualTo(0, "the vouch notification must be present");
        followIndex.Should().BeGreaterThanOrEqualTo(0, "the follow notification must be present");
        vouchIndex.Should().BeLessThan(followIndex, "newest notification must appear first");
    }

    [Fact]
    public async Task GetNotificationsAsync_ReturnsEffectiveCollapsed()
    {
        // NewFollowerOnYou has DefaultCollapsed = false in the seed data.
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);

        SetActiveUser(_recipientId);
        NotificationDto[] dtos = await CallGetNotificationsAsync(page: 1, pageSize: 10);

        NotificationDto? dto = dtos.FirstOrDefault(n =>
            n.NotificationTypeId == NotificationTypeEnum.NewFollowerOnYou);
        dto.Should().NotBeNull();
        dto!.Collapsed.Should().BeFalse("DefaultCollapsed for NewFollowerOnYou is false");
    }

    [Fact]
    public async Task EffectiveCollapsed_WithAnEmailOnlyOverride_FollowsADefaultFlip_AtTheFeedAndTheSettingsRead()
    {
        // The owner ruling's third read site (the feed) and the settings read, with a row PRESENT whose collapsed
        // column is NULL — the case the no-row test above cannot see. A coalesce fixed at one site and
        // missed at the other is the realistic failure. Every seeded type
        // defaults Collapsed = false, so the default is flipped to make a wrong coalesce visible.
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);
        SetActiveUser(_recipientId);
        await CallSetSettingAsync(NotificationTypeEnum.NewFollowerOnYou, emailEnabled: false, collapsed: false);
        UserNotificationSetting? row = await SettingRowAsync(_recipientId, NotificationTypeEnum.NewFollowerOnYou);
        row.Should().NotBeNull("email is overridden");
        row!.Collapsed.Should().BeNull("collapsed equals its default, so it is not pinned");

        // notification_types survives the Respawn reset (TablesToIgnore): restore in finally.
        await SetDefaultCollapsedAsync(NotificationTypeEnum.NewFollowerOnYou, true);
        try
        {
            NotificationDto feed = (await CallGetNotificationsAsync(page: 1, pageSize: 10))
                .Single(n => n.NotificationTypeId == NotificationTypeEnum.NewFollowerOnYou);
            feed.Collapsed.Should().BeTrue("a NULL collapsed column follows the type default, row or no row");

            NotificationSettingDto setting = (await CallGetSettingsAsync())
                .Single(s => s.TypeId == NotificationTypeEnum.NewFollowerOnYou);
            setting.Collapsed.Should().BeTrue();
            setting.EmailEnabled.Should().BeFalse();

            // An overridden collapsed wins over the (now true) default at the feed.
            await CallSetSettingAsync(NotificationTypeEnum.NewFollowerOnYou, emailEnabled: false, collapsed: false);
            (await SettingRowAsync(_recipientId, NotificationTypeEnum.NewFollowerOnYou))!.Collapsed.Should().BeFalse();
            (await CallGetNotificationsAsync(page: 1, pageSize: 10))
                .Single(n => n.NotificationTypeId == NotificationTypeEnum.NewFollowerOnYou)
                .Collapsed.Should().BeFalse();
        }
        finally
        {
            await SetDefaultCollapsedAsync(NotificationTypeEnum.NewFollowerOnYou, false);
        }
    }

    // ── MarkAsReadAsync ──────────────────────────────────────────────────────────

    [Fact]
    public async Task MarkAsReadAsync_MarksOnlyTheRequestedNotification()
    {
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);

        SetActiveUser(_recipientId);
        NotificationDto[] dtos = await CallGetNotificationsAsync(page: 1, pageSize: 10);
        NotificationDto target = dtos.First(n =>
            n.NotificationTypeId == NotificationTypeEnum.NewFollowerOnYou &&
            n.SourceUserId == _actorId);

        await CallMarkAsReadAsync(target.NotificationId);

        int unread = await CallGetUnreadCountAsync();
        // The specific notification must now be read.
        bool stillUnread = await IsNotificationUnreadAsync(target.NotificationId);
        stillUnread.Should().BeFalse("MarkAsReadAsync must flip IsRead to true");
    }

    [Fact]
    public async Task MarkAsReadAsync_CannotMarkAnotherUsersNotification()
    {
        // Seed a notification for _recipientId, then have _actorId try to mark it read.
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);

        SetActiveUser(_recipientId);
        NotificationDto[] dtos = await CallGetNotificationsAsync(page: 1, pageSize: 10);
        long notificationId = dtos.First(n =>
            n.NotificationTypeId == NotificationTypeEnum.NewFollowerOnYou &&
            n.SourceUserId == _actorId).NotificationId;

        // Switch to actor and try to mark the recipient's notification read.
        SetActiveUser(_actorId);
        await CallMarkAsReadAsync(notificationId);

        // The notification must still be unread for the recipient.
        bool stillUnread = await IsNotificationUnreadAsync(notificationId);
        stillUnread.Should().BeTrue(
            "MarkAsReadAsync must be scoped to the current user — cannot mark another user's notification");
    }

    // ── MarkAllAsReadAsync ───────────────────────────────────────────────────────

    [Fact]
    public async Task MarkAllAsReadAsync_ClearsAllUnreadForCurrentUser()
    {
        int actorB = await SeedUserAsync("NS-D");
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);
        await CallNotifyNewVouchAsync(_recipientId, actorB);

        SetActiveUser(_recipientId);
        await CallMarkAllAsReadAsync();

        int count = await CallGetUnreadCountAsync();
        count.Should().Be(0, "MarkAllAsReadAsync must clear all unread notifications for the current user");
    }

    [Fact]
    public async Task MarkAllAsReadAsync_LeavesOneThatCameInAfterTheFeedWasRead_ThroughTheWasmClient()
    {
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);
        await CallNotifyNewVouchAsync(_recipientId, _actorId);
        SetActiveUser(_recipientId);
        ClientNotificationWriteService client = new(Factory.CreateClient());
        NotificationFeedDto feed = await client.GetFeedAsync(page: 2, pageSize: 1, NotificationFeedOrder.NewestFirst);
        feed.Items.Should().ContainSingle().Which.NotificationId.Should().BeLessThan(feed.NewestId, "the newest is on page 1");
        await CallNotifyNewFollowerAsync(_recipientId, await SeedUserAsync("NS-E"));

        await client.MarkAllAsReadAsync(feed.NewestId);

        (await client.GetNotificationsAsync(1, 10)).Select(n => n.IsRead).Should().Equal(false, true, true);
    }

    [Fact]
    public async Task MarkAllAsReadAsync_LeavesOneStillBeingStoredWhenTheFeedWasRead_AndTheOneMadeAfterIt()
    {
        int actorB = await SeedUserAsync("NS-F");
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);
        SetActiveUser(_recipientId);
        ClientNotificationWriteService client = new(Factory.CreateClient());
        NotificationFeedDto feed = null!;

        await WhileBeingStoredAsync<ServerNotificationWriteService>(
            first: s => s.NotifyNewVouchAsync(_recipientId, _actorId),
            second: () => CallNotifyNewFollowerAsync(_recipientId, actorB),
            meanwhile: async () => feed = await CallGetFeedAsync());
        await client.MarkAllAsReadAsync(feed.NewestId);

        NotificationDto[] stored = await client.GetNotificationsAsync(1, 10);
        stored.Should().HaveCount(3);
        stored.Where(n => n.IsRead).Select(n => n.NotificationId).Should().Equal(feed.Items.Select(n => n.NotificationId),
            "only what the feed showed is marked");
        (await CallGetFeedAsync()).NewestId.Should().Be(stored[0].NotificationId, "the next Mark all read takes in both");
    }

    // ── Settings: GetSettingsAsync ───────────────────────────────────────────────

    [Fact]
    public async Task GetSettingsAsync_ReturnsDefaults_WhenNoOverrideExists()
    {
        SetActiveUser(_recipientId);
        NotificationSettingDto[] settings = await CallGetSettingsAsync();

        settings.Should().NotBeEmpty("all seeded notification types must be returned");

        NotificationSettingDto? followerSetting = settings.FirstOrDefault(
            s => s.TypeId == NotificationTypeEnum.NewFollowerOnYou);
        followerSetting.Should().NotBeNull();
        followerSetting!.EmailEnabled.Should().BeTrue(
            "NewFollowerOnYou has DefaultEmailEnabled = true in the seed data");
        followerSetting.Collapsed.Should().BeFalse(
            "NewFollowerOnYou has DefaultCollapsed = false in the seed data");
    }

    // ── Settings: SetSettingAsync ────────────────────────────────────────────────

    [Fact]
    public async Task SetSettingAsync_CreatesOverrideRow()
    {
        SetActiveUser(_recipientId);
        // NewFollowerOnYou defaults: EmailEnabled = true, Collapsed = false.
        // Override to: EmailEnabled = false, Collapsed = true.
        await CallSetSettingAsync(NotificationTypeEnum.NewFollowerOnYou, emailEnabled: false, collapsed: true);

        NotificationSettingDto[] settings = await CallGetSettingsAsync();
        NotificationSettingDto? followerSetting =
            settings.FirstOrDefault(s => s.TypeId == NotificationTypeEnum.NewFollowerOnYou);

        followerSetting.Should().NotBeNull();
        followerSetting!.EmailEnabled.Should().BeFalse("override must be applied");
        followerSetting.Collapsed.Should().BeTrue("override must be applied");
    }

    [Fact]
    public async Task SetSettingAsync_DeletesOverrideRow_WhenValuesMatchDefault()
    {
        SetActiveUser(_recipientId);
        // Create an override first.
        await CallSetSettingAsync(NotificationTypeEnum.NewFollowerOnYou, emailEnabled: false, collapsed: true);

        // Now set back to defaults (EmailEnabled = true, Collapsed = false).
        await CallSetSettingAsync(NotificationTypeEnum.NewFollowerOnYou, emailEnabled: true, collapsed: false);

        NotificationSettingDto[] settings = await CallGetSettingsAsync();
        NotificationSettingDto? followerSetting =
            settings.FirstOrDefault(s => s.TypeId == NotificationTypeEnum.NewFollowerOnYou);

        followerSetting.Should().NotBeNull();
        (await SettingRowAsync(_recipientId, NotificationTypeEnum.NewFollowerOnYou)).Should().BeNull(
            "both fields at default must delete the override row, not keep an all-NULL one");
    }

    // ── Owner ruling: sparse per field (WU-NotificationCorrectness) ──────────────

    [Fact]
    public async Task SetSettingAsync_EachFieldCollapsesToNullOnItsOwn_RowGoesOnlyWhenBothAreDefault()
    {
        // NewFollowerOnYou defaults: EmailEnabled = true, Collapsed = false.
        SetActiveUser(_recipientId);

        await CallSetSettingAsync(NotificationTypeEnum.NewFollowerOnYou, emailEnabled: false, collapsed: true);
        UserNotificationSetting? row = await SettingRowAsync(_recipientId, NotificationTypeEnum.NewFollowerOnYou);
        row.Should().NotBeNull();
        row!.EmailEnabled.Should().BeFalse();
        row.Collapsed.Should().BeTrue();

        // Email back to its default: that column goes NULL, the Collapsed override survives, the row stays.
        await CallSetSettingAsync(NotificationTypeEnum.NewFollowerOnYou, emailEnabled: true, collapsed: true);
        row = await SettingRowAsync(_recipientId, NotificationTypeEnum.NewFollowerOnYou);
        row.Should().NotBeNull("Collapsed is still overridden");
        row!.EmailEnabled.Should().BeNull("a field equal to its default is stored as NULL, not as a pinned copy");
        row.Collapsed.Should().BeTrue();

        NotificationSettingDto dto = (await CallGetSettingsAsync()).Single(s => s.TypeId == NotificationTypeEnum.NewFollowerOnYou);
        dto.EmailEnabled.Should().BeTrue();
        dto.Collapsed.Should().BeTrue();

        // Both at default: the row goes.
        await CallSetSettingAsync(NotificationTypeEnum.NewFollowerOnYou, emailEnabled: true, collapsed: false);
        (await SettingRowAsync(_recipientId, NotificationTypeEnum.NewFollowerOnYou)).Should().BeNull();
    }

    [Fact]
    public async Task SetSettingAsync_OneFieldSent_ThroughTheWasmClient_KeepsTheOtherAsStored()
    {
        // A settings page left open while the email's own link unsubscribed: its Collapsed box used to send
        // the page's old copy of Email with it, which turned the email back on.
        await CallUnsubscribeAsync(_recipientId, NotificationTypeEnum.NewFollowerOnYou);
        SetActiveUser(_recipientId);
        ClientNotificationWriteService client = new(Factory.CreateClient());

        await client.SetSettingAsync(NotificationTypeEnum.NewFollowerOnYou, emailEnabled: null, collapsed: true);
        UserNotificationSetting? row = await SettingRowAsync(_recipientId, NotificationTypeEnum.NewFollowerOnYou);
        row!.EmailEnabled.Should().BeFalse("the page did not send it");
        row.Collapsed.Should().BeTrue();

        await client.SetSettingAsync(NotificationTypeEnum.NewFollowerOnYou, emailEnabled: true, collapsed: null);
        row = await SettingRowAsync(_recipientId, NotificationTypeEnum.NewFollowerOnYou);
        row!.EmailEnabled.Should().BeNull("the type's default");
        row.Collapsed.Should().BeTrue("the page did not send it");

        await client.SetSettingAsync(NotificationTypeEnum.NewFollowerOnYou, emailEnabled: null, collapsed: false);
        (await SettingRowAsync(_recipientId, NotificationTypeEnum.NewFollowerOnYou)).Should().BeNull(
            "both fields now follow their defaults");
    }

    [Fact]
    public async Task Unsubscribe_OnACollapsedType_WritesOnlyEmail_AndLeavesCollapsedAlone()
    {
        SetActiveUser(_recipientId);
        await CallSetSettingAsync(NotificationTypeEnum.NewFollowerOnYou, emailEnabled: true, collapsed: true);

        (await CallUnsubscribeAsync(_recipientId, NotificationTypeEnum.NewFollowerOnYou)).Should().Be(NotificationSettingUpsert.UnsubscribeResult.Applied);

        UserNotificationSetting? row = await SettingRowAsync(_recipientId, NotificationTypeEnum.NewFollowerOnYou);
        row.Should().NotBeNull();
        row!.EmailEnabled.Should().BeFalse("unsubscribe turns email off against a default-on type");
        row.Collapsed.Should().BeTrue("unsubscribe owns email_enabled only; the display override is untouched");
    }

    [Fact]
    public async Task Unsubscribe_WithNoRow_LeavesCollapsedNull_AndIsIdempotent()
    {
        (await CallUnsubscribeAsync(_recipientId, NotificationTypeEnum.NewFollowerOnYou)).Should().Be(NotificationSettingUpsert.UnsubscribeResult.Applied);
        (await CallUnsubscribeAsync(_recipientId, NotificationTypeEnum.NewFollowerOnYou)).Should().Be(NotificationSettingUpsert.UnsubscribeResult.Applied,
            "mail clients and link scanners re-POST the same link");

        UserNotificationSetting? row = await SettingRowAsync(_recipientId, NotificationTypeEnum.NewFollowerOnYou);
        row.Should().NotBeNull();
        row!.EmailEnabled.Should().BeFalse();
        row.Collapsed.Should().BeNull("Collapsed keeps tracking DefaultCollapsed — unsubscribe never pins it");
    }

    [Fact]
    public async Task Unsubscribe_OnADefaultOffType_DropsAnEmailOverride_AndTheRowWhenNothingIsLeft()
    {
        // NewVouchOnYou defaults EmailEnabled = false: turning email "off" means following the default.
        SetActiveUser(_recipientId);
        await CallSetSettingAsync(NotificationTypeEnum.NewVouchOnYou, emailEnabled: true, collapsed: false);
        (await SettingRowAsync(_recipientId, NotificationTypeEnum.NewVouchOnYou))!.EmailEnabled.Should().BeTrue();

        await CallUnsubscribeAsync(_recipientId, NotificationTypeEnum.NewVouchOnYou);
        (await SettingRowAsync(_recipientId, NotificationTypeEnum.NewVouchOnYou)).Should().BeNull(
            "email back at its (off) default and collapsed already NULL → no row");

        // With a Collapsed override present, only email_enabled goes NULL and the row stays.
        await CallSetSettingAsync(NotificationTypeEnum.NewVouchOnYou, emailEnabled: true, collapsed: true);
        await CallUnsubscribeAsync(_recipientId, NotificationTypeEnum.NewVouchOnYou);
        UserNotificationSetting? row = await SettingRowAsync(_recipientId, NotificationTypeEnum.NewVouchOnYou);
        row.Should().NotBeNull();
        row!.EmailEnabled.Should().BeNull();
        row.Collapsed.Should().BeTrue();

        // And with no row at all it is a no-op.
        await CallUnsubscribeAsync(_actorId, NotificationTypeEnum.NewVouchOnYou);
        (await SettingRowAsync(_actorId, NotificationTypeEnum.NewVouchOnYou)).Should().BeNull();
    }

    [Fact]
    public async Task Unsubscribe_ForADeletedAccount_WritesNothing_AndReportsTheUserGone()
    {
        // The token outlives the account (365 days; deletion is a hard delete). The default-on branch's
        // insert used to trip the user_id FK into a 500 (WU-NotificationCorrectness review fixes).
        int gone = await SeedUserAsync("NS-gone");
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            (await scope.ServiceProvider.GetRequiredService<UserDeletionService>().DeleteUserAsync(gone))
                .Should().BeTrue();
        }

        (await CallUnsubscribeAsync(gone, NotificationTypeEnum.NewFollowerOnYou))
            .Should().Be(NotificationSettingUpsert.UnsubscribeResult.UserGone, "default-on type: the conditional insert finds no user");
        (await CallUnsubscribeAsync(gone, NotificationTypeEnum.NewVouchOnYou))
            .Should().Be(NotificationSettingUpsert.UnsubscribeResult.UserGone, "default-off type: nothing to clear, and no account");
        (await SettingRowAsync(gone, NotificationTypeEnum.NewFollowerOnYou)).Should().BeNull();

        // A live account with nothing to clear is still the idempotent success.
        (await CallUnsubscribeAsync(_recipientId, NotificationTypeEnum.NewVouchOnYou))
            .Should().Be(NotificationSettingUpsert.UnsubscribeResult.Applied);
    }

    // ── Owner ruling applied: the settings upsert never 500s on a concurrent insert ──

    [Fact]
    public async Task Unsubscribe_ACompetingRowLandingBeforeTheInsert_StillSucceeds()
    {
        // The second of two concurrent unsubscribe POSTs (a mail client and a link scanner): the
        // competing writer's row appears after this writer found none and before it inserts. A
        // check-then-insert hits the primary key there and 500s; the ON CONFLICT upsert updates.
        var interceptor = new InterleavingCommandInterceptor(
            ConnectionString, "INSERT INTO user_notification_settings",
            $"INSERT INTO user_notification_settings (user_id, notification_type_id, email_enabled, collapsed) " +
            $"VALUES ({_recipientId}, {(short)NotificationTypeEnum.NewFollowerOnYou}, false, NULL)",
            interceptReaders: true);

        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerNotificationWriteService _, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerNotificationWriteService>(scope, ConnectionString, interceptor);
        await using (writeDb)
        {
            await using ReadOnlyApplicationDbContext readDb = await scope.ServiceProvider
                .GetRequiredService<IDbContextFactory<ReadOnlyApplicationDbContext>>().CreateDbContextAsync();

            (await NotificationSettingUpsert.UnsubscribeAsync(
                writeDb, readDb, _recipientId, NotificationTypeEnum.NewFollowerOnYou)).Should().Be(NotificationSettingUpsert.UnsubscribeResult.Applied);
        }

        interceptor.Fired.Should().BeTrue("the competing insert must have landed before the writer's own");
        UserNotificationSetting? row = await SettingRowAsync(_recipientId, NotificationTypeEnum.NewFollowerOnYou);
        row!.EmailEnabled.Should().BeFalse();
        row.Collapsed.Should().BeNull();
    }

    [Fact]
    public async Task SetSetting_ACompetingRowLandingBeforeTheInsert_IsOverwrittenNot500()
    {
        var interceptor = new InterleavingCommandInterceptor(
            ConnectionString, "INSERT INTO user_notification_settings",
            $"INSERT INTO user_notification_settings (user_id, notification_type_id, email_enabled, collapsed) " +
            $"VALUES ({_recipientId}, {(short)NotificationTypeEnum.NewFollowerOnYou}, false, NULL)",
            interceptReaders: true);

        SetActiveUser(_recipientId);
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerNotificationWriteService service, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerNotificationWriteService>(scope, ConnectionString, interceptor);
        await using (writeDb)
        {
            await service.SetSettingAsync(NotificationTypeEnum.NewFollowerOnYou, emailEnabled: true, collapsed: true);
        }

        interceptor.Fired.Should().BeTrue();
        UserNotificationSetting? row = await SettingRowAsync(_recipientId, NotificationTypeEnum.NewFollowerOnYou);
        row!.EmailEnabled.Should().BeNull("the call sent both fields, and email equals its default");
        row.Collapsed.Should().BeTrue();
    }

    /// <summary>A setting put back to its default is stored with the removal of its row or not at all.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASettingBackAtItsDefault_WhoseRowCannotBeRemoved_StaysAsItWas(bool byUnsubscribe)
    {
        NotificationTypeEnum type = byUnsubscribe ? NotificationTypeEnum.NewVouchOnYou : NotificationTypeEnum.NewFollowerOnYou; // off by default, and on
        SetActiveUser(_recipientId);
        await CallSetSettingAsync(type, emailEnabled: byUnsubscribe, collapsed: false);

        InterleavingCommandInterceptor fails = new(ConnectionString, "DELETE FROM user_notification_settings", failWith: new DbUpdateException("The statement failed."));
        using IServiceScope scope = Factory.Services.CreateScope();
        (ServerNotificationWriteService service, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerNotificationWriteService>(scope, ConnectionString, fails);
        await using ReadOnlyApplicationDbContext readDb = await scope.ServiceProvider
            .GetRequiredService<IDbContextFactory<ReadOnlyApplicationDbContext>>().CreateDbContextAsync();
        await using (writeDb)
            await FluentActions.Awaiting(() => byUnsubscribe
                    ? NotificationSettingUpsert.UnsubscribeAsync(writeDb, readDb, _recipientId, type)
                    : service.SetSettingAsync(type, emailEnabled: true, collapsed: null))
                .Should().ThrowAsync<DbUpdateException>();

        (await SettingRowAsync(_recipientId, type))!.EmailEnabled.Should().Be(byUnsubscribe);
    }

    // ── GetFeedAsync ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetFeedAsync_CountsAllNotificationsOfTheCurrentUser()
    {
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);
        await CallNotifyNewVouchAsync(_recipientId, _actorId);

        SetActiveUser(_recipientId);
        (await CallGetFeedAsync()).TotalCount.Should().Be(2, "exactly two notifications were seeded for the recipient");
    }

    [Fact]
    public async Task GetFeedAsync_AnonymousOrWithoutAny_IsEmpty()
    {
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);
        NotificationFeedDto empty = new([], 0, 0);

        SetActiveUser(_actorId);
        (await CallGetFeedAsync()).Should().BeEquivalentTo(empty);

        Factory.Services.GetRequiredService<FakeActiveUserContext>().UserId = null;
        Factory.Services.GetRequiredService<FakeActiveUserContext>().IsAuthenticated = false;

        (await CallGetFeedAsync()).Should().BeEquivalentTo(empty);
    }

    // ── WU33: Two-pass enrichment — SourceUserName ──────────────────────────────

    [Fact]
    public async Task GetNotificationsAsync_ReturnsSourceUserName_WhenSourceUserExists()
    {
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);

        SetActiveUser(_recipientId);
        NotificationDto[] dtos = await CallGetNotificationsAsync(1, 10);

        NotificationDto? n = dtos.FirstOrDefault(d =>
            d.NotificationTypeId == NotificationTypeEnum.NewFollowerOnYou);
        n.Should().NotBeNull();
        n!.SourceUserName.Should().NotBeNullOrEmpty(
            "SourceUserName must be resolved via LEFT JOIN when the source user exists");
        n.SourceUserId.Should().Be(_actorId);
    }

    // ── WU33: Two-pass enrichment — TargetTitle/TargetUrl (User kind) ───────────

    [Fact]
    public async Task GetNotificationsAsync_ReturnsTargetUrl_ForUserKindNotification()
    {
        // NewFollowerOnYou: RelatedEntityId = followerUserId (User kind).
        // TargetUrl must be /user/{actorId}; TargetTitle must be the actor's username.
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);

        SetActiveUser(_recipientId);
        NotificationDto[] dtos = await CallGetNotificationsAsync(1, 10);

        NotificationDto? n = dtos.FirstOrDefault(d =>
            d.NotificationTypeId == NotificationTypeEnum.NewFollowerOnYou);
        n.Should().NotBeNull();
        n!.TargetTitle.Should().NotBeNullOrEmpty(
            "TargetTitle must resolve to the actor's username for User-kind notifications");
        n.TargetUrl.Should().Be($"/user/{_actorId}",
            "TargetUrl for User-kind must be /user/{relatedEntityId}");
    }

    // ── WU33: Two-pass enrichment — null target for no-entity type ──────────────

    [Fact]
    public async Task GetNotificationsAsync_ReturnsNullTarget_ForSiteAnnouncementType()
    {
        // SiteAnnouncement maps to RelatedEntityKind.None — no batch-load, both fields null.
        // Seed via DbContext since no semantic write method exists yet.
        await SeedAnnouncementNotificationAsync(_recipientId);

        SetActiveUser(_recipientId);
        NotificationDto[] dtos = await CallGetNotificationsAsync(1, 10);

        NotificationDto? n = dtos.FirstOrDefault(d =>
            d.NotificationTypeId == NotificationTypeEnum.SiteAnnouncement);
        n.Should().NotBeNull("the seeded announcement row must appear in the feed");
        n!.TargetTitle.Should().BeNull(
            "SiteAnnouncement has no navigable target entity (RelatedEntityKind.None)");
        n.TargetUrl.Should().BeNull();
    }

    // ── WU33: OldestUnreadFirst ordering ──────────────────────────────────────────

    [Fact]
    public async Task GetNotificationsAsync_OldestUnreadFirst_PutsUnreadBeforeRead()
    {
        int actorB = await SeedUserAsync("NS-E");

        // First (older) notification: follow; second (newer): vouch. Pin both timestamps
        // explicitly so the ordering reflects the sort, not the wall clock (Windows' ~15 ms tick
        // can leave back-to-back writes on the same instant).
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);
        await CallNotifyNewVouchAsync(_recipientId, actorB);
        await SetNotificationDateCreatedAsync(
            _recipientId, NotificationTypeEnum.NewFollowerOnYou, _actorId, DateTime.UtcNow.AddMinutes(-10));
        await SetNotificationDateCreatedAsync(
            _recipientId, NotificationTypeEnum.NewVouchOnYou, actorB, DateTime.UtcNow.AddMinutes(-5));

        // Mark the older follow notification as read.
        SetActiveUser(_recipientId);
        NotificationDto[] initial = await CallGetNotificationsAsync(1, 10);
        NotificationDto follow = initial.First(n =>
            n.NotificationTypeId == NotificationTypeEnum.NewFollowerOnYou);
        await CallMarkAsReadAsync(follow.NotificationId);

        // OldestUnreadFirst: the unread vouch (newer but unread) must precede the read follow (older but read).
        NotificationDto[] ordered =
            await CallGetNotificationsAsync(1, 10, NotificationFeedOrder.OldestUnreadFirst);

        int vouchIdx  = Array.FindIndex(ordered, n => n.NotificationTypeId == NotificationTypeEnum.NewVouchOnYou);
        int followIdx = Array.FindIndex(ordered, n => n.NotificationTypeId == NotificationTypeEnum.NewFollowerOnYou);

        vouchIdx.Should().BeGreaterThanOrEqualTo(0);
        followIdx.Should().BeGreaterThanOrEqualTo(0);
        vouchIdx.Should().BeLessThan(followIdx,
            "OldestUnreadFirst: unread notifications must appear before read ones regardless of creation time");
    }

    [Fact]
    public async Task GetNotificationsAsync_OldestUnreadFirst_TiesOnTimestamp_PageByIdWithoutSkipOrRepeat()
    {
        // Fan-out rows are stamped microseconds apart and can tie on DateCreated. Pin two unread rows
        // to the same instant. Pinning the NEWER row first moves it ahead of the older one in the heap
        // (an UPDATE writes a new tuple), so without a unique tiebreak the database is free to return —
        // and does return — the tied rows newest-id first, or the same row on both pages.
        int actorB = await SeedUserAsync("NS-T");
        await CallNotifyNewFollowerAsync(_recipientId, _actorId);
        await CallNotifyNewVouchAsync(_recipientId, actorB);
        DateTime tie = DateTime.UtcNow.AddMinutes(-3);
        await SetNotificationDateCreatedAsync(_recipientId, NotificationTypeEnum.NewVouchOnYou, actorB, tie);
        await SetNotificationDateCreatedAsync(_recipientId, NotificationTypeEnum.NewFollowerOnYou, _actorId, tie);

        SetActiveUser(_recipientId);
        NotificationDto[] page1 = await CallGetNotificationsAsync(1, 1, NotificationFeedOrder.OldestUnreadFirst);
        NotificationDto[] page2 = await CallGetNotificationsAsync(2, 1, NotificationFeedOrder.OldestUnreadFirst);

        page1.Should().ContainSingle();
        page2.Should().ContainSingle();
        long first = page1[0].NotificationId, second = page2[0].NotificationId;
        second.Should().NotBe(first, "offset paging over a total order never repeats a row");
        first.Should().BeLessThan(second, "ties on (IsRead, DateCreated) are broken by ascending id");
    }

    // ── Owner ruling: a null source = no actor (WU-InertFeatures) ────────────────

    [Fact]
    public async Task NullSourcedNotification_IsDeliveredToTheRecipient_NotDropped()
    {
        // Any recipient: with no actor, drop-self has nobody to compare against — including the user
        // who happens to be the active one (the reporter submitting their own report).
        using (IServiceScope scope = Factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<INotificationProducer>()
                .NotifyReportReceivedAsync(_actorId, reportId: 42);

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = verify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Notification row = await db.Notifications.SingleAsync(n =>
            n.RecipientUserId == _actorId && n.NotificationTypeId == NotificationTypeEnum.ReportReceived);
        row.SourceUserId.Should().BeNull();
        row.RelatedEntityId.Should().Be(42);
    }

    [Fact]
    public async Task NullSourcedNotification_IdenticalUnreadPair_DedupsAgainstTheNullSource()
    {
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            INotificationProducer svc = scope.ServiceProvider.GetRequiredService<INotificationProducer>();
            await svc.NotifyReportResolvedAsync(_recipientId, reportId: 7);
            await svc.NotifyReportResolvedAsync(_recipientId, reportId: 7);
            await svc.NotifyReportResolvedAsync(_recipientId, reportId: 8);
        }

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = verify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        List<long> related = await db.Notifications
            .Where(n => n.RecipientUserId == _recipientId && n.NotificationTypeId == NotificationTypeEnum.ReportResolved)
            .Select(n => n.RelatedEntityId).ToListAsync();
        related.Should().BeEquivalentTo([7L, 8L],
            "the dedup key (type, source, related, unread) matches NULL to NULL, so the retried call " +
            "collapses while a different report id still lands");
    }

    [Fact]
    public async Task AccountWarning_TwoWhileTheFirstIsUnread_AreTwoRows()
    {
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            INotificationProducer svc = scope.ServiceProvider.GetRequiredService<INotificationProducer>();
            await svc.NotifyAccountWarningAsync(_recipientId);
            await svc.NotifyAccountWarningAsync(_recipientId);
        }

        using IServiceScope verify = Factory.Services.CreateScope();
        ApplicationDbContext db = verify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.Notifications.CountAsync(n => n.RecipientUserId == _recipientId
                && n.NotificationTypeId == NotificationTypeEnum.AccountWarning))
            .Should().Be(2, "D4: account actions are exempt from cross-existing dedup");
    }

    // ── related_entity_id is bigint ───────────────────────────────────────────────

    [Fact]
    public async Task RelatedEntityId_AboveIntRange_IsStored_AndNotSentWithoutATarget()
    {
        // A report id past int.MaxValue — the reason for the widen. ReportReceived maps to the None
        // kind, so the target stays null and the feed sends 0 for the id.
        const long bigReportId = 3_000_000_000;
        await SeedNotificationAsync(_recipientId, NotificationTypeEnum.ReportReceived, bigReportId);
        (await CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM notifications WHERE related_entity_id = {bigReportId}"))
            .Should().Be(1);

        SetActiveUser(_recipientId);
        NotificationDto[] dtos = await CallGetNotificationsAsync(1, 10);

        NotificationDto n = dtos.Single(d => d.NotificationTypeId == NotificationTypeEnum.ReportReceived);
        n.RelatedEntityId.Should().Be(0);
        n.TargetTitle.Should().BeNull();
        n.TargetUrl.Should().BeNull();
    }

    [Fact]
    public async Task StoryKindNotification_WithAnOutOfIntRangeId_ResolvesToNoTarget_WithoutThrowing()
    {
        // The enricher narrows each kind's id set to int (every kind has an int key); an id that
        // cannot be an int simply misses instead of overflowing or failing the query.
        await SeedNotificationAsync(_recipientId, NotificationTypeEnum.StoryApproved, 5_000_000_000);

        SetActiveUser(_recipientId);
        NotificationDto[] dtos = await CallGetNotificationsAsync(1, 10);

        NotificationDto n = dtos.Single(d => d.NotificationTypeId == NotificationTypeEnum.StoryApproved);
        n.TargetTitle.Should().BeNull();
        n.TargetUrl.Should().BeNull();
    }

    // ── End-to-end: FollowAsync → notification ───────────────────────────────────

    [Fact]
    public async Task FollowAsync_ThroughFollowingWriteService_CreatesNotificationForTarget()
    {
        // Call FollowAsync (wired seam from WU22) and verify the notification row appears.
        await CallFollowAsync(_recipientId);

        Notification? row = await GetNotificationAsync(
            _recipientId, NotificationTypeEnum.NewFollowerOnYou, _actorId, _actorId);

        row.Should().NotBeNull(
            "FollowAsync must create a NewFollowerOnYou notification for the followed user");
    }

    // ── helpers ──────────────────────────────────────────────────────────────────

    // ── Service call wrappers ─────────────────────────────────────────────────────

    private async Task CallNotifyNewFollowerAsync(int recipientId, int followerId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        INotificationProducer svc = scope.ServiceProvider.GetRequiredService<INotificationProducer>();
        await svc.NotifyNewFollowerAsync(recipientId, followerId);
    }

    private async Task CallNotifyNewVouchAsync(int recipientId, int voucherId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        INotificationProducer svc = scope.ServiceProvider.GetRequiredService<INotificationProducer>();
        await svc.NotifyNewVouchAsync(recipientId, voucherId);
    }

    private async Task<int> CallGetUnreadCountAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        INotificationReadService svc = scope.ServiceProvider.GetRequiredService<INotificationReadService>();
        return await svc.GetUnreadCountAsync();
    }

    private async Task<NotificationDto[]> CallGetNotificationsAsync(int page, int pageSize)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        INotificationReadService svc = scope.ServiceProvider.GetRequiredService<INotificationReadService>();
        return await svc.GetNotificationsAsync(page, pageSize);
    }

    private async Task<NotificationDto[]> CallGetNotificationsAsync(
        int page, int pageSize, NotificationFeedOrder order)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        INotificationReadService svc = scope.ServiceProvider.GetRequiredService<INotificationReadService>();
        return await svc.GetNotificationsAsync(page, pageSize, order);
    }

    private async Task<NotificationFeedDto> CallGetFeedAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        INotificationReadService svc = scope.ServiceProvider.GetRequiredService<INotificationReadService>();
        return await svc.GetFeedAsync(page: 1, pageSize: 10, NotificationFeedOrder.NewestFirst);
    }

    /// <summary>
    /// Seeds a raw <c>SiteAnnouncement</c> notification row directly via
    /// <see cref="ApplicationDbContext"/>. Used to test the RelatedEntityKind.None branch
    /// (no semantic write method exists for SiteAnnouncement yet).
    /// <c>RelatedEntityId = 0</c> — valid int, no FK constraint on the polymorphic column.
    /// <c>SourceUserId = null</c> — announcements have no actor.
    /// </summary>
    private async Task SeedAnnouncementNotificationAsync(int recipientId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Notifications.Add(new Notification
        {
            RecipientUserId    = recipientId,
            NotificationTypeId = NotificationTypeEnum.SiteAnnouncement,
            SourceUserId       = null,
            RelatedEntityId    = 0,
            IsRead             = false,
            DateCreated        = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Inserts a null-sourced notification with an arbitrary <paramref name="relatedEntityId"/> —
    /// for ids no producer could mint in a test (above <c>int.MaxValue</c>). The column has no FK.
    /// </summary>
    private async Task SeedNotificationAsync(int recipientId, NotificationTypeEnum type, long relatedEntityId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Notifications.Add(new Notification
        {
            RecipientUserId    = recipientId,
            NotificationTypeId = type,
            SourceUserId       = null,
            RelatedEntityId    = relatedEntityId,
            IsRead             = false,
            DateCreated        = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Pins a notification's <c>DateCreated</c> to a fixed instant so ordering tests assert the
    /// sort, not the wall clock. Back-to-back writes can land on the same timestamp (Windows'
    /// ~15 ms clock tick); setting the value explicitly is deterministic and replaces the old
    /// <c>Task.Delay</c>-and-hope hack.
    /// </summary>
    private async Task SetNotificationDateCreatedAsync(
        int recipientId, NotificationTypeEnum type, int sourceUserId, DateTime dateCreated)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Notification row = await db.Notifications.SingleAsync(n =>
            n.RecipientUserId == recipientId &&
            n.NotificationTypeId == type &&
            n.SourceUserId == sourceUserId);
        row.DateCreated = dateCreated;
        await db.SaveChangesAsync();
    }

    private async Task CallMarkAsReadAsync(long notificationId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        INotificationWriteService svc = scope.ServiceProvider.GetRequiredService<INotificationWriteService>();
        await svc.MarkAsReadAsync(notificationId);
    }

    private async Task CallMarkAllAsReadAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        INotificationWriteService svc = scope.ServiceProvider.GetRequiredService<INotificationWriteService>();
        await svc.MarkAllAsReadAsync(long.MaxValue);
    }

    private async Task<NotificationSettingDto[]> CallGetSettingsAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        INotificationReadService svc = scope.ServiceProvider.GetRequiredService<INotificationReadService>();
        return await svc.GetSettingsAsync();
    }

    private async Task CallSetSettingAsync(NotificationTypeEnum type, bool emailEnabled, bool collapsed)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        INotificationWriteService svc = scope.ServiceProvider.GetRequiredService<INotificationWriteService>();
        await svc.SetSettingAsync(type, emailEnabled, collapsed);
    }

    private async Task CallFollowAsync(int targetUserId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IFollowingWriteService svc = scope.ServiceProvider.GetRequiredService<IFollowingWriteService>();
        await svc.FollowAsync(targetUserId);
    }

    // ── DB assertion helpers ──────────────────────────────────────────────────────

    private async Task<Notification?> GetNotificationAsync(
        int recipientId, NotificationTypeEnum type, int sourceUserId, int relatedEntityId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Notifications.FirstOrDefaultAsync(n =>
            n.RecipientUserId == recipientId &&
            n.NotificationTypeId == type &&
            n.SourceUserId == sourceUserId &&
            n.RelatedEntityId == relatedEntityId);
    }

    private async Task<int> CountNotificationsAsync(
        int recipientId, NotificationTypeEnum type, int sourceUserId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Notifications.CountAsync(n =>
            n.RecipientUserId == recipientId &&
            n.NotificationTypeId == type &&
            n.SourceUserId == sourceUserId);
    }

    private async Task<bool> IsNotificationUnreadAsync(long notificationId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Notifications
            .Where(n => n.NotificationId == notificationId)
            .Select(n => !n.IsRead)
            .FirstOrDefaultAsync();
    }

    /// <summary>
    /// Flips a type's <c>DefaultCollapsed</c>. <c>notification_types</c> is in Respawn's
    /// <c>TablesToIgnore</c>, so every caller restores the seeded value in a <c>finally</c>.
    /// </summary>
    private async Task SetDefaultCollapsedAsync(NotificationTypeEnum type, bool collapsed)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.NotificationTypes.Where(t => t.NotificationTypeId == type)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.DefaultCollapsed, collapsed));
    }

    /// <summary>The raw stored row (per-field NULLs visible), or null when there is none.</summary>
    private async Task<UserNotificationSetting?> SettingRowAsync(int userId, NotificationTypeEnum type)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.UserNotificationSettings.AsNoTracking()
            .SingleOrDefaultAsync(s => s.UserId == userId && s.NotificationTypeId == type);
    }

    /// <summary>
    /// The one-click unsubscribe's write, for a user resolved from its signed token in production — so
    /// it takes the user id directly rather than the active user.
    /// </summary>
    private async Task<NotificationSettingUpsert.UnsubscribeResult> CallUnsubscribeAsync(int userId, NotificationTypeEnum type)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext writeDb = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using ReadOnlyApplicationDbContext readDb = await scope.ServiceProvider
            .GetRequiredService<IDbContextFactory<ReadOnlyApplicationDbContext>>().CreateDbContextAsync();
        return await NotificationSettingUpsert.UnsubscribeAsync(writeDb, readDb, userId, type);
    }
}
