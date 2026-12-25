using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="ModSpotlightPage"/> (WU-Spotlight; retrofitted onto
/// <see cref="UserPicker"/> in WU-StatBadgeProducers, replacing the prior "exact username" text
/// input and its <c>IMessagingReadService</c> dependency): remaining capacity + settings values
/// render; the Grant button starts disabled with no recipient picked; revoke shown only for
/// Available slots.
///
/// <b>What is NOT tested here:</b> picking a user via <see cref="UserPicker"/> (keyboard input →
/// search → selection) requires JavaScript simulation that bUnit doesn't drive reliably — same
/// documented limitation as <c>StoryTitlePickerTests</c>. The full grant flow (pick → Grant slot →
/// allocator call) is covered by manual/live-browser verification; the search itself
/// (<c>IUserProfileReadService.SearchUsersByNameAsync</c>) and the allocator's
/// <c>GrantSlotAsync</c> are covered at the Integration tier.
/// Tier: RazorComponents (bUnit — allocator/settings/user-search faked; role gating is the
/// services' concern, covered in Integration).
/// </summary>
public class ModSpotlightPageTests : BunitContext
{
    private readonly FakeAllocator _allocator = new();
    private readonly FakeSettings _settings = new();

    public ModSpotlightPageTests()
    {
        Services.AddSingleton<ISpotlightSlotAllocator>(_allocator);
        Services.AddSingleton<ISiteSettingsWriteService>(_settings);
        Services.AddSingleton<IUserProfileReadService>(new FakeUserProfileReadService());
        Services.AddSingleton<IToastService, ToastService>();
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public void Renders_CapacityAndSettings()
    {
        _allocator.Remaining = 7;
        _settings.Values[SiteSettingKeys.SpotlightPositionCount] = 4;

        IRenderedComponent<ModSpotlightPage> cut = Render<ModSpotlightPage>();

        cut.Markup.Should().Contain("7");
        cut.Find("input[type=number]").Should().NotBeNull();
        cut.Markup.Should().Contain("Homepage positions");
    }

    [Fact]
    public void Renders_UserPicker_ForGrantRecipient()
    {
        IRenderedComponent<ModSpotlightPage> cut = Render<ModSpotlightPage>();

        cut.Find("input[type=text]").GetAttribute("placeholder").Should().Be("Type a username...");
    }

    [Fact]
    public void GrantButton_StartsDisabled_WithNoRecipientPicked()
    {
        IRenderedComponent<ModSpotlightPage> cut = Render<ModSpotlightPage>();

        var grantButton = cut.FindAll("button").First(b => b.TextContent.Contains("Grant slot"));
        grantButton.HasAttribute("disabled").Should().BeTrue(
            "no recipient has been picked yet — the button must not allow a no-op grant call");
    }

    [Fact]
    public void RecentGrants_RevokeOnlyForAvailable()
    {
        _allocator.Recent =
        [
            new SpotlightSlotAdminDto(1, 42, "HolderA", SpotlightSlotSource.ModAward, SpotlightSlotStatus.Available, new DateTime(2026, 7, 1)),
            new SpotlightSlotAdminDto(2, 43, "HolderB", SpotlightSlotSource.ModAward, SpotlightSlotStatus.Redeemed, new DateTime(2026, 7, 2)),
        ];

        IRenderedComponent<ModSpotlightPage> cut = Render<ModSpotlightPage>();

        cut.Markup.Should().Contain("HolderA").And.Contain("HolderB");
        cut.FindAll("button").Count(b => b.TextContent.Contains("Revoke"))
            .Should().Be(1, "only unredeemed (Available) grants can be revoked");
    }

    [Theory]
    [InlineData("Revoke")]
    [InlineData("Save settings")]
    public void AnExpiredSession_KeepsThePage_AndOffersSignIn(string button)
    {
        _allocator.Recent =
            [new SpotlightSlotAdminDto(1, 42, "HolderA", SpotlightSlotSource.ModAward, SpotlightSlotStatus.Available, new DateTime(2026, 7, 1))];
        _allocator.Refusal = _settings.Refusal = new SessionExpiredException();
        IRenderedComponent<ModSpotlightPage> cut = Render<ModSpotlightPage>();

        cut.FindButton(button).Click();

        cut.Find("[role='alert']").TextContent.Should().Contain("session has expired");
        cut.SignInLinks().Should().Be(1);
        cut.Markup.Should().Contain("HolderA").And.Contain("Homepage positions");
    }

    [Fact]
    public void SavingValuesOutsideTheirRanges_NamesEachSetting_AndSavesNoneOfThem()
    {
        IRenderedComponent<ModSpotlightPage> cut = Render<ModSpotlightPage>();
        cut.FindAll("input[type=number]").Select(i => (i.GetAttribute("min"), i.GetAttribute("max"))).Should().Equal(
            SiteSettingKeys.Spotlight.Select(s => ((string?)s.Min.ToString(), (string?)s.Max.ToString())));

        // Block duration comes first on the page and stays valid, so saving it before the refusal would show.
        cut.FindAll("input[type=number]")[0].Change("14");
        cut.FindAll("input[type=number]")[1].Change("0");
        cut.FindAll("input[type=number]")[3].Change("366");
        cut.FindButton("Save settings").Click();

        cut.Find("[role='alert']").TextContent.Should()
            .Contain("Homepage positions must be between").And.Contain("Booking horizon (days) must be between");
        _settings.Values.Should().BeEmpty();

        cut.FindAll("input[type=number]")[1].Change("2");
        cut.FindAll("input[type=number]")[3].Change("30");
        cut.FindButton("Save settings").Click();

        cut.FindAll("[role='alert']").Should().BeEmpty();
        SiteSettingKeys.Spotlight.Select(s => _settings.Values[s.Key]).Should().Equal(14, 2, 90, 30, 12);
    }

    [Fact]
    public async Task AGrantRefusedAtTheCap_ShowsTheGrantsLeftAsTheyAreNow()
    {
        IRenderedComponent<ModSpotlightPage> cut = Render<ModSpotlightPage>();
        await cut.InvokeAsync(() => cut.FindComponent<UserPicker>().Instance.OnUserSelected.InvokeAsync(
            new UserCardDto(42, "Holder", null, null, [])));
        _allocator.Remaining = 0;
        _allocator.Refusal = new SpotlightValidationException("The monthly grant cap has been reached.");

        cut.FindButton("Grant slot").Click();

        cut.Find("[role='alert']").TextContent.Should().Contain("The monthly grant cap has been reached.");
        cut.FindAll("p").First(p => p.TextContent.Contains("left this month")).TextContent.Trim().Should().StartWith("0");
        cut.Markup.Should().Contain("Holder", "the picked recipient stays picked");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARevoke_LeavesTheSettingsTypedAndTheirMessage(bool refused)
    {
        _allocator.Recent =
            [new SpotlightSlotAdminDto(1, 42, "HolderA", SpotlightSlotSource.ModAward, SpotlightSlotStatus.Available, new DateTime(2026, 7, 1))];
        IRenderedComponent<ModSpotlightPage> cut = Render<ModSpotlightPage>();
        cut.FindAll("input[type=number]")[1].Change("0");
        cut.FindButton("Save settings").Click();
        _allocator.Recent = [];
        if (refused) _allocator.Refusal = new SpotlightValidationException("That slot was already booked.");

        cut.FindButton("Revoke").Click();

        cut.Markup.Should().Contain("No slots granted yet.", "the grants are read again")
            .And.Contain("Homepage positions must be between");
        cut.FindAll("input[type=number]")[1].GetAttribute("value").Should().Be("0");
    }

    [Fact]
    public void ACancelledSettingsRead_OffersNoValuesToSave()
    {
        // The framework renders a page whose load was cancelled as if it had finished.
        _settings.CancelledOn = SiteSettingKeys.SpotlightCooldownDays;

        IRenderedComponent<ModSpotlightPage> cut = Render<ModSpotlightPage>();

        cut.FindAll("input[type=number]").Should().BeEmpty();
        cut.Markup.Should().NotContain("Save settings");
    }

    // ── Fakes ─────────────────────────────────────────────────────────────────────

    private sealed class FakeAllocator : ISpotlightSlotAllocator
    {
        public int Remaining { get; set; } = 12;
        public IReadOnlyList<SpotlightSlotAdminDto> Recent { get; set; } = [];
        public Exception? Refusal { get; set; }

        public Task<int> GrantSlotAsync(int toUserId, SpotlightSlotSource source, Rating maxStoryRating = Rating.E) =>
            Refusal is null ? Task.FromResult(1) : Task.FromException<int>(Refusal);

        public Task RevokeSlotAsync(int slotId) => Refusal is null ? Task.CompletedTask : Task.FromException(Refusal);
        public Task<int> GetRemainingMonthlyGrantCapacityAsync() => Task.FromResult(Remaining);
        public Task<IReadOnlyList<SpotlightSlotAdminDto>> GetRecentGrantsAsync() => Task.FromResult(Recent);
    }

    private sealed class FakeSettings : ISiteSettingsWriteService
    {
        public Dictionary<string, int> Values { get; } = [];
        public Exception? Refusal { get; set; }

        public string? CancelledOn { get; set; }

        public Task<int> GetIntAsync(string settingKey, int fallback) =>
            settingKey == CancelledOn
                ? Task.FromException<int>(new TaskCanceledException())
                : Task.FromResult(Values.TryGetValue(settingKey, out int v) ? v : fallback);

        public Task SetIntsAsync(Dictionary<string, int> values)
        {
            if (Refusal is not null) return Task.FromException(Refusal);
            List<string> errors = [.. SiteSettingKeys.Spotlight.Select(s => s.RangeError(values[s.Key])).OfType<string>()];
            if (errors.Count > 0) return Task.FromException(new SiteSettingValidationException(errors));
            foreach ((string key, int value) in values) Values[key] = value;
            return Task.CompletedTask;
        }
    }
}
