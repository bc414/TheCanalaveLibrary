using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A client service sends what makes something by <c>PostCreateAsync</c>, so that the page never calls it failed where its
/// answer was lost and the next press does not store it twice. The scan finds every other POST. One listed here makes no new
/// thing: it only reads, or changes what is there already. A second press of such a change may still be refused, or notify
/// somebody again who has read the first notice. Eight chapters imported in a request whose answer was lost were offered for
/// import again (2026-12-24). What the server does with one sent again is <c>CreateOnceTests</c>' (Integration). Tier: Unit.
/// </summary>
public partial class CreatePostTests
{
    private static readonly string[] MakesNothing =
    [
        // Reads, whose request is too long for a URL, and the parse of a file.
        "ClientCoOccurrenceReadService.Post", "ClientManualTreeSearchReadService.GetStoryNeighborsAsync",
        "ClientManualTreeSearchReadService.GetUserNeighborsAsync", "ClientTreeSearchReadService.SearchAsync",
        "ClientStoryReadService.GetListingsByIdsAsync", "ClientStoryReadService.GetListingsByIdsAsync",
        "ClientStoryReadService.GetGatedCardsAsync", "ClientStoryReadService.GetRandomBatchAsync",
        "ClientUserStoryInteractionReadService.GetStatesByStoryIdsAsync",
        "ClientContentImportService.ParseSingleAsync", "ClientContentImportService.ParseDocumentAsync",
        "ClientContentImportService.ParseEpubAsync", "ClientContentImportService.ResplitAsync",

        // Pages send these by themselves, and nobody is told how they went.
        "ClientReadingProgressWriteService.RecordProgressAsync", "ClientUserActivityWriteService.RecordActivityAsync",
        "ClientViewCountWriteService.RecordViewAsync",

        // A state of something that is there already.
        "ClientPollWriteService.ClosePollAsync", "ClientPollWriteService.SetSitePollArchivedAsync", "ClientPollWriteService.VoteAsync",
        "ClientStoryAcknowledgmentWriteService.AcceptAsync", "ClientStoryAcknowledgmentWriteService.DeclineAsync",
        "ClientStoryLineageWriteService.ApproveLineageAsync", "ClientStoryLineageWriteService.RejectLineageAsync",
        "ClientFollowingWriteService.FollowAsync", "ClientGroupWriteService.JoinAsync", "ClientGroupWriteService.LeaveAsync",
        "ClientModerationWriteService.ClaimReportAsync", "ClientModerationWriteService.ResolveNoActionAsync",
        "ClientModerationWriteService.ResolveWithRemovalAsync", "ClientModerationWriteService.ReinstateUserAsync",
        "ClientModerationWriteService.AssignGroupAdminAsync", "ClientModerationWriteService.ApproveStoryAsync",
        "ClientModerationWriteService.RejectStoryAsync", "ClientModerationWriteService.SetCanAutoApproveAsync",
        "ClientNotificationWriteService.MarkAsReadAsync", "ClientNotificationWriteService.MarkAllAsReadAsync",
        "ClientUserSettingsService.UploadProfilePictureAsync", "ClientSiteSettingsWriteService.SetIntsAsync",
        "ClientRecommendationWriteService.RequestRevisionAsync", "ClientRecommendationWriteService.RemoveAsync",
        "ClientRecommendationWriteService.UnblockAsync", "ClientRecommendationWriteService.RecordSuccessAsync",
        "ClientRecommendationWriteService.DismissHelpfulPromptAsync",
        "ClientExternalVerificationWriteService.EnsureMyVerificationCodeAsync",
        "ClientExternalVerificationWriteService.SubmitAccountForVerificationAsync",
        "ClientExternalVerificationWriteService.RequestLinkVerificationAsync",
        "ClientExternalVerificationWriteService.ApproveAccountVerificationAsync",
        "ClientExternalVerificationWriteService.RejectAccountVerificationAsync",
        "ClientExternalVerificationWriteService.ApproveLinkVerificationAsync",
        "ClientExternalVerificationWriteService.RejectLinkVerificationAsync",
        "ClientStoryWriteService.TransitionStatusAsync", "ClientStoryWriteService.UploadCoverArtAsync",
        "ClientFanonWriteService.NotifyNewAuthorsAsync", "ClientFanonWriteService.AdoptAsync", "ClientFanonWriteService.AdoptAllAsync",
        "ClientUserStoryInteractionWriteService.SetUserStoryInteractionStateAsync",
        "ClientUserStoryInteractionWriteService.SetReadItLaterFromRecommendationAsync",
        "ClientUserStoryInteractionWriteService.MarkStartedAsync", "ClientUserStoryInteractionWriteService.MarkCompletedAsync",
    ];

    [Fact]
    public void APostThatMakesSomething_IsSentAsACreate() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.Client", "*.cs")
            .Where(f => f.Name != "ClientHttpHelpers.cs")
            .SelectMany(f => PlainPosts(f.Text).Select(method => $"{f.Name[..^3]}.{method}"))
            .Should().BeEquivalentTo(MakesNothing, "a new one is a create, sent by PostCreateAsync, or is listed here");

    [Theory]
    [InlineData("await Http.PostAsJsonAsync(a, b);", true)]
    [InlineData("await http.PostAsync(\n a, null);", true)]
    [InlineData("await Http.SendAsync(new(HttpMethod.Post, a));", true)]
    [InlineData("await Http.PostCreateAsJsonAsync(a, b);", false)]
    [InlineData("await Http.PutAsJsonAsync(a, b);", false)]
    public void TheScanSeesAPlainPost(string body, bool found) =>
        PlainPosts($"public async Task MakeAsync(int a)\n{{ {body} }}").Should().Equal(found ? ["MakeAsync"] : []);

    private static IEnumerable<string> PlainPosts(string source)
    {
        source = UncaughtRefusalTests.WithoutComments(source);
        return PlainPost().Matches(source)
            .Select(post => Method().Matches(source[..post.Index])[^1].Groups[1].Value);
    }

    [GeneratedRegex(@"\.Post(AsJson)?Async\(|HttpMethod\.Post\b")]
    private static partial Regex PlainPost();

    [GeneratedRegex(@"(?:public|private|protected)[^\n(=]*\s(\w+)(?:<\w+>)?\(")]
    private static partial Regex Method();
}
