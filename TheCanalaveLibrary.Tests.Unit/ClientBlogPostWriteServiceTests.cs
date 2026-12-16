using System.Net;
using FluentAssertions;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using static TheCanalaveLibrary.Tests.Unit.HttpTestSupport;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// The WASM twin of the group-post delete (owner ruling, WU-TptHardDelete 2026-09-30):
/// <see cref="ClientBlogPostWriteService.DeleteGroupBlogPostAsync"/>. Pins the verb and the
/// <c>api/blog-posts/group/{id}</c> path the server maps (a profile-route twin would hit the profile
/// gate and 404 every group post), and the shared status → exception translation —
/// 403 → <see cref="UnauthorizedAccessException"/>, 404 → <see cref="KeyNotFoundException"/>, 400 →
/// <see cref="BlogPostValidationException"/> — so a component behaves the same on either side.
/// Clients are constructed directly over a canned <see cref="HttpMessageHandler"/>, no host. Tier: Unit.
/// </summary>
public class ClientBlogPostWriteServiceTests
{
    [Fact]
    public async Task DeleteGroupBlogPostAsync_DeletesTheGroupRoute()
    {
        var handler = new CannedHandler(HttpStatusCode.NoContent, "");
        ClientBlogPostWriteService svc = new(NewClient(handler));

        await svc.DeleteGroupBlogPostAsync(42);

        handler.LastRequest!.Method.Should().Be(HttpMethod.Delete);
        handler.LastRequest.RequestUri!.PathAndQuery.Should().Be("/api/blog-posts/group/42");
    }

    [Fact]
    public async Task GroupDelete_403_IsUnauthorizedAccess()
    {
        ClientBlogPostWriteService svc = new(NewClient(new CannedHandler(HttpStatusCode.Forbidden, "")));

        await ((Func<Task>)(() => svc.DeleteGroupBlogPostAsync(42))).Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task GroupDelete_404_IsKeyNotFound()
    {
        ClientBlogPostWriteService svc = new(NewClient(new CannedHandler(HttpStatusCode.NotFound, "")));

        await ((Func<Task>)(() => svc.DeleteGroupBlogPostAsync(42))).Should().ThrowAsync<KeyNotFoundException>();
    }

    [Fact]
    public async Task UpdateBlogPostAsync_400_IsABlogPostValidationException_WithTheServerText()
    {
        var handler = new CannedHandler(HttpStatusCode.BadRequest, """{"detail":"Title is required."}""");
        ClientBlogPostWriteService svc = new(NewClient(handler));

        Func<Task> act = () => svc.UpdateBlogPostAsync(new UpdateBlogPostDto { BlogPostId = 42, Title = "Edited", Content = "<p>Edited</p>" });

        (await act.Should().ThrowAsync<BlogPostValidationException>())
            .Which.Errors.Should().Equal("Title is required.");
    }
}
