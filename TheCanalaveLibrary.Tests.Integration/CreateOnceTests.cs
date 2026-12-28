using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Npgsql;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A create whose answer was lost is said to be so and stored once though it is sent again, through the WASM client's
/// services and the server's pipeline (<see cref="ServerFaultHandler"/>, <see cref="CreateOnceMiddleware"/>). Which
/// creates go this way is the Unit tier's <c>CreatePostTests</c>'. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public sealed class CreateOnceTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _authorId;
    private int _storyId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _authorId = await SeedUserAsync("author");
        SetActiveUser(_authorId);
        _storyId = await SeedStoryAsync(_authorId);
    }

    [Fact]
    public async Task AnImportWhoseAnswerWasLost_SentAgain_IsStoredOnce_AndAnswersAsTheFirst()
    {
        Connection connection = new(Factory.Server.CreateHandler());
        ClientChapterWriteService chapters = new(connection.NewClient());

        connection.LosesTheAnswer = true;
        (await FluentActions.Awaiting(() => ImportAsync(chapters, "One", "Two")).Should().ThrowAsync<UnansweredCreateException>())
            .Which.Message.Should().Contain("may have been saved").And.Contain("does not save it twice");
        (await FluentActions.Awaiting(() => ImportAsync(chapters, "One", "Two")).Should().ThrowAsync<UnansweredCreateException>())
            .Which.InnerException.Should().BeOfType<HttpRequestException>();
        connection.LosesTheAnswer = false;

        (await ImportAsync(chapters, "One", "Two")).Should().Be(2);
        (await ChapterCountAsync()).Should().Be(2);

        (await ImportAsync(chapters, "One", "Two")).Should().Be(2);
        (await ChapterCountAsync()).Should().Be(4, "once an answer has come, the same one is meant anew");
    }

    [Fact]
    public async Task ACreateThatNeverArrived_IsStoredByTheNextPress()
    {
        Connection connection = new(Factory.Server.CreateHandler()) { LosesTheRequest = true };
        ClientChapterWriteService chapters = new(connection.NewClient());
        await FluentActions.Awaiting(() => ImportAsync(chapters, "One")).Should().ThrowAsync<UnansweredCreateException>();
        connection.LosesTheRequest = false;

        (await ImportAsync(chapters, "One, changed since")).Should().Be(1);

        (await ChapterCountAsync()).Should().Be(1);
    }

    // Two rows of one page, or replies to two people, each saved to the same address.
    [Fact]
    public async Task TwoUnansweredCreates_AreBothStored_AndEachKnownAgain()
    {
        Connection connection = new(Factory.Server.CreateHandler()) { LosesTheAnswer = true };
        ClientChapterWriteService chapters = new(connection.NewClient());
        await FluentActions.Awaiting(() => ImportAsync(chapters, "One")).Should().ThrowAsync<UnansweredCreateException>();
        connection.LosesTheRequest = true;
        await FluentActions.Awaiting(() => ImportAsync(chapters, "One")).Should().ThrowAsync<UnansweredCreateException>();
        connection.LosesTheRequest = false;
        await FluentActions.Awaiting(() => ImportAsync(chapters, "Two")).Should().ThrowAsync<UnansweredCreateException>();
        connection.LosesTheAnswer = false;
        (await ChapterCountAsync()).Should().Be(2);

        await ImportAsync(chapters, "Two");
        await ImportAsync(chapters, "One");

        (await ChapterCountAsync()).Should().Be(2);
    }

    // Put on a list with the answer lost, seen there, taken off, and put on again.
    [Fact]
    public async Task ACreateSentAgain_OnceWhatItMadeWasDeleted_IsStoredAnew()
    {
        Connection connection = new(Factory.Server.CreateHandler());
        ClientCustomListWriteService lists = new(connection.NewClient());
        int listId = await lists.CreateListAsync("A list", isPublic: false);
        connection.LosesTheAnswer = true;
        await FluentActions.Awaiting(() => lists.AddStoryAsync(listId, _storyId)).Should().ThrowAsync<UnansweredCreateException>();
        connection.LosesTheAnswer = false;

        await lists.RemoveStoryAsync(listId, _storyId);
        await lists.AddStoryAsync(listId, _storyId);

        (await CountAsync($"""SELECT count(*)::int AS "Value" FROM custom_list_entries""")).Should().Be(1);
    }

    // The browser gives up while the server is still storing, and the next press comes before that has ended.
    [Fact]
    public async Task ACreateGivenUpOnWhileItIsStored_IsWaitedFor_AndAnswersTheNextPress()
    {
        Connection connection = new(Factory.Server.CreateHandler());
        ClientChapterWriteService chapters = new(connection.NewClient(TimeSpan.FromSeconds(2)));
        Task<int> again;

        await using (NpgsqlConnection other = new(ConnectionString))
        {
            await other.OpenAsync();
            await using NpgsqlTransaction holds = await other.BeginTransactionAsync();
            await new NpgsqlCommand($"SELECT 1 FROM stories WHERE story_id = {_storyId} FOR UPDATE", other, holds).ExecuteNonQueryAsync();
            await FluentActions.Awaiting(() => ImportAsync(chapters, "One")).Should().ThrowAsync<UnansweredCreateException>();
            again = ImportAsync(chapters, "One");
            await Task.Delay(300);
            again.IsCompleted.Should().BeFalse("the first is still being stored");
            await holds.CommitAsync();
        }

        (await again).Should().Be(1);
        (await ChapterCountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task TheSameKey_IsAnotherMembersOwn_AndARefusedCreateIsNotKept()
    {
        HttpClient http = Factory.CreateClient();
        (await PostListAsync(http, "")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        HttpResponseMessage first = await PostListAsync(http, "Mine"), repeated = await PostListAsync(http, "Mine");
        SetActiveUser(await SeedUserAsync("other"));
        HttpResponseMessage others = await PostListAsync(http, "Mine");

        int id = await first.Content.ReadFromJsonAsync<int>();
        (await repeated.Content.ReadFromJsonAsync<int>()).Should().Be(id);
        repeated.StatusCode.Should().Be(first.StatusCode);
        (await others.Content.ReadFromJsonAsync<int>()).Should().NotBe(id);
        (await CountAsync($"""SELECT count(*)::int AS "Value" FROM custom_lists""")).Should().Be(2);
    }

    [Fact]
    public async Task AReadWithAKey_IsNotAnsweredAsAnEarlierOne()
    {
        HttpClient http = Factory.CreateClient();
        await SendAsync(http, HttpMethod.Get, "/api/custom-lists/mine");
        await PostListAsync(http, "Mine");

        HttpResponseMessage lists = await SendAsync(http, HttpMethod.Get, "/api/custom-lists/mine");

        (await lists.Content.ReadAsStringAsync()).Should().Contain("Mine");
    }

    private Task<HttpResponseMessage> PostListAsync(HttpClient http, string name) =>
        SendAsync(http, HttpMethod.Post, $"/api/custom-lists?listName={name}&isPublic=false");

    private readonly string _key = Guid.NewGuid().ToString("N");

    private Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string url)
    {
        HttpRequestMessage request = new(method, url);
        request.Headers.Add(UnansweredCreateException.KeyHeader, _key);
        return http.SendAsync(request);
    }

    private Task<int> ImportAsync(ClientChapterWriteService chapters, params string[] titles) =>
        chapters.CreateImportedChaptersAsync(new ImportChaptersDto(_storyId,
            [.. titles.Select(t => new ImportedChapterDraft(t, "<p>Some words.</p>", 2, []))]));

    private Task<int> ChapterCountAsync() =>
        CountAsync($"""SELECT count(*)::int AS "Value" FROM chapters WHERE story_id = {_storyId}""");

    private sealed class Connection(HttpMessageHandler server) : DelegatingHandler(server)
    {
        public bool LosesTheRequest { get; set; }
        public bool LosesTheAnswer { get; set; }

        public HttpClient NewClient(TimeSpan? limit = null) =>
            new ServerFaultHandler(this) { Limit = limit ?? TimeSpan.FromSeconds(100) }.NewClient(new Uri("http://localhost/"));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (LosesTheRequest) throw new HttpRequestException("Failed to fetch");
            // The test host ends a request given up on only once the server has ended it. A browser does not wait.
            HttpResponseMessage response = await base.SendAsync(request, cancellationToken).WaitAsync(cancellationToken);
            return LosesTheAnswer ? throw new HttpRequestException("Failed to fetch") : response;
        }
    }
}
