using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="BlogPostPage"/>'s spoiler content interstitial (WU-B2):
/// blur curtain + "⚠ Reveal spoiler" Control for non-authors on <c>HasSpoilers</c> posts;
/// completion-gated reveal (immediate when non-story-linked or
/// <c>BlogPostDto.ViewerHasCompletedStory</c>; <see cref="ConfirmDialog"/> otherwise);
/// author auto-reveal; anonymous viewers get the curtain.
///
/// <b>Not tested here:</b> visual blur appearance (human/browser sign-off); the mature
/// content-gate path (ContentGateTests, Integration); notification generation (Integration tier).
/// Tier: RazorComponents (bUnit, no host or DB).
/// </summary>
public class BlogPostPageTests : BunitContext
{
    private const int AuthorId = 42;
    private const int ViewerId = 7;

    private readonly FakeBlogPostPageService _blogService = new();
    private readonly FakeReportSubmissionService _reports = new() { Reasons = [new ReportReasonDto(1, "Spam", null)] };
    private readonly BunitAuthorizationContext _auth;

    public BlogPostPageTests()
    {
        // Page injections: IBlogPostWriteService (post load + like), IPollReadService (poll blocks),
        // IPublicUrlProvider (SocialMetaTags). CommentSection (inside the page) injects
        // ICommentWriteService.
        Services.AddScoped<IBlogPostWriteService>(_ => _blogService);
        Services.AddScoped<IPollReadService>(_ => new FakeEmptyPollReadService());
        Services.AddScoped<IPublicUrlProvider>(_ => new PublicUrlProvider("https://test.local"));
        Services.AddScoped<ICommentWriteService>(_ => new FakeCommentWriteService());
        // CommentSection nests ReportDialog (report submission) + toast feedback — same
        // registration set GroupPageTests uses for its comment wall.
        Services.AddScoped<IReportSubmissionService>(_ => _reports);
        Services.AddScoped<IToastService>(_ => new FakeToastService());
        // RichTextView uses JS interop.
        JSInterop.Mode = JSRuntimeMode.Loose;
        _auth = this.AddAuthorization();
    }

    // ── Factory helpers ───────────────────────────────────────────────────────────

    private static BlogPostDto MakePost(
        bool hasSpoilers = false,
        int? storyId = null,
        bool viewerHasCompletedStory = false,
        BlogPostKind kind = BlogPostKind.Profile) =>
        new(
            BlogPostId: 1,
            AuthorId: AuthorId,
            AuthorDisplayName: "Author",
            Title: "Spoilery Musings",
            Content: "<p>The secret ending is revealed here.</p>",
            Rating: Rating.E,
            HasSpoilers: hasSpoilers,
            StoryId: storyId,
            LinkedStoryTitle: storyId is null ? null : "The Linked Story",
            DateCreated: new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            LastUpdatedDate: new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            LikeCount: 0,
            IsLikedByCurrentUser: false,
            IsPublished: true,
            Kind: kind,
            ViewerHasCompletedStory: viewerHasCompletedStory);

    private IRenderedComponent<BlogPostPage> RenderPage(BlogPostDto post)
    {
        _blogService.Post = post;
        return Render<BlogPostPage>(p => p.Add(c => c.BlogPostId, post.BlogPostId));
    }

    private static IElement RevealButton(IRenderedComponent<BlogPostPage> cut) =>
        cut.FindAll("button").Single(b => b.TextContent.Contains("Reveal spoiler"));

    private static bool CurtainShown(IRenderedComponent<BlogPostPage> cut) =>
        cut.FindAll("button").Any(b => b.TextContent.Contains("Reveal spoiler"));

    /// <summary>The ConfirmDialog's confirm button (label "Reveal", exact — distinct from the
    /// curtain's "⚠ Reveal spoiler" overlay button).</summary>
    private static IElement? DialogConfirmButton(IRenderedComponent<BlogPostPage> cut) =>
        cut.FindAll("button").FirstOrDefault(b => b.TextContent.Trim() == "Reveal");

    // ── Author link ───────────────────────────────────────────────────────────────

    [Fact]
    public void AuthorName_LinksToTheAuthorsProfileRoute()
    {
        // The author link pointed at /profile/{id}, a route that does not exist (404) — found in the
        // WU-AccessGateSweep2 browser pass. Profiles live at /user/{id}.
        _auth.SignInAs(ViewerId);
        var cut = RenderPage(MakePost());

        cut.FindAll("a").Single(a => a.TextContent.Trim() == "Author")
            .GetAttribute("href").Should().Be($"/user/{AuthorId}");
    }

    // ── The reader's settings ─────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // under the curtain
    public void TheText_IsAsWideAsTheReaderChose_AndInTheInkOfTheirBackground(bool hasSpoilers)
    {
        _blogService.Post = MakePost(hasSpoilers);

        IRenderedComponent<BlogPostPage> cut = Render<BlogPostPage>(p => p.Add(c => c.BlogPostId, 1)
            .AddCascadingValue(new ReaderDisplaySettings { TextWidth = 1400, ReadingBackground = ReadingBackgroundEnum.Dark }));

        cut.Find("article").GetAttribute("style").Should().Contain("1400px");
        cut.FindAll(".rich-text").Single(t => t.TextContent.Contains("The secret ending"))
            .ParentElement!.GetAttribute("style").Should().Contain(";color:#D9D6CC", "nothing stands between the text and the ground it is on, to give it another ink");
    }

    // ── Like ──────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("♡", true)]
    [InlineData("♥", false)]
    public async Task LikeClick_SendsWhatTheButtonSaid(string heart, bool isLiked)
    {
        _auth.SignInAs(ViewerId);
        var cut = RenderPage(MakePost() with { IsLikedByCurrentUser = !isLiked });

        await cut.FindAll("button").Single(b => b.TextContent.Contains(heart)).ClickAsync(new());

        _blogService.SetLikeCalls.Should().Equal((1, isLiked));
    }

    [Fact]
    public async Task ALikeStoredWithoutItsCount_KeepsTheCountShown()
    {
        _auth.SignInAs(ViewerId);
        _blogService.LikeCount = null;
        var cut = RenderPage(MakePost() with { LikeCount = 3 });

        await cut.FindAll("button").Single(b => b.TextContent.Contains('♡')).ClickAsync(new());

        cut.FindAll("button").Should().ContainSingle(b => b.TextContent.Contains("♥ 4"));
    }

    // ── Edit link (WU-TptHardDelete) ──────────────────────────────────────────────

    private static IElement? EditLink(IRenderedComponent<BlogPostPage> cut) =>
        cut.FindAll("a").FirstOrDefault(a => a.TextContent.Trim() == "Edit");

    [Fact]
    public void ProfilePost_Author_SeesEditLink_ToTheProfileEditor()
    {
        _auth.SignInAs(AuthorId);
        var cut = RenderPage(MakePost(kind: BlogPostKind.Profile));

        EditLink(cut).Should().NotBeNull();
        EditLink(cut)!.GetAttribute("href").Should().Be("/blog/1/edit");
    }

    [Theory]
    [InlineData(BlogPostKind.Group)]
    [InlineData(BlogPostKind.Site)]
    public void NonProfilePost_Author_SeesNoEditLink(BlogPostKind kind)
    {
        // /blog/{id}/edit is the profile-post editor; the profile update path answers not-found for a
        // group or site id (the owner ruling's per-subtype lifecycle), so the link would dead-end.
        _auth.SignInAs(AuthorId);
        var cut = RenderPage(MakePost(kind: kind));

        EditLink(cut).Should().BeNull($"a {kind} post's author has no profile-editor route");
    }

    [Fact]
    public void ProfilePost_NonAuthor_SeesNoEditLink()
    {
        _auth.SignInAs(ViewerId);
        var cut = RenderPage(MakePost(kind: BlogPostKind.Profile));

        EditLink(cut).Should().BeNull();
    }

    // ── Curtain visibility ────────────────────────────────────────────────────────

    [Fact]
    public void SpoilerPost_NonAuthor_RendersBlurCurtain()
    {
        _auth.SignInAs(ViewerId);
        var cut = RenderPage(MakePost(hasSpoilers: true));

        CurtainShown(cut).Should().BeTrue("a HasSpoilers post must render spoiler-covered for non-authors");
        cut.Markup.Should().Contain("blur-md");
    }

    [Fact]
    public void SpoilerPost_AnonymousViewer_RendersBlurCurtain()
    {
        var cut = RenderPage(MakePost(hasSpoilers: true));

        CurtainShown(cut).Should().BeTrue("anonymous viewers get the curtain too");
    }

    [Fact]
    public void SpoilerPost_Author_SeesNoCurtain()
    {
        _auth.SignInAs(AuthorId);
        var cut = RenderPage(MakePost(hasSpoilers: true));

        CurtainShown(cut).Should().BeFalse("the author wrote the spoiler — auto-reveal");
        cut.Markup.Should().Contain("secret ending");
    }

    [Fact]
    public void NonSpoilerPost_HasNoCurtain()
    {
        _auth.SignInAs(ViewerId);
        var cut = RenderPage(MakePost(hasSpoilers: false));

        CurtainShown(cut).Should().BeFalse();
    }

    // ── Reveal flow ───────────────────────────────────────────────────────────────

    [Fact]
    public void NonStoryLinkedSpoiler_RevealClick_UnblursImmediately()
    {
        _auth.SignInAs(ViewerId);
        var cut = RenderPage(MakePost(hasSpoilers: true, storyId: null));

        RevealButton(cut).Click();

        CurtainShown(cut).Should().BeFalse("nothing to completion-gate on — immediate reveal");
        cut.Markup.Should().NotContain("blur-md");
        cut.Markup.Should().NotContain("You haven't finished the linked story");
    }

    [Fact]
    public void StoryLinked_ViewerCompleted_RevealClick_UnblursWithoutDialog()
    {
        _auth.SignInAs(ViewerId);
        var cut = RenderPage(MakePost(hasSpoilers: true, storyId: 5, viewerHasCompletedStory: true));

        RevealButton(cut).Click();

        CurtainShown(cut).Should().BeFalse("a viewer who finished the linked story reveals in one click");
        cut.Markup.Should().NotContain("You haven't finished the linked story");
    }

    [Fact]
    public void StoryLinked_ViewerNotCompleted_RevealClick_OpensConfirmDialog_StaysBlurred()
    {
        _auth.SignInAs(ViewerId);
        var cut = RenderPage(MakePost(hasSpoilers: true, storyId: 5, viewerHasCompletedStory: false));

        RevealButton(cut).Click();

        cut.Markup.Should().Contain("You haven't finished the linked story",
            "not-completed viewers get the confirm step first");
        cut.Markup.Should().Contain("blur-md", "content stays covered until the dialog is confirmed");
    }

    [Fact]
    public void StoryLinked_ViewerNotCompleted_ConfirmingDialog_Reveals()
    {
        _auth.SignInAs(ViewerId);
        var cut = RenderPage(MakePost(hasSpoilers: true, storyId: 5, viewerHasCompletedStory: false));

        RevealButton(cut).Click();
        DialogConfirmButton(cut)!.Click();

        CurtainShown(cut).Should().BeFalse("confirming the dialog reveals the content");
        cut.Markup.Should().Contain("secret ending");
    }

    [Fact]
    public void StoryLinked_ViewerNotCompleted_CancellingDialog_StaysCovered()
    {
        _auth.SignInAs(ViewerId);
        var cut = RenderPage(MakePost(hasSpoilers: true, storyId: 5, viewerHasCompletedStory: false));

        RevealButton(cut).Click();
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Back").Click();

        CurtainShown(cut).Should().BeTrue("cancelling must keep the curtain in place");
        cut.Markup.Should().Contain("blur-md");
    }

    // ── Fakes (local to this page's injection needs) ─────────────────────────────

    private sealed class FakeBlogPostPageService : IBlogPostWriteService
    {
        public BlogPostDto? Post { get; set; }

        public Task<BlogPostDto?> GetByIdAsync(int blogPostId) => Task.FromResult(Post);

        public Task<GatedMetadataDto?> GetBlogPostGateAsync(int blogPostId) =>
            Task.FromResult<GatedMetadataDto?>(null);

        public Task<(BlogPostListingDto[] Items, int TotalCount)> GetByAuthorAsync(
            int authorId, int page, int pageSize, bool includeUnpublished = false) =>
            Task.FromResult((Array.Empty<BlogPostListingDto>(), 0));

        public Task<BlogPostEditDto?> GetForEditAsync(int blogPostId) =>
            Task.FromResult<BlogPostEditDto?>(null);

        public Task<(BlogPostListingDto[] Items, int TotalCount)> GetByGroupAsync(
            int groupId, int page, int pageSize) =>
            Task.FromResult((Array.Empty<BlogPostListingDto>(), 0));

        public Task<(BlogPostListingDto[] Items, int TotalCount)> GetSiteAnnouncementsAsync(
            int page, int pageSize, bool includeUnpublished = false) =>
            Task.FromResult((Array.Empty<BlogPostListingDto>(), 0));

        public Task<SiteAnnouncementEditDto?> GetSiteAnnouncementForEditAsync(int blogPostId) =>
            Task.FromResult<SiteAnnouncementEditDto?>(null);

        public Task<int> CreateProfileBlogPostAsync(CreateProfileBlogPostDto dto) =>
            throw new NotImplementedException();

        public Task UpdateBlogPostAsync(UpdateBlogPostDto dto) =>
            throw new NotImplementedException();

        public Task DeleteBlogPostAsync(int blogPostId) =>
            throw new NotImplementedException();

        public List<(int Id, bool IsLiked)> SetLikeCalls { get; } = [];

        public int? LikeCount { get; set; } = 1;

        public Task<LikeResultDto> SetLikeAsync(int blogPostId, bool isLiked)
        {
            SetLikeCalls.Add((blogPostId, isLiked));
            return Task.FromResult(new LikeResultDto(LikeCount, isLiked));
        }

        public Task<int> CreateGroupBlogPostAsync(CreateGroupBlogPostDto dto) =>
            throw new NotImplementedException();

        public Task DeleteGroupBlogPostAsync(int blogPostId) =>
            throw new NotImplementedException();

        public Task<int> CreateSiteBlogPostAsync(CreateSiteBlogPostDto dto) =>
            throw new NotImplementedException();

        public Task UpdateSiteBlogPostAsync(UpdateSiteBlogPostDto dto) =>
            throw new NotImplementedException();

        public Task DeleteSiteBlogPostAsync(int blogPostId) =>
            throw new NotImplementedException();
    }

    private sealed class FakeEmptyPollReadService : IPollReadService
    {
        public Task<PollDto[]> GetSitePollsAsync(bool includeArchived) => Task.FromResult(Array.Empty<PollDto>());
        public Task<PollDto[]> GetPollsForBlogPostAsync(int blogPostId) => Task.FromResult(Array.Empty<PollDto>());
        public Task<PollDto?> GetPollAsync(int pollId) => Task.FromResult<PollDto?>(null);
    }

    // ── Report post ───────────────────────────────────────────────────────────────

    private static IElement? ReportPostButton(IRenderedComponent<BlogPostPage> cut) =>
        cut.FindAll("button").FirstOrDefault(b => b.TextContent.Trim() == "Report post");

    [Fact]
    public async Task SignedInNonAuthor_SeesReportPost_WhichOpensTheReportDialog_AndFilesABlogPostReport()
    {
        _auth.SignInAs(ViewerId);
        var cut = RenderPage(MakePost());

        ReportPostButton(cut).Should().NotBeNull();
        ReportPostButton(cut)!.Click();

        cut.Find("[role='dialog'][aria-label='Report Content']").Should().NotBeNull(
            "the page hosts its own ReportDialog for the post");

        await ReportDialogDriver.SubmitAsync(cut);
        _reports.Submitted.Should().ContainSingle().Which
            .Should().Match<SubmitReportRequest>(r => r.EntityType == ReportedEntityType.BlogPost && r.EntityId == 1);
    }

    [Fact]
    public void ReportPost_IsHidden_ForTheAuthor()
    {
        _auth.SignInAs(AuthorId);
        ReportPostButton(RenderPage(MakePost())).Should().BeNull("nobody reports their own post");
    }

    [Theory]
    [InlineData(BlogPostKind.Group, true)]
    [InlineData(BlogPostKind.Site, false)] // staff announcements
    public void ReportPost_ByPostKind(BlogPostKind kind, bool offered)
    {
        _auth.SignInAs(ViewerId);
        (ReportPostButton(RenderPage(MakePost(kind: kind))) is not null).Should().Be(offered);
    }

    [Fact]
    public void ReportPost_IsHidden_ForAnonymousViewers()
    {
        ReportPostButton(RenderPage(MakePost())).Should().BeNull("the report endpoint requires auth");
    }
}
