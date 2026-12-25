using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Every offset-paged and caller-sized read, through its route, answers out-of-range numbers as a
/// page it can serve, never Postgres's negative OFFSET or LIMIT refusal as a 500: each takes its
/// numbers through <see cref="Paging"/>. Each wall and listing holds a row, since the reads that
/// count first return before paging an empty set. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class PagingBoundsTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Theory]
    [InlineData(0, 10)]
    [InlineData(-3, 10)]
    [InlineData(1, -1)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public async Task EveryPagedRead_OutOfRangePageOrSize_Answers200(int page, int pageSize)
    {
        int me = await SeedUserAsync("Pager");
        int other = await SeedUserAsync("Correspondent");
        int storyId = await SeedStoryAsync(me);
        int chapterId = await SeedChapterAsync(storyId);
        int profilePostId = await SeedProfileBlogPostAsync(me);
        await SeedSiteBlogPostAsync(me);
        int groupId = await SeedGroupWithWallsAsync(me, chapterId, profilePostId);

        SetActiveUser(me);
        int conversationId;
        using (IServiceScope scope = Factory.Services.CreateScope())
            conversationId = await scope.ServiceProvider.GetRequiredService<IMessagingWriteService>()
                .StartConversationAsync(new StartConversationDto(other, "Paging", "<p>hello</p>"));

        SetActiveUser(FakeActiveUserContext.Moderator(me));
        HttpClient client = Factory.CreateClient();
        using AssertionScope everyRoute = new(); // reports every failing route, not only the first
        string q = $"page={page}&pageSize={pageSize}";
        string[] gets =
        [
            $"/api/comments/chapter/{chapterId}?{q}",
            $"/api/comments/group/{groupId}?{q}",
            $"/api/comments/profile/{me}?{q}",
            $"/api/comments/blog-post/{profilePostId}?{q}",
            $"/api/groups/?{q}",
            $"/api/groups/{groupId}/members?{q}",
            $"/api/blog-posts/by-author/{me}?{q}",
            $"/api/blog-posts/by-group/{groupId}?{q}",
            $"/api/blog-posts/site?{q}",
            $"/api/messaging/conversations/{conversationId}?{q}",
            $"/api/notifications/?{q}",
            $"/api/notifications/feed?order={NotificationFeedOrder.NewestFirst}&{q}",
            $"/api/fanon/groups?axis={TagTypeEnum.Character}&{q}",
            $"/api/site-daily-stats/series?days={pageSize}",
        ];
        foreach (string url in gets)
            (await client.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.OK, url);

        StoryFilterDto filter = new() { Page = page, PageSize = pageSize };
        (string Url, object Body)[] posts =
        [
            ("/api/stories/query", new StoryQueryRequest(filter, null)),
            ("/api/stories/query", new StoryQueryRequest(filter with { Sort = DefaultSortOrder.Random }, null)),
            ($"/api/stories/random-batch?batchSize={pageSize}", new StoryFilterDto()),
            ("/api/co-occurrence/also-favorited", new CoOccurrenceRequest(storyId, pageSize, [])),
            ("/api/manual-tree-search/neighbors/story", new StoryNeighborsRequest
            {
                StoryId = storyId, RecommendationsPage = page, FavoritersPage = page, PageSize = pageSize,
            }),
            ("/api/manual-tree-search/neighbors/user", new UserNeighborsRequest
            {
                UserId = me, RecommendationsPage = page, FavoritesPage = page, AuthoredPage = page,
                VouchedStoriesPage = page, PageSize = pageSize,
            }),
        ];
        foreach ((string url, object body) in posts)
            (await client.PostAsJsonAsync(url, body)).StatusCode.Should().Be(HttpStatusCode.OK, url);
    }

    /// <summary>A group with <paramref name="me"/> as its admin, a published post, and one root
    /// comment on each wall: the chapter, the group, <paramref name="me"/>'s profile and the
    /// profile post.</summary>
    private async Task<int> SeedGroupWithWallsAsync(int me, int chapterId, int profilePostId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Group group = new()
        {
            GroupName = $"Pager {Guid.NewGuid():N}"[..20], CreatorId = me,
            AudienceRating = Rating.E, MaxContentRating = Rating.T,
        };
        db.Groups.Add(group);
        await db.SaveChangesAsync();

        DateTime now = DateTime.UtcNow;
        db.GroupMembers.Add(new GroupMember { GroupId = group.GroupId, UserId = me, Role = GroupRole.Admin, DateJoined = now });
        db.GroupBlogPosts.Add(new GroupBlogPost
        {
            AuthorId = me, GroupId = group.GroupId, Title = "Group post", Content = "<p>hi</p>",
            Rating = Rating.E, IsPublished = true, DateCreated = now, LastUpdatedDate = now,
        });
        db.ChapterComments.Add(new ChapterComment { UserId = me, ChapterId = chapterId, CommentText = "<p>c</p>", DatePosted = now });
        db.GroupComments.Add(new GroupComment { UserId = me, GroupId = group.GroupId, CommentText = "<p>g</p>", DatePosted = now });
        db.UserProfileComments.Add(new UserProfileComment { UserId = me, ProfileUserId = me, CommentText = "<p>p</p>", DatePosted = now });
        db.BlogPostComments.Add(new BlogPostComment { UserId = me, BlogPostId = profilePostId, CommentText = "<p>b</p>", DatePosted = now });
        await db.SaveChangesAsync();
        return group.GroupId;
    }
}
