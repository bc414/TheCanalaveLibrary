using System.Security.Claims;
using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="PollsPage"/>'s inline editor refusal (the WU-ErrorHandling2 follow-up, built by WU-TrackerFixes
/// 2026-10-13; this test added by its review fixes): a refused save hands <see cref="PollEditorForm"/> the
/// messages and the session flag together, so Sign in shows for an expired session and never beside a
/// later, different refusal. <see cref="PollEditorFormTests"/> covers the form's rendering of the flag;
/// this covers the page setting it. Also the ticks the page keeps while a poll is drawn anew; what a re-read of
/// the poll does to them is <see cref="PollViewTests"/>'. Tier: RazorComponents (bUnit).
/// </summary>
public class PollsPageTests : BunitContext
{
    private readonly ScriptedPollWriteService _polls = new();

    public PollsPageTests()
    {
        Services.AddScoped<IPollWriteService>(_ => _polls);
        JSInterop.Mode = JSRuntimeMode.Loose; // SaveHold calls the browser
        this.AddAuthorization()
            .SetAuthorized("mod")
            .SetRoles("Moderator")
            .SetClaims(new Claim(ClaimTypes.NameIdentifier, "3"));
    }

    private static Task ClickAsync(IRenderedComponent<PollsPage> cut, string text) =>
        cut.FindButton(text).ClickAsync(new MouseEventArgs());

    [Fact]
    public async Task Save_AnExpiredSession_OffersSignIn_AndALaterRefusalDropsIt()
    {
        IRenderedComponent<PollsPage> cut = Render<PollsPage>();
        await ClickAsync(cut, "New Site Poll");

        _polls.CreateException = new SessionExpiredException();
        await ClickAsync(cut, "Create Poll");

        cut.Find("[role='alert']").TextContent.Should().Contain("session has expired");
        cut.SignInLinks().Should().Be(1, "the page passes ErrorsIsSessionExpired with its error list");

        _polls.CreateException = new PollValidationException(["A poll needs a question."]);
        await ClickAsync(cut, "Create Poll");

        cut.Find("[role='alert']").TextContent.Should().Contain("A poll needs a question.");
        cut.SignInLinks().Should().Be(0, "the flag travels with the message");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATickNotYetSent_OutlastsThePollsMoveToTheArchive_AndTheReloadAfterAnotherPollsSave(bool archive)
    {
        PollDto poll = new(
            PollId: 7, PollName: "Favorite region", Description: null, DateOpened: DateTime.UtcNow.AddDays(-1), DateClosed: null,
            AllowMultiple: false, ResultsVisibility: PollResultsVisibility.Always, AnonymityMode: PollAnonymityMode.Public,
            OwnerId: 3, OwnerUserName: "mod", IsArchived: false, BlogPostId: null, Status: PollStatus.Open, ResultsVisibleToViewer: true,
            ConfigLocked: false, ViewerVotedOptionIds: [], ViewerVotedAnonymously: false, TotalVoterCount: 0,
            Options: [new PollOptionResultDto(70, "Sinnoh", 0, 0, []), new PollOptionResultDto(71, "Johto", 1, 0, [])]);
        Task<PollDto[]> read = Task.FromResult<PollDto[]>([poll]);
        TaskCompletionSource<PollDto[]> readAgain = new(); // held, so that the page draws the reload
        IPollWriteService polls = ScriptedProxy.Create<IPollWriteService>(out ScriptedProxy script);
        script
            .On(nameof(IPollReadService.GetSitePollsAsync), _ => read)
            .On(nameof(IPollReadService.GetPollAsync), _ => Task.FromResult<PollDto?>(poll with { IsArchived = true }))
            .On(nameof(IPollWriteService.SetSitePollArchivedAsync), _ => Task.CompletedTask)
            .On(nameof(IPollWriteService.CreateSitePollAsync), _ => Task.FromResult(8));
        Services.AddSingleton(polls);
        IRenderedComponent<PollsPage> cut = Render<PollsPage>();
        cut.FindAll("input[type=radio]")[1].Change(true);

        if (!archive) await ClickAsync(cut, "New Site Poll");
        read = readAgain.Task;
        Task acting = ClickAsync(cut, archive ? "Archive" : "Create Poll");
        cut.FindAll("input[type=radio]").Should().HaveCount(2, "the polls stay in place while they are read again");
        readAgain.SetResult([poll with { }]);
        await acting;

        cut.FindAll("details").Should().HaveCount(archive ? 1 : 0);
        cut.FindAll("input[type=radio]").Select(i => i.HasAttribute("checked")).Should().Equal(false, true);
    }

    /// <summary>Lists no polls and throws <see cref="CreateException"/> from a create; nothing else is used.</summary>
    private sealed class ScriptedPollWriteService : IPollWriteService
    {
        public Exception? CreateException { get; set; }

        public Task<PollDto[]> GetSitePollsAsync(bool includeArchived) => Task.FromResult(Array.Empty<PollDto>());
        public Task<int> CreateSitePollAsync(PollEditDto dto) =>
            CreateException is null ? Task.FromResult(1) : throw CreateException;

        public Task<PollDto?> VoteAsync(int pollId, int[] optionIds, bool voteAnonymously, PollAnonymityMode anonymityShown) => throw new NotSupportedException();
        public Task<int> CreateBlogPostPollAsync(int blogPostId, PollEditDto dto) => throw new NotSupportedException();
        public Task UpdatePollAsync(int pollId, PollEditDto dto) => throw new NotSupportedException();
        public Task ClosePollAsync(int pollId) => throw new NotSupportedException();
        public Task SetSitePollArchivedAsync(int pollId, bool archived) => throw new NotSupportedException();
        public Task DeletePollAsync(int pollId) => throw new NotSupportedException();
        public Task<PollDto[]> GetPollsForBlogPostAsync(int blogPostId) => throw new NotSupportedException();
        public Task<PollDto?> GetPollAsync(int pollId) => throw new NotSupportedException();
    }
}
