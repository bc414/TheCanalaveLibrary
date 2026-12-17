using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A filter's tag list is read cut to <see cref="StoryFilterDto.MaxTerms"/>, never as sent: a term past
/// the ceiling is never read. The list pads the ceiling with a tag the story carries and puts one it
/// lacks just past it. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class IdListCeilingTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Fact]
    public async Task Listings_ReadNoIncludedTagPastTheTermCeiling()
    {
        int onStory = await SeedTagAsync("On");
        int offStory = await SeedTagAsync("Off");
        int storyId = await SeedStoryAsync();
        using (IServiceScope seed = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.StoryTags.Add(new StoryTag { StoryId = storyId, TagId = onStory, Priority = TagPriority.Primary });
            await db.SaveChangesAsync();
        }
        using IServiceScope scope = Factory.Services.CreateScope();
        IStoryReadService stories = scope.ServiceProvider.GetRequiredService<IStoryReadService>();
        StoryFilterDto filter = new() { IncludeMode = TagIncludeMode.And };

        // AND: the off-story tag excludes the story wherever it is read, so it was not read past the ceiling.
        (await stories.GetListingsAsync(filter with { IncludedTagIds = [onStory, offStory] }, [storyId]))
            .TotalCount.Should().Be(0);
        (await stories.GetListingsAsync(filter with
            {
                IncludedTagIds = [.. Enumerable.Repeat(onStory, StoryFilterDto.MaxTerms), offStory],
            }, [storyId]))
            .TotalCount.Should().Be(1);
    }

    private async Task<int> SeedTagAsync(string name)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Tag tag = new() { TagName = $"{name}-{Guid.NewGuid():N}"[..30], TagTypeId = TagTypeEnum.Genre };
        db.Tags.Add(tag);
        await db.SaveChangesAsync();
        return tag.TagId;
    }
}
