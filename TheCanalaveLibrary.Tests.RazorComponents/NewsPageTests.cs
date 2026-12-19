using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="NewsPage"/>, the public /news list.
/// Tier: RazorComponents (bUnit, no host or DB).
/// </summary>
public class NewsPageTests : BunitContext
{
    public NewsPageTests()
    {
        // The fake's announcements are empty, so a page that fetched instead of restoring shows none.
        Services.AddScoped<IBlogPostReadService>(_ => new FakeBlogPostReadService());
        this.AddAuthorization();
    }

    [Fact]
    public async Task RestoredFirstPage_KeepsItsPager_ForANonManager()
    {
        // A non-manager restores instead of fetching; the total was not persisted, so a full load of
        // 22 announcements showed 20 cards and no pager.
        BlogPostListingDto[] posts = Enumerable.Range(1, 20)
            .Select(i => new BlogPostListingDto(i, $"Announcement {i}", "Snippet", DateTime.UtcNow, Rating.E, false))
            .ToArray();
        await this.RestoreDeclarativeStateAsync<NewsPage>(("Posts", posts), ("TotalCount", 22));

        IRenderedComponent<NewsPage> cut = Render<NewsPage>();

        cut.Find("button[aria-label='Next page']").Should().NotBeNull("22 announcements at 20 a page is two pages");
        cut.FindAll("span").Select(e => e.TextContent.Trim()).Should().Contain("Showing 1–20 of 22");
    }
}
