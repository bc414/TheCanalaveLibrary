using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// The three like calls, each through its WASM client and its endpoint: the request says whether the button said Like or
/// Unlike, and one that is so already is answered with what is stored. The calls turned over what they found stored, so a
/// press on Like took back the like that another tab had stored since the page read it (2026-12-26). Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class LikeTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    public static TheoryData<string> LikedTables => ["base_comments", "recommendations", "base_blog_posts"];

    [Theory]
    [MemberData(nameof(LikedTables))]
    public async Task ALikeOrAnUnlikeThatIsSoAlready_IsAnsweredWithWhatIsStored(string table)
    {
        (long id, Func<long, bool, Task<LikeResultDto>> setLike) = await SeedAsync(table);

        (await setLike(id, true)).Should().Be(new LikeResultDto(1, true));
        (await setLike(id, true)).Should().Be(new LikeResultDto(1, true), "the like another tab has stored stays");
        (await setLike(id, false)).Should().Be(new LikeResultDto(0, false));
        (await setLike(id, false)).Should().Be(new LikeResultDto(0, false), "one that is gone does not come back");
    }

    [Theory]
    [MemberData(nameof(LikedTables))]
    public async Task OneThatIsHidden_IsAnsweredAsOneThatIsMissing(string table)
    {
        (long hidden, Func<long, bool, Task<LikeResultDto>> setLike) = await SeedAsync(table);
        await ExecuteAsync($"UPDATE {table} SET is_taken_down = true;");

        foreach (long id in new[] { hidden, hidden + 1 })
        {
            (await setLike(id, false)).Should().Be(new LikeResultDto(0, false), "an unlike finds nothing to take back");
            await FluentActions.Awaiting(() => setLike(id, true)).Should().ThrowAsync<KeyNotFoundException>();
        }
    }

    /// <summary>The one row of the table, visible to the member signed in, and the call that likes a row of it.</summary>
    private async Task<(long Id, Func<long, bool, Task<LikeResultDto>> SetLike)> SeedAsync(string table)
    {
        int authorId = await SeedUserAsync();
        int storyId = await SeedStoryAsync(authorId);
        SetActiveUser(await SeedUserAsync());
        HttpClient http = Factory.CreateClient();
        switch (table)
        {
            case "recommendations":
                return (await SeedRecommendationAsync(authorId, storyId),
                    (id, isLiked) => new ClientRecommendationWriteService(http).SetLikeAsync((int)id, isLiked));
            case "base_blog_posts":
                return (await SeedProfileBlogPostAsync(authorId),
                    (id, isLiked) => new ClientBlogPostWriteService(http).SetLikeAsync((int)id, isLiked));
            default:
                ChapterComment comment = new()
                {
                    ChapterId = await SeedChapterAsync(storyId), UserId = authorId, CommentText = "<p>Hi.</p>", DatePosted = DateTime.UtcNow,
                };
                using (IServiceScope scope = Factory.Services.CreateScope())
                {
                    ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    db.ChapterComments.Add(comment);
                    await db.SaveChangesAsync();
                }
                return (comment.CommentId, (id, isLiked) => new ClientCommentWriteService(http).SetLikeAsync(id, isLiked));
        }
    }
}
