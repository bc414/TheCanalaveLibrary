using System.Security.Claims;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="BlogPostEditorPage"/>'s and <see cref="SiteAnnouncementEditorPage"/>'s edit read: a refusal for an
/// expired session shows in place of the editor with its Sign in link, as <see cref="StoryEditorPageTests"/>
/// checks for the story editor; on WASM it reached the page boundary. Tier: RazorComponents (bUnit).
/// </summary>
public class BlogPostEditorPagesLoadTests : BunitContext
{
    private const int UserId = 3;
    private const int BlogPostId = 9;

    public BlogPostEditorPagesLoadTests()
    {
        Services.AddLogging();

        IBlogPostWriteService posts = ScriptedProxy.Create<IBlogPostWriteService>(out ScriptedProxy postScript);
        postScript
            .On(nameof(IBlogPostWriteService.GetForEditAsync), _ =>
                Task.FromException<BlogPostEditDto?>(new SessionExpiredException()))
            .On(nameof(IBlogPostWriteService.GetSiteAnnouncementForEditAsync), _ =>
                Task.FromException<SiteAnnouncementEditDto?>(new SessionExpiredException()));
        Services.AddSingleton(posts);
        Services.AddSingleton(ScriptedProxy.Create<IPollWriteService>(out _));
        Services.AddSingleton<IStoryReadService>(new FakeStoryReadService());

        this.AddAuthorization().SetAuthorized("mod").SetRoles("Moderator")
            .SetClaims(new Claim(ClaimTypes.NameIdentifier, UserId.ToString()));
    }

    [Fact]
    public void ABlogPostLoadRefusedForAnExpiredSession_OffersSignIn_InPlaceOfTheEditor()
    {
        IRenderedComponent<BlogPostEditorPage> cut = Render<BlogPostEditorPage>(p => p.Add(c => c.BlogPostId, BlogPostId));

        cut.Markup.Should().Contain("session has expired");
        cut.SignInLinks().Should().Be(1);
        cut.FindAll("form").Should().BeEmpty();
    }

    [Fact]
    public void AnAnnouncementLoadRefusedForAnExpiredSession_OffersSignIn_InPlaceOfTheEditor()
    {
        IRenderedComponent<SiteAnnouncementEditorPage> cut =
            Render<SiteAnnouncementEditorPage>(p => p.Add(c => c.BlogPostId, BlogPostId));

        cut.Markup.Should().Contain("session has expired");
        cut.SignInLinks().Should().Be(1);
        cut.FindAll("form").Should().BeEmpty();
    }
}
