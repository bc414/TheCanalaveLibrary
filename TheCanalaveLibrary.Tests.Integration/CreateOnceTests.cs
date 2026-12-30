using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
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

    // As at a deploy: what the first process held in its memory is gone.
    [Fact]
    public async Task ACreateSentAgain_OnceTheServerWasRestarted_IsStoredOnce_AndAnswersAsTheFirst()
    {
        Connection connection = new(Factory.Server.CreateHandler());
        ClientCustomListWriteService lists = new(connection.NewClient());
        int listId = await lists.CreateListAsync("A list", isPublic: false);
        connection.LosesTheAnswer = true;
        await FluentActions.Awaiting(() => lists.CloneListAsync(listId)).Should().ThrowAsync<UnansweredCreateException>();

        using WebApplicationFactory<Program> restarted = Factory.WithWebHostBuilder(_ => { });
        connection.LosesTheAnswer = false;
        connection.Restarted = new(restarted.Server.CreateHandler());
        FakeActiveUserContext author = restarted.Services.GetRequiredService<FakeActiveUserContext>();
        (author.UserId, author.IsAuthenticated) = (_authorId, true);

        int cloneId = await lists.CloneListAsync(listId);
        (await CountAsync($"""SELECT custom_list_id AS "Value" FROM custom_lists WHERE custom_list_id <> {listId}""")).Should().Be(cloneId);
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

    // Renamed since, it was told as made and was not there under that name.
    [Theory]
    [InlineData("tag")]
    [InlineData("folder")]
    public async Task ACreateSentAgain_OnceWhatItMadeWasRenamed_IsStoredAnew_AndOnceSomethingElseWas_IsNot(string kind)
    {
        Connection connection = new(Factory.Server.CreateHandler());
        HttpClient http = connection.NewClient();
        int groupId = await new ClientGroupWriteService(http).CreateGroupAsync(new() { GroupName = "A group", Description = "<p>Words.</p>" });
        SetActiveUser(FakeActiveUserContext.Moderator(_authorId));
        int otherId = await MakeAsync("Other"), firstId = await MakeWithoutAnAnswerAsync("First");

        await RenameAsync(otherId, "Another");
        await FluentActions.Awaiting(() => RenameAsync(firstId, "Another")).Should().ThrowAsync<CanalaveValidationException>();
        (await MakeAsync("First")).Should().Be(firstId, "it is there as it was made");

        int secondId = await MakeWithoutAnAnswerAsync("Second");
        await RenameAsync(secondId, "Third");
        (await MakeAsync("Second")).Should().Be(await IdOfAsync("Second")).And.NotBe(secondId);

        async Task<int> MakeAsync(string name) => kind == "tag"
            ? (await new ClientTagWriteService(http).CreateTagAsync(new() { TagName = name, TagTypeId = TagTypeEnum.Genre })).TagId
            : await new ClientGroupWriteService(http).CreateFolderAsync(new() { GroupId = groupId, Name = name });

        Task RenameAsync(int id, string name) => kind == "tag"
            ? new ClientTagWriteService(http).UpdateTagAsync(new() { TagId = id, TagName = name, TagTypeId = TagTypeEnum.Genre })
            : new ClientGroupWriteService(http).RenameFolderAsync(id, name);

        async Task<int> MakeWithoutAnAnswerAsync(string name)
        {
            connection.LosesTheAnswer = true;
            await FluentActions.Awaiting(() => MakeAsync(name)).Should().ThrowAsync<UnansweredCreateException>();
            connection.LosesTheAnswer = false;
            return await IdOfAsync(name);
        }

        Task<int> IdOfAsync(string name) => kind == "tag"
            ? CountAsync($"""SELECT tag_id AS "Value" FROM tags WHERE tag_name = {name}""")
            : CountAsync($"""SELECT group_folder_id AS "Value" FROM group_folders WHERE name = {name}""");
    }

    [Fact]
    public async Task ACommentSentAgain_OnceItWasLiked_IsStoredOnce_AndOnceItWasEdited_Anew()
    {
        Connection connection = new(Factory.Server.CreateHandler());
        ClientCommentWriteService comments = new(connection.NewClient());
        PostUserProfileCommentDto comment = new(await SeedUserAsync("other"), ParentCommentId: null, "<p>Thanks!</p>");
        connection.LosesTheAnswer = true;
        await FluentActions.Awaiting(() => comments.PostUserProfileCommentAsync(comment)).Should().ThrowAsync<UnansweredCreateException>();
        connection.LosesTheAnswer = false;
        int id = await CountAsync($"""SELECT comment_id::int AS "Value" FROM base_comments""");

        await comments.SetLikeAsync(id, true);
        connection.LosesTheAnswer = true;
        await FluentActions.Awaiting(() => comments.PostUserProfileCommentAsync(comment)).Should().ThrowAsync<UnansweredCreateException>();
        connection.LosesTheAnswer = false;
        (await CountAsync($"""SELECT count(*)::int AS "Value" FROM base_comments""")).Should().Be(1);

        await comments.EditCommentAsync(new() { CommentId = id, CommentText = "<p>Thanks for both!</p>" });
        (await comments.PostUserProfileCommentAsync(comment)).Should().NotBe(id);
    }

    // The panel closed without a word, and the account stood as the second one had left it.
    [Fact]
    public async Task ASuspensionSentAgain_OnceAnotherHasTakenItsPlace_IsCarriedOut()
    {
        Connection connection = new(Factory.Server.CreateHandler());
        ClientModerationWriteService moderation = new(connection.NewClient());
        int targetId = await SeedUserAsync("target");
        SetActiveUser(FakeActiveUserContext.Moderator(_authorId));
        DateTime march = new(2090, 3, 1, 0, 0, 0, DateTimeKind.Utc), april = march.AddMonths(1);
        AccountStatusDto untilMarch = new(AccountStatusEnum.Suspended, march), untilApril = new(AccountStatusEnum.Suspended, april);
        await SuspendAsync(march, shown: new(AccountStatusEnum.Active, null));
        connection.LosesTheAnswer = true;
        await FluentActions.Awaiting(() => SuspendAsync(april, untilMarch)).Should().ThrowAsync<UnansweredCreateException>();
        connection.LosesTheAnswer = false;
        await SuspendAsync(march, untilApril);

        await SuspendAsync(april, untilMarch);

        (await moderation.GetUserModerationHistoryAsync(targetId))!.SuspendedUntilUtc.Should().Be(april);

        Task SuspendAsync(DateTime until, AccountStatusDto shown) =>
            moderation.ApplyAccountActionToUserAsync(targetId, 1, ModeratorActionType.SuspendUser, "Spam", shown, until);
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

    // A key can be put on any POST, so what is kept has its bounds: in time, for each member, and in length.
    [Fact]
    public async Task AnAnswerADayOld_IsNotGivenAgain_AndGoesWithTheSweep()
    {
        HttpClient http = Factory.CreateClient();
        await PostListAsync(http, "Mine");
        await PostListAsync(http, "Another");
        await ExecuteAsync("UPDATE create_answers SET date_answered = now() - interval '25 hours'; DELETE FROM custom_lists;");

        await PostListAsync(http, "Mine");
        using (IServiceScope scope = Factory.Services.CreateScope())
            (await CreateOnceMiddleware.DeleteExpiredAsync(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>())).Should().Be(1);

        (await CountAsync($"""SELECT count(*)::int AS "Value" FROM custom_lists""")).Should().Be(1);
        (await CountAsync($"""SELECT count(*)::int AS "Value" FROM create_answers""")).Should().Be(1, "the new answer took the place of the old one");
    }

    [Fact]
    public async Task OfOneMembersAnswers_TheNewestAreKept()
    {
        int otherId = await SeedUserAsync("other");
        foreach ((int memberId, int answers) in new[] { (_authorId, CreateOnceMiddleware.KeptPerMember + 5), (otherId, 1) })
            await ExecuteAsync($"""
                INSERT INTO create_answers (request_hash, user_id, date_answered, status_code, body)
                SELECT '{memberId} ' || n, {memberId}, now() - n * interval '1 minute', 204, '' FROM generate_series(1, {answers}) n
                """);

        await PostListAsync(Factory.CreateClient(), "Mine");

        (await CountAsync($"""SELECT count(*)::int AS "Value" FROM create_answers WHERE user_id = {_authorId}""")).Should().Be(CreateOnceMiddleware.KeptPerMember);
        (await CountAsync($"""SELECT count(*)::int AS "Value" FROM create_answers WHERE request_hash = {$"{_authorId} {CreateOnceMiddleware.KeptPerMember}"}"""))
            .Should().Be(0, "the oldest went");
        (await CountAsync($"""SELECT count(*)::int AS "Value" FROM create_answers WHERE user_id = {otherId}""")).Should().Be(1);
    }

    [Fact]
    public async Task AnAnswerLongerThanACreates_IsGiven_AndNotKept()
    {
        int conversationId;
        using (IServiceScope scope = Factory.Services.CreateScope())
            conversationId = await scope.ServiceProvider.GetRequiredService<IMessagingWriteService>()
                .StartConversationAsync(new(await SeedUserAsync("other"), "Hello", "<p>Hello</p>"));
        // One byte each in the request, and five in the answer, which the site's own requests have already.
        using StringContent text = new($"\"<p>{new string('&', 500_000)}</p>\"", null, "application/json");

        HttpResponseMessage sent = await SendAsync(Factory.CreateClient(), HttpMethod.Post, $"/api/messaging/conversations/{conversationId}/messages", text);

        (await sent.Content.ReadFromJsonAsync<MessageDto>())!.MessageText.Length.Should().BeGreaterThan(2_500_000);
        (await CountAsync($"""SELECT count(*)::int AS "Value" FROM create_answers""")).Should().Be(0);
    }

    [Fact]
    public async Task ACreateWhoseAnswerCannotBeKept_IsAnsweredAllTheSame()
    {
        HttpClient http = Factory.CreateClient();
        foreach (int memberId in new[] { _authorId, int.MaxValue }) // the second has no account to keep it for
        {
            SetActiveUser(memberId);
            (await SendAsync(http, HttpMethod.Post, "/api/notifications/mark-all-read?newestId=0")).StatusCode.Should().Be(HttpStatusCode.NoContent);
            (await CountAsync($"""SELECT count(*)::int AS "Value" FROM create_answers WHERE user_id = {memberId}""")).Should().Be(memberId == _authorId ? 1 : 0);
        }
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

    private Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string url, HttpContent? content = null)
    {
        HttpRequestMessage request = new(method, url) { Content = content };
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

        /// <summary>The server started anew, which every request goes to from then on.</summary>
        public HttpMessageInvoker? Restarted { get; set; }

        public HttpClient NewClient(TimeSpan? limit = null) =>
            new ServerFaultHandler(this) { Limit = limit ?? TimeSpan.FromSeconds(100) }.NewClient(new Uri("http://localhost/"));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (LosesTheRequest) throw new HttpRequestException("Failed to fetch");
            // The test host ends a request given up on only once the server has ended it. A browser does not wait.
            HttpResponseMessage response = await (Restarted?.SendAsync(request, cancellationToken) ?? base.SendAsync(request, cancellationToken))
                .WaitAsync(cancellationToken);
            return LosesTheAnswer ? throw new HttpRequestException("Failed to fetch") : response;
        }
    }
}
