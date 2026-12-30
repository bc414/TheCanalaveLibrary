using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// <see cref="ServerFaultHandler"/> under real client services, as the WASM host wires it: every way
/// a service sends a request surfaces the server's fault with the server's id, and only that fault,
/// an expired session as one, a request over the time limit as a failure, and a create without an answer as what may have
/// been stored. What the server makes of one sent again is <c>CreateOnceTests</c>' (Integration). Tier: Unit.
/// </summary>
public class ServerFaultHandlerTests
{
    private const string Envelope =
        """{"title":"An unexpected error occurred.","status":500,"traceId":"0af7651916cd43dd8448eb211c80319c"}""";

    private static HttpClient NewClient(ServerFaultHandler handler) => handler.NewClient(new Uri("http://localhost/"));

    private static HttpClient Answering(HttpStatusCode status, string body) =>
        NewClient(new ServerFaultHandler(new CannedHandler(status, body)));

    public static TheoryData<string, Func<HttpClient, Task>> Calls() => new()
    {
        { "GetFromJsonAsync", http => new ClientAccountStatusReadService(http).GetMyAccountStatusAsync() },
        { "GetPagedFromJsonAsync", http => new ClientGroupReadService(http).GetListingsAsync(1, 20) },
        { "GetNullableFromJsonAsync", http => new ClientGroupReadService(http).GetByIdAsync(3) },
        { "a POST read", http => new ClientManualTreeSearchReadService(http).GetStoryNeighborsAsync(new StoryNeighborsRequest { StoryId = 1 }) },
        { "a translated write", http => new ClientCustomListWriteService(http).DeleteListAsync(3) },
        { "the reveal removal", http => new ClientContentRevealService(http).RemoveAsync(RevealedEntityType.Story, 1) },
    };

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task AServerFault_ThrowsServerFaultException_WithTheServersTraceId(
        string call, Func<HttpClient, Task> send)
    {
        Func<Task> act = () => send(Answering(HttpStatusCode.InternalServerError, Envelope));

        (await act.Should().ThrowAsync<ServerFaultException>(call))
            .Which.TraceId.Should().Be("0af7651916cd43dd8448eb211c80319c");
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task A401_ThrowsSessionExpiredException(string call, Func<HttpClient, Task> send)
    {
        Func<Task> act = () => send(Answering(HttpStatusCode.Unauthorized, """{"status":401}"""));

        await act.Should().ThrowAsync<SessionExpiredException>(call);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, "<html>Bad gateway</html>")]
    [InlineData(HttpStatusCode.InternalServerError, "")]
    [InlineData(HttpStatusCode.InternalServerError, """{"status":500}""")]
    [InlineData(HttpStatusCode.UnsupportedMediaType, """{"status":415,"traceId":"0af7651916cd43dd8448eb211c80319c"}""")]
    public async Task AFailureTheServerDidNotLog_StaysAnHttpRequestException(HttpStatusCode status, string body)
    {
        Func<Task> read = () => new ClientAccountStatusReadService(Answering(status, body)).GetMyAccountStatusAsync();
        Func<Task> write = () => new ClientCustomListWriteService(Answering(status, body)).DeleteListAsync(3);

        (await read.Should().ThrowExactlyAsync<HttpRequestException>()).Which.StatusCode.Should().Be(status);
        (await write.Should().ThrowExactlyAsync<HttpRequestException>()).Which.StatusCode.Should().Be(status);
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task ARequestOverTheLimit_ThrowsTimeoutException_NeverACancellation(
        string call, Func<HttpClient, Task> send)
    {
        foreach (HttpMessageHandler stalled in new HttpMessageHandler[] { new UnansweredHandler(), new UnfinishedBodyHandler() })
        {
            Func<Task> act = () => send(NewClient(
                new ServerFaultHandler(stalled) { Limit = TimeSpan.FromMilliseconds(50) }));

            await act.Should().ThrowExactlyAsync<TimeoutException>($"{call} over {stalled.GetType().Name}");
        }
    }

    [Fact]
    public void TheClient_HasNoTimeLimitOfItsOwn() =>
        NewClient(new ServerFaultHandler(new UnansweredHandler())).Timeout.Should().Be(Timeout.InfiniteTimeSpan,
            "its own would run out first, and answers as a cancellation");

    [Fact]
    public async Task ACallersOwnCancellation_StaysACancellation()
    {
        using CancellationTokenSource left = new(TimeSpan.FromMilliseconds(50));
        HttpClient http = NewClient(new ServerFaultHandler(new UnansweredHandler()));

        Func<Task> act = () => http.GetAsync("api/anything", left.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    public static TheoryData<HttpMessageHandler> NoAnswers() => new()
    {
        new UnansweredHandler(), new UnfinishedBodyHandler(), new CannedHandler(HttpStatusCode.BadGateway, "<html>Bad gateway</html>"),
    };

    [Theory]
    [MemberData(nameof(NoAnswers), DisableDiscoveryEnumeration = true)]
    public async Task ACreateWithoutAnAnswer_ThrowsUnansweredCreateException(HttpMessageHandler connection)
    {
        HttpClient http = NewClient(new ServerFaultHandler(connection) { Limit = TimeSpan.FromMilliseconds(50) });

        await FluentActions.Awaiting(() => new ClientCustomListWriteService(http).CreateListAsync("A list", false))
            .Should().ThrowAsync<UnansweredCreateException>();
    }

    [Fact]
    public async Task ACreatesServerFault_IsOne() =>
        await FluentActions.Awaiting(() => new ClientCustomListWriteService(Answering(HttpStatusCode.InternalServerError, Envelope))
            .CreateListAsync("A list", false)).Should().ThrowAsync<ServerFaultException>("the server answered");

    // What is sent after either is meant anew: a page opened again shows what was stored, and what is deleted may be what the
    // create had made.
    [Fact]
    public async Task AnUnansweredCreate_IsNamedToTheServer_UntilItsPageIsLeftOrOneOfItsKindDeleted()
    {
        Navigation navigation = new();
        CannedHandler connection = new(HttpStatusCode.BadGateway, "");
        HttpClient http = NewClient(new ServerFaultHandler(connection).ForgettingOnLeaving(navigation));
        ClientCustomListWriteService lists = new(http);

        string first = await KeysAsync();
        (await KeysAsync()).Should().EndWith("," + first);
        navigation.GoTo("http://localhost/messages/6?page=2");
        await http.DeleteAsync("api/comments/3");
        (await KeysAsync()).Should().Contain(first, "it is still the same page, and what was deleted is no list");
        navigation.GoTo("http://localhost/messages/7");
        (await KeysAsync()).Should().NotContain(",");
        await http.DeleteAsync("api/custom-lists/3");
        (await KeysAsync()).Should().NotContain(",");

        async Task<string> KeysAsync()
        {
            (await FluentActions.Awaiting(() => lists.CreateListAsync("A list", false)).Should().ThrowAsync<UnansweredCreateException>())
                .Which.Message.Should().Contain("does not save it twice");
            return connection.LastRequest!.Headers.GetValues(UnansweredCreateException.KeyHeader).Single();
        }
    }

    // A ban that was lifted and is given again for the same reason was answered as the first, and the account stayed active.
    [Fact]
    public async Task AnUnansweredAccountAction_IsNamedToTheServer_UntilAnAccountIsReinstated()
    {
        CannedHandler connection = new(HttpStatusCode.BadGateway, "");
        ClientModerationWriteService moderation = new(NewClient(new ServerFaultHandler(connection)));

        string first = await KeysOfABanAsync();
        (await KeysOfABanAsync()).Should().EndWith("," + first);
        await FluentActions.Awaiting(() => moderation.ReinstateUserAsync(7, "By mistake", new(AccountStatusEnum.Banned, null))).Should().ThrowAsync<HttpRequestException>();
        (await KeysOfABanAsync()).Should().NotContain(",");

        async Task<string> KeysOfABanAsync()
        {
            await FluentActions.Awaiting(() => moderation.ApplyAccountActionToUserAsync(7, 1, ModeratorActionType.BanUser, "Spam",
                    new(AccountStatusEnum.Active, null)))
                .Should().ThrowAsync<UnansweredCreateException>();
            return connection.LastRequest!.Headers.GetValues(UnansweredCreateException.KeyHeader).Single();
        }
    }

    [Fact]
    public async Task AnUnansweredAccountAction_IsNamedToTheServer_UntilAnotherIsTakenForTheSameReport()
    {
        CannedHandler connection = new(HttpStatusCode.BadGateway, "");
        ClientModerationWriteService moderation = new(NewClient(new ServerFaultHandler(connection)));

        string first = await KeysOfAsync(5, ModeratorActionType.WarnUser);
        await KeysOfAsync(55, ModeratorActionType.BanUser);
        (await KeysOfAsync(5, ModeratorActionType.WarnUser)).Should().EndWith("," + first, "the ban was over another report");
        await KeysOfAsync(5, ModeratorActionType.BanUser);
        (await KeysOfAsync(5, ModeratorActionType.WarnUser)).Should().NotContain(",");

        async Task<string> KeysOfAsync(long reportId, ModeratorActionType action)
        {
            await FluentActions.Awaiting(() => moderation.ApplyAccountActionAsync(reportId, action, "Spam", new(AccountStatusEnum.Active, null)))
                .Should().ThrowAsync<UnansweredCreateException>();
            return connection.LastRequest!.Headers.GetValues(UnansweredCreateException.KeyHeader).Single();
        }
    }

    // Nothing was undone, and the warning, or the list, was stored a second time.
    [Fact]
    public async Task AnUnansweredCreate_IsStillNamedToTheServer_AfterARefusedActionOrDeletion_OrASecondWarning()
    {
        RefusingHandler connection = new();
        HttpClient http = NewClient(new ServerFaultHandler(connection));
        ClientModerationWriteService moderation = new(http);
        ClientCustomListWriteService lists = new(http);

        string warning = await connection.KeysOfAsync(WarnAsync);
        await RefusedAsync(() => ActAsync(ModeratorActionType.SuspendUser));
        (await connection.KeysOfAsync(WarnAsync)).Should().EndWith("," + warning);
        await connection.KeysOfAsync(() => ActAsync(ModeratorActionType.WarnUser, reasonId: 2));
        (await connection.KeysOfAsync(WarnAsync)).Should().Contain(warning, "a second warning takes nothing from the first");
        await RefusedAsync(() => moderation.ReinstateUserAsync(7, "By mistake", new(AccountStatusEnum.Warned, null)));
        (await connection.KeysOfAsync(WarnAsync)).Should().Contain(warning);

        string list = await connection.KeysOfAsync(MakeAsync);
        await RefusedAsync(() => lists.DeleteListAsync(3));
        (await connection.KeysOfAsync(MakeAsync)).Should().EndWith("," + list);
        connection.Refusal = HttpStatusCode.NotFound;
        await FluentActions.Awaiting(() => lists.DeleteListAsync(3)).Should().ThrowAsync<KeyNotFoundException>();
        (await connection.KeysOfAsync(MakeAsync)).Should().NotContain(",", "it may be the list that is gone");

        Task WarnAsync() => ActAsync(ModeratorActionType.WarnUser);
        Task ActAsync(ModeratorActionType action, short reasonId = 1) =>
            moderation.ApplyAccountActionToUserAsync(7, reasonId, action, "Spam", new(AccountStatusEnum.Warned, null));
        Task MakeAsync() => lists.CreateListAsync("A list", false);
        static Task RefusedAsync(Func<Task> write) =>
            FluentActions.Awaiting(write).Should().ThrowAsync<CanalaveValidationException>();
    }

    [Fact]
    public async Task AnUnansweredCreate_IsNotNamed_WhileADeletionIsOnItsWay_NorAfterItsRefusalOnAnotherPage()
    {
        Navigation navigation = new();
        RefusingHandler connection = new();
        HttpClient http = NewClient(new ServerFaultHandler(connection).ForgettingOnLeaving(navigation));
        TaskCompletionSource answered = new();

        await connection.KeysOfAsync(MakeAsync);
        connection.Answered = answered.Task;
        Task deletion = http.DeleteAsync("api/custom-lists/3");
        (await connection.KeysOfAsync(MakeAsync)).Should().NotContain(",", "it may have deleted the first one by now");
        Task secondDeletion = http.DeleteAsync("api/custom-lists/3");
        navigation.GoTo("http://localhost/messages/7");
        answered.SetResult();
        await Task.WhenAll(deletion, secondDeletion);
        (await connection.KeysOfAsync(MakeAsync)).Should().NotContain(",", "the page was left");

        Task MakeAsync() => new ClientCustomListWriteService(http).CreateListAsync("A list", false);
    }

    // The refusal gave the create back, though the later one may have deleted what it made, and nothing was stored.
    [Theory]
    [InlineData(HttpStatusCode.NoContent, false)]
    [InlineData(HttpStatusCode.BadGateway, false)]
    [InlineData(HttpStatusCode.BadRequest, true)]
    public async Task AnUnansweredCreate_IsNamedAfterARefusedDeletion_OnlyWhereOneSentMeanwhileWasRefusedToo(
        HttpStatusCode later, bool isNamed)
    {
        RefusingHandler connection = new();
        HttpClient http = NewClient(new ServerFaultHandler(connection));
        TaskCompletionSource answered = new();

        string first = await connection.KeysOfAsync(MakeAsync);
        connection.Answered = answered.Task;
        Task deletion = http.DeleteAsync("api/custom-lists/3");
        (connection.Answered, connection.Refusal) = (Task.CompletedTask, later);
        await http.DeleteAsync("api/custom-lists/9");
        connection.Refusal = HttpStatusCode.BadRequest;
        answered.SetResult();
        await deletion;
        (await connection.KeysOfAsync(MakeAsync)).Contains(first).Should().Be(isNamed);

        Task MakeAsync() => new ClientCustomListWriteService(http).CreateListAsync("A list", false);
    }

    [Fact]
    public async Task ACreateWhosePageWasLeftBeforeItsAnswerWasLost_IsToldToBeLookedFor()
    {
        Navigation navigation = new();
        HttpClient http = NewClient(new ServerFaultHandler(new UnansweredHandler()) { Limit = TimeSpan.FromMilliseconds(200) }
            .ForgettingOnLeaving(navigation));

        Task<int> create = new ClientCustomListWriteService(http).CreateListAsync("A list", false);
        navigation.GoTo("http://localhost/messages/7");

        (await FluentActions.Awaiting(() => create).Should().ThrowAsync<UnansweredCreateException>())
            .Which.Message.Should().Contain("Look for it before you send it again.");
    }

    private sealed class Navigation : NavigationManager
    {
        public Navigation() => Initialize("http://localhost/", "http://localhost/messages/6");

        public void GoTo(string uri)
        {
            Uri = uri;
            NotifyLocationChanged(isInterceptedLink: false);
        }
    }

    /// <summary>Loses the answer to every create but a suspension, and refuses that and every other request.</summary>
    private sealed class RefusingHandler : HttpMessageHandler
    {
        private string? _keys;

        public HttpStatusCode Refusal { get; set; } = HttpStatusCode.BadRequest;

        public Task Answered { get; set; } = Task.CompletedTask;

        public async Task<string> KeysOfAsync(Func<Task> create)
        {
            await FluentActions.Awaiting(create).Should().ThrowAsync<UnansweredCreateException>();
            return _keys!;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Headers.TryGetValues(UnansweredCreateException.KeyHeader, out IEnumerable<string>? keys)
                && !request.RequestUri!.Query.Contains("SuspendUser"))
            {
                _keys = keys.Single();
                throw new HttpRequestException("Failed to fetch");
            }
            await Answered;
            return new HttpResponseMessage(Refusal);
        }
    }

    private sealed class UnansweredHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        }
    }

    private sealed class UnfinishedBodyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new UnfinishedContent() });
    }

    private sealed class UnfinishedContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override Task SerializeToStreamAsync(
            Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
            Task.Delay(Timeout.Infinite, cancellationToken);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
