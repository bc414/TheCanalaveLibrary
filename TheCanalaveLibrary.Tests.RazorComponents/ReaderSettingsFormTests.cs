using Bunit;
using FluentAssertions;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="ReaderSettingsForm"/>'s default search sort: the box offered every
/// <see cref="DefaultSortOrder"/> by its code name, though Discover opens with two of them. The form has
/// no <c>@inject</c>, so no DI setup is needed. Tier: RazorComponents (bUnit).
/// </summary>
public class ReaderSettingsFormTests : BunitContext
{
    private ReaderSettingsDto? _saved;

    private IRenderedComponent<ReaderSettingsForm> RenderWith(DefaultSortOrder stored) =>
        Render<ReaderSettingsForm>(p => p
            .Add(f => f.Initial, new ReaderSettingsDto("Georgia", 16, 1.5f, 800, false, true, 20, stored))
            .Add(f => f.OnSave, (ReaderSettingsDto dto) => _saved = dto));

    [Fact]
    public void TheDefaultSearchSort_OffersWhatDiscoverOpensWith_UnderDiscoversNames() =>
        RenderWith(DefaultSortOrder.DatePublished).FindAll("#default-sort option").Select(o => o.TextContent)
            .Should().Equal("Random", "Date published");

    [Theory]
    [InlineData(DefaultSortOrder.Random, DefaultSortOrder.Random)]
    [InlineData(DefaultSortOrder.DatePublished, DefaultSortOrder.DatePublished)]
    [InlineData(DefaultSortOrder.Relevance, DefaultSortOrder.Random)]
    [InlineData(DefaultSortOrder.Score, DefaultSortOrder.Random)]
    [InlineData(DefaultSortOrder.RecentlyRead, DefaultSortOrder.Random)]
    public void AStoredSort_IsShownAndSavedAsDiscoverTakesIt(DefaultSortOrder stored, DefaultSortOrder taken)
    {
        IRenderedComponent<ReaderSettingsForm> cut = RenderWith(stored);

        cut.Find("#default-sort").GetAttribute("value").Should().Be(((int)taken).ToString());
        cut.Find("button[type=button]").Click();
        _saved!.DefaultSearchSort.Should().Be(taken, "the server refuses a sort that the box does not offer");
    }
}
