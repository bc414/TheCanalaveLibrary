using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// <see cref="PageLoader"/>'s own rules, apart from the four pages that own one: which answer is shown, whose a failure is,
/// when a call ends, and what the page says of a reload that failed. Tier: Unit.
/// </summary>
public class PageLoaderTests
{
    private readonly FakeLogger _log = new();
    private readonly PageLoader _loader;
    private readonly List<TaskCompletionSource<string>> _answers = [];
    private string? _shown;
    private int _groupId = 7;

    public PageLoaderTests() => _loader = new PageLoader(_log, "group {GroupId}", () => [_groupId]);

    private async Task<Action> ReadAsync()
    {
        TaskCompletionSource<string> answer = new();
        _answers.Add(answer);
        string read = await answer.Task;
        return () => _shown = read;
    }

    private Task Show() => _loader.ShowAsync(ReadAsync);
    private Task Reload(bool refused = false) => _loader.ReloadAsync(ReadAsync, refused);
    private void Answer(int nth, string read) => _answers[nth].SetResult(read);
    private void Fail(int nth, Exception? failure = null) => _answers[nth].SetException(failure ?? new InvalidOperationException($"Fault {nth}."));
    private IEnumerable<string> Logged(LogLevel level) =>
        _log.Collector.GetSnapshot().Where(r => r.Level == level).Select(r => r.Exception!.Message);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyTheLastReadAskedForIsShown(bool reload)
    {
        Task first = Show(), last = reload ? Reload() : Show();
        Answer(1, "last");
        Answer(0, "first");
        await first;
        await last;

        _shown.Should().Be("last");
    }

    [Fact]
    public async Task AReadAnsweredAtOnce_IsShown()
    {
        await _loader.ShowAsync(() => Task.FromResult<Action>(() => _shown = "at once"));

        _shown.Should().Be("at once");
    }

    [Fact]
    public async Task AFailedRead_ReachesWhoAskedForIt_AndLeavesWhatIsShown()
    {
        Task first = Show();
        Answer(0, "first");
        await first;
        Task next = Show();
        Fail(1);

        await next.Awaiting(t => t).Should().ThrowAsync<InvalidOperationException>().WithMessage("Fault 1.");
        _shown.Should().Be("first");
        _loader.OutOfDate.Should().BeNull("nothing has changed what is shown");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailureThatComesAfterALaterRead_GoesNoFurtherThanTheLog(bool reload)
    {
        Task first = reload ? Reload() : Show();
        _groupId = 8;
        Task last = Show();
        Answer(1, "last");
        Fail(0, new SessionExpiredException());
        await first;
        await last;

        _shown.Should().Be("last");
        _loader.OutOfDate.Should().BeNull();
        Logged(LogLevel.Warning).Should().Equal(new SessionExpiredException().Message);
        _log.LatestRecord.GetStructuredStateValue("GroupId").Should().Be("7", "it is what that read was of");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EachCallEndsWithTheLastReadAskedFor(bool reload)
    {
        Task answered = reload ? Reload() : Show(), neverAnswered = Show(), last = Reload();
        Answer(0, "first");
        answered.IsCompleted.Should().BeFalse("what is shown is still older than what it asked for");

        Answer(2, "last");
        await Task.WhenAll(answered, neverAnswered, last);
        _shown.Should().Be("last");
    }

    [Theory]
    [InlineData(false, "Your action went through, but what this page shows is out of date.")]
    [InlineData(true, "What this page shows is out of date.")]
    public async Task AFailedReload_SaysThatThePageIsOutOfDate_UntilAReadHasSucceeded(bool refused, string says)
    {
        Task show = Show();
        Answer(0, "first");
        await show;
        Task reload = Reload(refused);
        Fail(1, new SessionExpiredException());
        await reload;

        _shown.Should().Be("first");
        _loader.OutOfDate.Should().ContainSingle().Which.Should().StartWith(says).And.EndWith(new SessionExpiredException().Message);
        _loader.OutOfDateIsSessionExpired.Should().BeTrue();

        Task failing = Show();
        Fail(2);
        await failing.Awaiting(t => t).Should().ThrowAsync<InvalidOperationException>();
        _loader.OutOfDate.Should().NotBeNull("nothing has been read again");

        Task succeeding = Show();
        Answer(3, "second");
        await succeeding;
        _loader.OutOfDate.Should().BeNull();
        _loader.OutOfDateIsSessionExpired.Should().BeFalse();
    }

    [Fact]
    public async Task AnUnexpectedFailureOfAReload_IsLoggedWithWhatWasRead_AndNeverSaysToTryAgain()
    {
        Task reload = Reload();
        Fail(0);
        await reload;

        _loader.OutOfDate.Should().ContainSingle().Which.Should().Contain("Reload the page").And.NotContain("try again");
        FakeLogRecord record = _log.Collector.GetSnapshot().Should().ContainSingle().Which;
        record.Level.Should().Be(LogLevel.Error);
        record.GetStructuredStateValue("GroupId").Should().Be("7");
    }

    // The refusal's reload took the place of the accepted action's, so it has to say that one went through.
    [Fact]
    public async Task ARefusalsFailedReload_StillSaysThatAnEarlierActionWentThrough_UntilAReadHasSucceeded()
    {
        Task accepted = Reload(), refused = Reload(refused: true);
        Fail(1);
        Answer(0, "too late");
        await Task.WhenAll(accepted, refused);
        _shown.Should().BeNull();
        _loader.OutOfDate.Should().ContainSingle().Which.Should().StartWith("Your action went through");
        Logged(LogLevel.Error).Should().Equal(["Fault 1."], "one failure is logged once");

        Task read = Reload(refused: true);
        Answer(2, "read");
        await read;
        Task again = Reload(refused: true);
        Fail(3);
        await again;
        _loader.OutOfDate.Should().ContainSingle().Which.Should().StartWith("What this page shows");
    }

    [Fact]
    public async Task AReadOvertakenByAReloadThatFails_LeavesTheFailureToTheReload()
    {
        Task show = Show(), reload = Reload();
        Fail(1);
        Answer(0, "too late");

        await show.Awaiting(t => t).Should().NotThrowAsync("it would replace the page");
        await reload;
        _shown.Should().BeNull();
        _loader.OutOfDate.Should().NotBeNull();
    }

    // The page turn's own message says nothing of the action, whose reload it took the place of.
    [Fact]
    public async Task AReloadOvertakenByAReadThatFails_SaysThatThePageIsOutOfDate()
    {
        Task reload = Reload(), show = Show();
        Answer(0, "too late");
        Fail(1);

        await show.Awaiting(t => t).Should().ThrowAsync<InvalidOperationException>();
        await reload;
        _loader.OutOfDate.Should().ContainSingle().Which.Should().StartWith("Your action went through");
        Logged(LogLevel.Error).Should().BeEmpty("the page turn's failure is logged where it is said");
    }
}
