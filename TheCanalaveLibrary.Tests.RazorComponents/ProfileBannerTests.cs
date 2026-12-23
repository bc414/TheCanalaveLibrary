using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="ProfileBanner"/> (WU30) covering the follow→vouch seam:
/// vouching is follow-gated, and <see cref="FollowButton"/> owns its own toggle (self-contained
/// write), so the banner has to hear about a follow made in the same visit or the vouch affordance
/// stays hidden until a reload.
///
/// <b>What is NOT tested here:</b> the vouch dialog's EditorView (Quill is JS-backed — manual band)
/// and service persistence (<c>FollowingWriteServiceTests</c>, Integration tier).
///
/// JSInterop is Loose so the vouch dialog's EditorView JS calls don't throw when it renders.
/// </summary>
public class ProfileBannerTests : BunitContext
{
    private readonly FakeFollowingWriteService _fakeService = new();

    public ProfileBannerTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddScoped<IFollowingWriteService>(_ => _fakeService);
    }

    private static ProfileHeaderDto Header() => new(
        UserId: 7,
        Username: "ReaderGamma",
        AvatarUrl: null,
        Tagline: null,
        Badges: [],
        OutgoingVouches: [],
        Stats: null,
        ProfileVisibility: ProfileVisibility.Public,
        AllowProfileComments: SocialInteractionPermission.Public,
        ShowUserStats: false,
        LastSeenUtc: null,
        VerificationCode: null);

    private IRenderedComponent<ProfileBanner> RenderBanner(UserRelationshipStateDto relationship) =>
        Render<ProfileBanner>(p => p
            .Add(c => c.Header, Header())
            .Add(c => c.IsOwner, false)
            .Add(c => c.RelationshipState, relationship));

    [Fact]
    public void ProfileBanner_WhenNotFollowing_RendersNoVouchButton()
    {
        IRenderedComponent<ProfileBanner> cut = RenderBanner(
            new UserRelationshipStateDto(IsFollowing: false, ReceiveAlerts: false, IsVouched: false, OutgoingVouchCount: 0));

        cut.FindAll("button").Select(b => b.TextContent.Trim())
            .Should().NotContain("Vouch");
    }

    [Fact]
    public void ProfileBanner_WhenAlreadyFollowing_RendersVouchButton()
    {
        IRenderedComponent<ProfileBanner> cut = RenderBanner(
            new UserRelationshipStateDto(IsFollowing: true, ReceiveAlerts: true, IsVouched: false, OutgoingVouchCount: 0));

        cut.FindAll("button").Select(b => b.TextContent.Trim())
            .Should().Contain("Vouch");
    }

    [Fact]
    public void ProfileBanner_AfterFollowingInTheSameVisit_RevealsVouchButton_WithoutAReload()
    {
        IRenderedComponent<ProfileBanner> cut = RenderBanner(
            new UserRelationshipStateDto(IsFollowing: false, ReceiveAlerts: false, IsVouched: false, OutgoingVouchCount: 0));

        cut.FindButton("Follow").Click();

        cut.FindAll("button").Select(b => b.TextContent.Trim())
            .Should().Contain("Vouch", "the follow just made in this visit gates the vouch affordance");
    }

    [Fact]
    public void ProfileBanner_BellRefusedBecauseTheFollowIsGone_ShowsFollowWithNoBellOrVouch_AndKeepsTheRefusal()
    {
        _fakeService.WriteThrows = new FollowingValidationException(["You are not following this user."]);
        IRenderedComponent<ProfileBanner> cut = RenderBanner(
            new UserRelationshipStateDto(IsFollowing: true, ReceiveAlerts: true, IsVouched: false, OutgoingVouchCount: 0));

        cut.Find("button[aria-label='Disable alerts']").Click();

        cut.FindAll("button").Select(b => b.TextContent.Trim())
            .Should().Equal(["Follow"], "another tab ended the follow, and with it the bell and the vouch control");
        cut.Find("[role=alert]").TextContent.Should().Contain("You are not following this user.");
    }
}
