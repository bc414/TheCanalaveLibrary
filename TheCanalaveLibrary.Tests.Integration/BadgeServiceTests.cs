using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Integration tests for <see cref="IBadgeWriteService"/> / <see cref="IBadgeReadService"/>
/// (WU36; no-tiers model WU-StatBadgeProducers). Covers: AwardAsync idempotency +
/// DisplayOrder assignment + EarnedCount tracking; SetDisplayOrderAsync visibility/ordering/
/// ownership guard; GetMyBadgesForCurationAsync ordering (visible first by DisplayOrder, then
/// hidden by SortOrder); profile projection filter (DisplayOrder > 0).
/// Badge seed rows (e.g. <see cref="SiteBadges.Recommender"/>) survive Respawn (badges is a
/// TablesToIgnore table). UserBadge rows are wiped on each reset — each test starts clean.
/// Uses Recommender + BetaReader as the two catalogue keys (RecommenderSilver is retired).
/// Tier: Integration (real Testcontainers Postgres via <see cref="PostgresFixture"/>).
/// </summary>
[Collection("Postgres")]
public class BadgeServiceTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _userId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _userId = await SeedUserAsync();
        SetActiveUser(_userId);
    }

    // ── AwardAsync ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AwardAsync_NewBadge_ReturnsTrue()
    {
        bool awarded = await CallAwardAsync(_userId, SiteBadges.Recommender, 1);

        awarded.Should().BeTrue("AwardAsync must return true when the badge is newly earned");
    }

    [Fact]
    public async Task AwardAsync_NewBadge_DefaultsToVisible()
    {
        await CallAwardAsync(_userId, SiteBadges.Recommender, 1);

        UserBadge? ub = await LoadUserBadgeAsync(_userId, SiteBadges.Recommender);
        ub.Should().NotBeNull();
        ub!.DisplayOrder.Should().BeGreaterThan(0, "newly-awarded badges must default to visible (DisplayOrder > 0)");
    }

    [Fact]
    public async Task AwardAsync_NewBadge_SetsEarnedCount()
    {
        await CallAwardAsync(_userId, SiteBadges.Recommender, 3);

        UserBadge? ub = await LoadUserBadgeAsync(_userId, SiteBadges.Recommender);
        ub!.EarnedCount.Should().Be(3, "EarnedCount must be set from the producer's counter value on first award");
    }

    [Fact]
    public async Task AwardAsync_FirstBadge_SetsDisplayOrderToOne()
    {
        await CallAwardAsync(_userId, SiteBadges.Recommender, 1);

        UserBadge? ub = await LoadUserBadgeAsync(_userId, SiteBadges.Recommender);
        ub!.DisplayOrder.Should().Be(1, "first badge earns DisplayOrder = 0+1 = 1");
    }

    [Fact]
    public async Task AwardAsync_SecondBadge_IncrementsDisplayOrder()
    {
        await CallAwardAsync(_userId, SiteBadges.Recommender, 1);
        await CallAwardAsync(_userId, SiteBadges.BetaReader, 1);

        UserBadge? ub = await LoadUserBadgeAsync(_userId, SiteBadges.BetaReader);
        ub!.DisplayOrder.Should().Be(2, "second badge earns DisplayOrder = max(1)+1 = 2");
    }

    [Fact]
    public async Task AwardAsync_AlreadyEarned_ReturnsFalse()
    {
        await CallAwardAsync(_userId, SiteBadges.Recommender, 1); // first
        bool awarded = await CallAwardAsync(_userId, SiteBadges.Recommender, 2); // repeat qualifying event

        awarded.Should().BeFalse("AwardAsync must return false when the badge was already earned (idempotent)");
    }

    [Fact]
    public async Task AwardAsync_AlreadyEarned_UpdatesEarnedCount()
    {
        await CallAwardAsync(_userId, SiteBadges.Recommender, 1);
        await CallAwardAsync(_userId, SiteBadges.Recommender, 4); // a later qualifying event

        UserBadge? ub = await LoadUserBadgeAsync(_userId, SiteBadges.Recommender);
        ub!.EarnedCount.Should().Be(4, "a repeat award call must keep EarnedCount in step with the producer's counter");
    }

    [Fact]
    public async Task AwardAsync_AlreadyEarned_DoesNotCreateDuplicateRow()
    {
        await CallAwardAsync(_userId, SiteBadges.Recommender, 1);
        await CallAwardAsync(_userId, SiteBadges.Recommender, 2); // duplicate

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        int count = await db.UserBadges
            .CountAsync(ub => ub.UserId == _userId && ub.BadgeKey == SiteBadges.Recommender);
        count.Should().Be(1, "idempotent AwardAsync must never insert a second row for the same user+badge");
    }

    // ── SetDisplayOrderAsync ──────────────────────────────────────────────────────

    [Fact]
    public async Task SetDisplayOrderAsync_SetsOrderForVisibleAndHidesOthers()
    {
        // Award two badges (both visible by default — DisplayOrder 1 and 2).
        await CallAwardAsync(_userId, SiteBadges.Recommender, 1);
        await CallAwardAsync(_userId, SiteBadges.BetaReader, 1);

        // Put only BetaReader first, hide Recommender.
        await CallSetDisplayOrderAsync([SiteBadges.BetaReader], SiteBadges.Recommender);

        UserBadge? betaReader = await LoadUserBadgeAsync(_userId, SiteBadges.BetaReader);
        UserBadge? recommender = await LoadUserBadgeAsync(_userId, SiteBadges.Recommender);

        betaReader!.DisplayOrder.Should().Be(1, "the only visible key gets position 1");
        recommender!.DisplayOrder.Should().Be(0, "a badge in the hidden list must be zeroed (hidden)");
    }

    [Fact]
    public async Task SetDisplayOrderAsync_ABadgeThePageDidNotList_StaysAsItIs_AfterTheOrderedOnes()
    {
        await CallAwardAsync(_userId, SiteBadges.Recommender, 1);
        await CallAwardAsync(_userId, SiteBadges.BetaReader, 1);
        // Both earned after the page was opened, the second one hidden since from another tab.
        await CallAwardAsync(_userId, SiteBadges.Artist, 0);
        await CallAwardAsync(_userId, SiteBadges.Patron, 0);
        await CallSetDisplayOrderAsync([], SiteBadges.Patron);

        await CallSetDisplayOrderAsync([SiteBadges.BetaReader], SiteBadges.Recommender);

        (await CallGetCurationAsync()).Where(b => b.DisplayOrder > 0).Select(b => b.BadgeKey)
            .Should().Equal(SiteBadges.BetaReader, SiteBadges.Artist);
    }

    [Fact]
    public async Task ABadgeEarnedWhileADisplayIsSaved_ComesAfterTheOrderedOnes()
    {
        await CallAwardAsync(_userId, SiteBadges.Recommender, 1);
        await CallAwardAsync(_userId, SiteBadges.BetaReader, 1);
        await CallSetDisplayOrderAsync([SiteBadges.Recommender], SiteBadges.BetaReader);
        // A save that shows the hidden badge again, landing between the award's read and its insert.
        InterleavingCommandInterceptor displaySaved = new(ConnectionString, "INSERT INTO user_badges",
            $"UPDATE user_badges SET display_order = 2 WHERE user_id = {_userId} AND badge_key = '{SiteBadges.BetaReader}'",
            interceptReaders: true);
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            (ServerBadgeWriteService badges, ApplicationDbContext writeDb) =
                InterleavingCommandInterceptor.CreateService<ServerBadgeWriteService>(scope, ConnectionString, displaySaved);
            await using (writeDb)
                await badges.AwardAsync(_userId, SiteBadges.Artist, 0);
        }

        displaySaved.Fired.Should().BeTrue();
        (await LoadUserBadgeAsync(_userId, SiteBadges.Artist))!.DisplayOrder.Should().BeGreaterThan(2);
    }

    [Fact]
    public async Task SetDisplayOrderAsync_MultipleVisible_AssignsSequentialPositions()
    {
        await CallAwardAsync(_userId, SiteBadges.Recommender, 1);
        await CallAwardAsync(_userId, SiteBadges.BetaReader, 1);

        // Reverse the default order: BetaReader first, Recommender second.
        await CallSetDisplayOrderAsync([SiteBadges.BetaReader, SiteBadges.Recommender]);

        UserBadge? betaReader = await LoadUserBadgeAsync(_userId, SiteBadges.BetaReader);
        UserBadge? recommender = await LoadUserBadgeAsync(_userId, SiteBadges.Recommender);

        betaReader!.DisplayOrder.Should().Be(1);
        recommender!.DisplayOrder.Should().Be(2);
    }

    [Fact]
    public async Task SetDisplayOrderAsync_UnownedBadgeKey_ThrowsValidation()
    {
        // User only has Recommender, not BetaReader.
        await CallAwardAsync(_userId, SiteBadges.Recommender, 1);

        Func<Task> show = () => CallSetDisplayOrderAsync([SiteBadges.BetaReader]);
        Func<Task> hide = () => CallSetDisplayOrderAsync([], SiteBadges.BetaReader);

        await show.Should().ThrowAsync<BadgeValidationException>(
            "SetDisplayOrderAsync must reject a key the user has not earned");
        await hide.Should().ThrowAsync<BadgeValidationException>(
            "SetDisplayOrderAsync must reject a key the user has not earned");
    }

    // ── GetMyBadgesForCurationAsync ───────────────────────────────────────────────

    [Fact]
    public async Task GetMyBadgesForCurationAsync_NoBadges_ReturnsEmptyList()
    {
        IReadOnlyList<EarnedBadgeDto> result = await CallGetCurationAsync();

        result.Should().BeEmpty("a user with no earned badges must get an empty list");
    }

    [Fact]
    public async Task GetMyBadgesForCurationAsync_ReturnsAllEarned_VisibleFirst()
    {
        // Award both; then hide Recommender so BetaReader is the only visible one.
        await CallAwardAsync(_userId, SiteBadges.Recommender, 1); // DisplayOrder 1
        await CallAwardAsync(_userId, SiteBadges.BetaReader, 1);  // DisplayOrder 2
        // Make BetaReader visible at 1, hide Recommender.
        await CallSetDisplayOrderAsync([SiteBadges.BetaReader], SiteBadges.Recommender);

        IReadOnlyList<EarnedBadgeDto> result = await CallGetCurationAsync();

        result.Should().HaveCount(2, "GetMyBadgesForCurationAsync returns ALL earned badges, visible and hidden");
        result[0].BadgeKey.Should().Be(SiteBadges.BetaReader,
            "visible badge (DisplayOrder = 1) must come first");
        result[0].DisplayOrder.Should().Be(1);
        result[1].BadgeKey.Should().Be(SiteBadges.Recommender,
            "hidden badge (DisplayOrder = 0) must come after visible ones");
        result[1].DisplayOrder.Should().Be(0);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────

    private async Task<bool> CallAwardAsync(int userId, string badgeKey, int earnedCount)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IBadgeWriteService>()
            .AwardAsync(userId, badgeKey, earnedCount);
    }

    private async Task CallSetDisplayOrderAsync(string[] orderedVisibleKeys, params string[] hiddenKeys)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IBadgeWriteService>()
            .SetDisplayOrderAsync(new(orderedVisibleKeys, hiddenKeys));
    }

    private async Task<IReadOnlyList<EarnedBadgeDto>> CallGetCurationAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IBadgeReadService>()
            .GetMyBadgesForCurationAsync();
    }

    private async Task<UserBadge?> LoadUserBadgeAsync(int userId, string badgeKey)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.UserBadges
            .FirstOrDefaultAsync(ub => ub.UserId == userId && ub.BadgeKey == badgeKey);
    }
}
