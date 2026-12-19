using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="ModStatsPage"/>'s Daily Active Users chart: a day whose
/// <c>active_users</c> was not measured (NULL in the mart) breaks the line and reads
/// "Not measured" in the data table, never a drop to zero.
/// Tier: RazorComponents (bUnit — the stats read service faked).
/// </summary>
public class ModStatsPageTests : BunitContext
{
    [Fact]
    public void UnmeasuredActiveUsersDay_IsAGap_NotAZero()
    {
        var start = new DateOnly(2026, 12, 1);
        int?[] activeUsers = [2, null, 4, 6];
        var series = activeUsers.Select((a, i) => Day(start.AddDays(i), a)).ToList();
        Services.AddSingleton<ISiteDailyStatReadService>(new FakeStatsService(series));

        IRenderedComponent<ModStatsPage> cut = Render<ModStatsPage>();

        IElement chart = cut.FindAll("h3").Single(h => h.TextContent == "Daily Active Users").ParentElement!;
        // Min 2 → y 92, max 6 → y 8; x spaced over 300 by day index. The lone measured first day is a dot.
        IHtmlCollection<IElement> lines = chart.QuerySelectorAll("polyline");
        lines.Select(p => p.GetAttribute("points")).Should().Equal("0.0,92.0 0.0,92.0", "200.0,50.0 300.0,8.0");
        // Only the dot is sized in screen pixels, so the stretched viewBox cannot flatten it to a dash.
        lines.Select(p => p.GetAttribute("vector-effect")).Should().Equal("non-scaling-stroke", null);
        chart.QuerySelectorAll("tbody tr")[1].TextContent.Should().Contain("Not measured");
    }

    private static SiteDailyStatDto Day(DateOnly date, int? activeUsers) =>
        new(date, 10, 5, 1000, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, activeUsers);

    private sealed class FakeStatsService(IReadOnlyList<SiteDailyStatDto> series) : ISiteDailyStatReadService
    {
        public Task<SiteDailyStatDto?> GetLatestAsync(CancellationToken ct = default) => Task.FromResult<SiteDailyStatDto?>(series[^1]);

        public Task<IReadOnlyList<SiteDailyStatDto>> GetSeriesAsync(int days, CancellationToken ct = default) => Task.FromResult(series);
    }
}
