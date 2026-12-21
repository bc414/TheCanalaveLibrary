using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A write whose parent is deleted between its existence check and its insert fails the insert's FK
/// (23503); each answers the not-found it gets after the delete, never a 500. The delete is interleaved
/// on its own connection just before the insert.
/// </summary>
[Collection("Postgres")]
public class ParentDeletedMidWriteTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _actorId;
    private int _targetId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _actorId = await SeedUserAsync();
        _targetId = await SeedUserAsync();
        SetActiveUser(_actorId);
    }

    private async Task ExpectNotFoundAsync<TService>(
        string marker, string deleteSql, Func<TService, Task> write, string message) where TService : notnull
    {
        InterleavingCommandInterceptor interceptor = new(ConnectionString, marker,
            interleavedSql: deleteSql, interceptReaders: true);
        using IServiceScope scope = Factory.Services.CreateScope();
        (TService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<TService>(scope, ConnectionString, interceptor);
        await using (writeDb)
        {
            (await FluentActions.Awaiting(() => write(svc))
                    .Should().ThrowAsync<KeyNotFoundException>("the FK refusal is answered like a missing parent"))
                .WithMessage(message);
        }
        interceptor.Fired.Should().BeTrue();
    }

    [Fact]
    public async Task ChapterComment_ChapterDeletedBeforeTheInsert_ThrowsKeyNotFound()
    {
        int chapterId = await SeedChapterAsync(await SeedStoryAsync(_targetId));
        await ExpectNotFoundAsync<ServerCommentWriteService>("INSERT INTO base_comments",
            $"DELETE FROM chapters WHERE chapter_id = {chapterId};",
            svc => svc.PostChapterCommentAsync(new PostChapterCommentDto { ChapterId = chapterId, CommentText = "<p>hi</p>" }),
            $"Chapter {chapterId} not found.");
        (await CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM base_comments")).Should().Be(0);
    }

    [Fact]
    public async Task ChapterReply_ParentCommentDeletedBeforeTheInsert_ThrowsKeyNotFound()
    {
        int chapterId = await SeedChapterAsync(await SeedStoryAsync(_targetId));
        long parentId;
        using (IServiceScope seed = Factory.Services.CreateScope())
            parentId = await seed.ServiceProvider.GetRequiredService<ICommentWriteService>()
                .PostChapterCommentAsync(new PostChapterCommentDto { ChapterId = chapterId, CommentText = "<p>root</p>" });

        await ExpectNotFoundAsync<ServerCommentWriteService>("INSERT INTO base_comments",
            $"DELETE FROM base_comments WHERE comment_id = {parentId};",
            svc => svc.PostChapterCommentAsync(new PostChapterCommentDto
                { ChapterId = chapterId, ParentCommentId = parentId, CommentText = "<p>reply</p>" }),
            $"Parent comment {parentId} not found on chapter {chapterId}.");
    }

    [Fact]
    public async Task BlogPostComment_PostDeletedBeforeTheInsert_ThrowsKeyNotFound()
    {
        int postId = await SeedProfileBlogPostAsync(_targetId);
        await ExpectNotFoundAsync<ServerCommentWriteService>("INSERT INTO base_comments",
            $"DELETE FROM base_blog_posts WHERE blog_post_id = {postId};",
            svc => svc.PostBlogPostCommentAsync(new PostBlogPostCommentDto { BlogPostId = postId, CommentText = "<p>hi</p>" }),
            $"Blog post {postId} not found.");
    }

    [Fact]
    public async Task ProfileComment_ProfileUserDeletedBeforeTheInsert_ThrowsKeyNotFound()
    {
        await ExpectNotFoundAsync<ServerCommentWriteService>("INSERT INTO base_comments",
            $"DELETE FROM \"AspNetUsers\" WHERE id = {_targetId};",
            svc => svc.PostUserProfileCommentAsync(new PostUserProfileCommentDto(_targetId, null, "<p>hi</p>")),
            $"Profile user {_targetId} not found.");
    }

    [Fact]
    public async Task Follow_TargetDeletedBeforeTheInsert_ThrowsKeyNotFound()
    {
        await ExpectNotFoundAsync<ServerFollowingWriteService>("INSERT INTO followed_users",
            $"DELETE FROM \"AspNetUsers\" WHERE id = {_targetId};",
            svc => svc.FollowAsync(_targetId),
            $"User {_targetId} not found.");
    }

    [Fact]
    public async Task Vouch_TargetDeletedBeforeTheInsert_ThrowsKeyNotFound()
    {
        await ExpectNotFoundAsync<ServerFollowingWriteService>("INSERT INTO vouches",
            $"DELETE FROM \"AspNetUsers\" WHERE id = {_targetId};",
            svc => svc.VouchAsync(_targetId, null),
            $"User {_targetId} not found.");
    }

    [Fact]
    public async Task BlogPostPoll_PostDeletedBeforeTheInsert_ThrowsKeyNotFound()
    {
        int postId = await SeedProfileBlogPostAsync(_actorId);
        PollEditDto dto = new()
        {
            PollName = "Starter?", ResultsVisibility = PollResultsVisibility.Always, AnonymityMode = PollAnonymityMode.Anonymous,
            Options = [new PollOptionEditDto(null, "Turtwig"), new PollOptionEditDto(null, "Piplup")],
        };
        await ExpectNotFoundAsync<ServerPollWriteService>("INSERT INTO base_polls",
            $"DELETE FROM base_blog_posts WHERE blog_post_id = {postId};",
            svc => svc.CreateBlogPostPollAsync(postId, dto),
            $"Blog post {postId} not found.");
        (await CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM base_polls")).Should().Be(0);
    }
}
