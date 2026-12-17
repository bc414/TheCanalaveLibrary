using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// The <see cref="WriteGate"/>. One scope models a Blazor circuit, whose write context outlives every call
/// made on it: a failed or refused save, an earlier call's tracked rows and a second call started before
/// the first ended must not reach the scope's next write.
/// Tier: Integration (real Testcontainers Postgres via <see cref="PostgresFixture"/>).
/// </summary>
[Collection("Postgres")]
public class WriteGateTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Fact]
    public async Task AFailedCommentLike_LeavesNothingForTheScopesNextLike()
    {
        int userId = await SeedUserAsync();
        int chapterId = await SeedChapterAsync(await SeedStoryAsync());
        SetActiveUser(userId);
        using IServiceScope scope = Factory.Services.CreateScope();
        ICommentWriteService comments = scope.ServiceProvider.GetRequiredService<ICommentWriteService>();
        long commentId = await comments.PostChapterCommentAsync(
            new PostChapterCommentDto { ChapterId = chapterId, CommentText = "<p>Like me.</p>" });

        // The database refuses this one insert, as a lost connection or a full disk would.
        await ExecuteAsync($"""
            CREATE OR REPLACE FUNCTION refuse_like() RETURNS trigger LANGUAGE plpgsql
                AS $$ BEGIN RAISE EXCEPTION 'forced failure'; END $$;
            CREATE TRIGGER refuse_like BEFORE INSERT ON comment_likes FOR EACH ROW
                WHEN (NEW.comment_id = {commentId}) EXECUTE FUNCTION refuse_like();
            """);
        try
        {
            Func<Task> failed = () => comments.ToggleLikeAsync(commentId);
            await failed.Should().ThrowAsync<DbUpdateException>();
        }
        finally
        {
            await ExecuteAsync("DROP TRIGGER refuse_like ON comment_likes; DROP FUNCTION refuse_like();");
        }

        LikeResultDto liked = await comments.ToggleLikeAsync(commentId);

        liked.Should().Be(new LikeResultDto(LikeCount: 1, IsLiked: true));
        (await CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM comment_likes WHERE comment_id = {commentId}"))
            .Should().Be(1);
    }

    [Fact]
    public async Task ARefusedSecondRecommendation_LeavesTheScopesNextWriteToSave()
    {
        int userId = await SeedUserAsync();
        int storyId = await SeedStoryAsync();
        int otherStoryId = await SeedStoryAsync();
        SetActiveUser(userId);
        using IServiceScope scope = Factory.Services.CreateScope();
        IRecommendationWriteService recs = scope.ServiceProvider.GetRequiredService<IRecommendationWriteService>();
        string text = $"<p>{new string('a', 501)}</p>";
        await recs.SubmitAsync(new RecommendationSubmitDto(storyId, text));

        Func<Task> second = () => recs.SubmitAsync(new RecommendationSubmitDto(storyId, text));
        await second.Should().ThrowAsync<RecommendationValidationException>().WithMessage("*already submitted*");

        await recs.SubmitAsync(new RecommendationSubmitDto(otherStoryId, text));

        (await CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM recommendations WHERE recommender_id = {userId}"))
            .Should().Be(2);
    }

    [Fact]
    public async Task ABlogPostLikedUnlikedAndLikedAgainOnOneScope_EndsLikedOnce()
    {
        int userId = await SeedUserAsync();
        int postId = await SeedProfileBlogPostAsync(await SeedUserAsync());
        SetActiveUser(userId);
        using IServiceScope scope = Factory.Services.CreateScope();
        IBlogPostWriteService posts = scope.ServiceProvider.GetRequiredService<IBlogPostWriteService>();

        await posts.ToggleLikeAsync(postId);
        await posts.ToggleLikeAsync(postId);
        LikeResultDto again = await posts.ToggleLikeAsync(postId);

        again.Should().Be(new LikeResultDto(LikeCount: 1, IsLiked: true));
    }

    [Fact]
    public async Task TwoJoinsStartedTogetherOnOneScope_BothComplete()
    {
        int userId = await SeedUserAsync();
        int groupId;
        using (IServiceScope seed = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Group group = new()
            {
                GroupName = $"Gate {Guid.NewGuid():N}"[..24], Description = "test", CreatorId = await SeedUserAsync(),
                DateCreated = DateTime.UtcNow, AudienceRating = Rating.E, MaxContentRating = Rating.M,
            };
            db.Groups.Add(group);
            await db.SaveChangesAsync();
            groupId = group.GroupId;
        }
        SetActiveUser(userId);
        using IServiceScope scope = Factory.Services.CreateScope();
        IGroupWriteService groups = scope.ServiceProvider.GetRequiredService<IGroupWriteService>();

        // A double-clicked Join: the second starts while the first awaits the database.
        await Task.WhenAll(groups.JoinAsync(groupId), groups.JoinAsync(groupId));

        (await CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM group_members WHERE group_id = {groupId} AND user_id = {userId}"))
            .Should().Be(1);
    }

    [Fact]
    public void EveryCoreServiceThatReachesTheWriteContext_ResolvesBehindTheGate()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        List<string> ungated = [];
        List<string> unguardedMembers = [];
        foreach (Type service in typeof(IStoryWriteService).Assembly.GetTypes().Where(t => t.IsInterface && !t.ContainsGenericParameters))
        {
            object? resolved = scope.ServiceProvider.GetService(service);
            if (resolved is DispatchProxy)
                unguardedMembers.AddRange(service.GetInterfaces().Append(service).SelectMany(i => i.GetMethods())
                    .Where(m => m.ReturnType != typeof(Task)
                                && !(m.ReturnType.IsGenericType && m.ReturnType.GetGenericTypeDefinition() == typeof(Task<>)))
                    .Select(m => $"{service.Name}.{m.Name}"));
            else if (resolved is not null && ReachesWriteContext(scope.ServiceProvider, resolved.GetType(), []))
                ungated.Add(service.Name);
        }

        ungated.Should().BeEmpty("a component calls these on a circuit, so each is registered with AddGatedScoped or the gate's Wrap");
        unguardedMembers.Should().BeEmpty("the gate runs only a member returning Task or Task<T>; any other would run ungated");
    }

    [Fact]
    public void AnHttpRequestsScope_ServesItsServicesUngated()
    {
        using IServiceScope request = Factory.Services.CreateScope();
        IHttpContextAccessor http = request.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        http.HttpContext = new DefaultHttpContext { RequestServices = request.ServiceProvider };
        try
        {
            // Identity's UserManager keeps the signed-in user tracked across a request's calls; a clear would detach it.
            request.ServiceProvider.GetRequiredService<INotificationWriteService>().Should().NotBeAssignableTo<DispatchProxy>();
        }
        finally
        {
            http.HttpContext = null;
        }
    }

    /// <summary>
    /// Whether <paramref name="type"/> takes the write context, itself or through a dependency it takes, as the
    /// scope resolves it; a gated dependency is a boundary.
    /// </summary>
    private static bool ReachesWriteContext(IServiceProvider services, Type type, HashSet<Type> seen) =>
        seen.Add(type) && type.GetConstructors().SelectMany(c => c.GetParameters()).Any(p =>
            p.ParameterType == typeof(ApplicationDbContext)
            || services.GetService(p.ParameterType) is { } dependency and not DispatchProxy
               && ReachesWriteContext(services, dependency.GetType(), seen));
}
