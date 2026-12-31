using System.Text.RegularExpressions;
using FluentAssertions;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// Every choice on <see cref="UserSettingsDto"/> and its three groups is read by some code besides the settings
/// themselves, and the discovery defaults that /settings offers are those a page starts from. A box to hide what one is
/// reading (2026-12-19), one to collapse comment threads (2026-12-24) and six for the Also Recommended strip (2026-12-31)
/// were saved and shown again while nothing on the site went by them. What else the page stores, as the order of the
/// badges, is not looked at. The scan goes by the setting's name, so another type's member of that name counts as a read,
/// and so does a read that only passes the value on. Tier: Unit (it reads the source).
/// </summary>
public class UnreadSettingTests
{
    [Fact]
    public void EveryStoredSetting_IsReadOutsideTheSettings()
    {
        string[] sources = [.. new[] { "TheCanalaveLibrary.Server", "TheCanalaveLibrary.SharedUI" }
            .SelectMany(project => new[] { "*.cs", "*.razor" }.SelectMany(pattern => UncaughtRefusalTests.Sources(project, pattern)))
            .Where(f => !Regex.IsMatch(f.Name, @"SettingsForm\.razor$|^(?:SettingsPage\.razor|ServerUserSettingsService\.cs|IdentityConfigurations\.cs)$"))
            .Select(f => f.Text)];

        new[] { typeof(UserSettingsDto), typeof(ReaderSettingsDto), typeof(PrivacySettingsDto), typeof(AuthorSettingsDto) }
            .SelectMany(settings => settings.GetProperties()).Select(p => p.Name)
            .Except([nameof(UserSettingsDto.Reader), nameof(UserSettingsDto.Privacy), nameof(UserSettingsDto.Author)])
            .Where(setting => !sources.Any(source => Reads(source, setting)))
            .Should().BeEmpty("a choice that changes nothing is not offered");
    }

    [Fact]
    public void TheDiscoveryDefaultsOffered_AreThoseAPageStartsFrom() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => Regex.Matches(f.Text, @"GetDefaultExcludedInteractionsAsync\(SiteSearchModes\.(\w+)\)"))
            .Select(read => read.Groups[1].Value).Distinct()
            .Should().BeEquivalentTo(ServerDiscoveryFilterSettingsService.ConsumedModes);

    [Theory]
    [InlineData("if (row.Privacy.ShowUserStats) stats = row.Stats;", true)]
    [InlineData("OR (usi.is_hidden_favorite = true AND u.show_user_stats = true)", true)]
    [InlineData("user.ShowUserStats = false;", false)]
    [InlineData("set.SetProperty(u => u.ShowUserStats, show)", false)]
    [InlineData("// gated by PrivacySettings.ShowUserStats", false)]
    [InlineData("@* gated by PrivacySettings.ShowUserStats\n   on the server *@", false)]
    public void TheScanSeesARead_AndNotAWriteOrAComment(string source, bool read) =>
        Reads(source, "ShowUserStats").Should().Be(read);

    private static bool Reads(string source, string setting) =>
        Regex.IsMatch(Regex.Replace(UncaughtRefusalTests.WithoutComments(source), @"(?s)@\*.*?\*@", ""),
            $@"(?<!SetProperty\(\w+ => [\w.]+)\.(?:{setting}\b(?!\s*=[^=>])|{Regex.Replace(setting, "(?<=[a-z])(?=[A-Z])", "_").ToLowerInvariant()}\b)");
}
