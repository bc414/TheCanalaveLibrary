using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Integration tests for the read-endpoint half of WU-ErrorHandling2 (2026-07-30) — endpoints
/// that were unwrapped before this WU (a typed service exception fell through to an unhandled
/// 500) now wrap in <see cref="EndpointHelpers.ExecuteAsync"/> and answer with a bodied,
/// status-correct <c>ProblemDetails</c>. Pins the boundary the same way <see cref="TagEndpointsTests"/>
/// does for the original write-side contract. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class ApiErrorEnvelopeTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    // ── TreeSearchEndpoints — Validate(request)'s ArgumentException ─────────────

    [Fact]
    public async Task TreeSearchSearch_NeitherRootSet_Returns400WithDetailMessage()
    {
        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/tree-search/search", new TreeSearchListingRequest(new TreeSearchRequest
        {
            RootStoryId = null,
            RootUserId = null,
            EdgeTypes = [TreeSearchEdgeType.Favorite],
            MaxDegrees = 2,
            ResultCap = 50,
        }, new StoryFilterDto()));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        string body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("Exactly one of");
    }

    [Fact]
    public async Task TreeSearchSearch_NoEdgeTypes_Returns400()
    {
        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/tree-search/search", new TreeSearchListingRequest(new TreeSearchRequest
        {
            RootStoryId = 1,
            EdgeTypes = [],
            MaxDegrees = 2,
            ResultCap = 50,
        }, new StoryFilterDto()));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ── StoryEndpoints — ResolveExpansionAsync's ValidateShipShape StoryValidationException ──
    // Found live by this WU's audit: WU-TagFanon upgraded the exception type to a user-facing
    // one but never wrapped these read handlers, so malformed ship input still 500'd.

    [Fact]
    public async Task StoryQuery_TooManyShipMembers_Returns400NotUnhandled500()
    {
        HttpClient client = Factory.CreateClient();
        StoryFilterDto filter = new()
        {
            IncludedShips = [new ShipFilterDto { MemberTagIds = [1, 2, 3, 4] }], // MaxMembers = 3
        };

        HttpResponseMessage response = await client.PostAsJsonAsync("/api/stories/query", new StoryQueryRequest(filter, null));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        // EndpointHelpers.ExecuteAsync's 400 arm reads ex.Message, not ex.Errors —
        // StoryValidationException.Message is always the fixed base text (the per-item ship-filter
        // detail lives in .Errors, which ExceptionPresenter reads client-side, not Detail over the
        // wire; pre-existing shape, unrelated to this WU). The regression this pins is the status
        // code: 400, not an unhandled 500.
        string body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("Story validation failed");
    }

    [Fact]
    public async Task StoryRandomBatch_DuplicateShipMember_Returns400()
    {
        HttpClient client = Factory.CreateClient();
        StoryFilterDto filter = new()
        {
            ExcludedShips = [new ShipFilterDto { MemberTagIds = [1, 1] }],
        };

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/stories/random-batch?batchSize=10", filter);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        string body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("Story validation failed");
    }

    // ── MessagingEndpoints — the membership-guard KeyNotFoundException + auth safety net ──

    [Fact]
    public async Task MessagingConversationThread_UnknownConversation_Returns404()
    {
        int userId = await SeedUserAsync("MsgReader");
        SetActiveUser(userId);

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response =
            await client.GetAsync("/api/messaging/conversations/999999?page=1&pageSize=20");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task MessagingConversations_Authenticated_Returns200()
    {
        // Regression net for the wrap itself: an authenticated, non-exceptional call must still
        // succeed once GetConversationsAsync is wrapped in ExecuteAsync.
        int userId = await SeedUserAsync("MsgLister");
        SetActiveUser(userId);

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync("/api/messaging/conversations");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ── The validation 400's error list (WU-ParityAndRemaining, 2026-10-13) ─────────
    // The server joined a validation exception's error list into Detail only, so
    // WASM rebuilt a one-line list. For stories Detail is the fixed "Story validation failed.", so the
    // user saw that sentence instead of the real errors.

    [Fact]
    public async Task StoryCreate_EmptyFields_Returns400_WhoseErrorsExtensionListsEveryMessage()
    {
        int userId = await SeedUserAsync("EnvelopeAuthor");
        SetActiveUser(userId);

        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/stories", new CreateStoryDTO
        {
            Title = "", ShortDescription = "", LongDescription = "",
            Rating = Rating.E, PostApprovalStatus = StoryStatusEnum.InProgress,
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("detail").GetString().Should().Be("Story validation failed.");
        body.RootElement.GetProperty("errors").EnumerateArray().Select(e => e.GetString())
            .Should().Contain(["Title is required", "Short description is required", "Long description is required"]);
    }

    [Fact]
    public async Task StoryCreate_TheWasmClientRebuildsTheSameErrorList_TheCircuitShows()
    {
        // The whole hop: the real endpoint answers, the real client service translates. The list the
        // client's exception carries must be the one the service threw.
        int userId = await SeedUserAsync("EnvelopeClient");
        SetActiveUser(userId);
        CreateStoryDTO invalid = new()
        {
            Title = "", ShortDescription = "", LongDescription = "",
            Rating = Rating.E, PostApprovalStatus = StoryStatusEnum.InProgress,
        };
        List<string> expected = invalid.CanSave();

        ClientStoryWriteService client = new(Factory.CreateClient());
        Func<Task> act = () => client.CreateStoryAsync(invalid);

        (await act.Should().ThrowAsync<StoryValidationException>())
            .Which.Errors.Should().Equal(expected);
    }

    [Fact]
    public async Task ANonValidation400_CarriesNoErrorsExtension()
    {
        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/tree-search/search", new TreeSearchListingRequest(new TreeSearchRequest
        {
            RootStoryId = null, RootUserId = null, EdgeTypes = [TreeSearchEdgeType.Favorite],
            MaxDegrees = 2, ResultCap = 50,
        }, new StoryFilterDto()));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.TryGetProperty("errors", out _).Should().BeFalse("an ArgumentException 400 stays detail-only");
    }

    // ── A malformed request or an unknown lookup id: 400, never 500 ─────────
    // The binder's refusal throws on this Development host and ApiExceptionHandler answered it 500;
    // an unknown lookup id reached the database as a raw FK 500.

    [Fact]
    public async Task APagedRead_MissingItsPageParameter_Returns400NamingIt()
    {
        HttpResponseMessage response = await Factory.CreateClient().GetAsync("/api/blog-posts/by-author/4?pageSize=2");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("status").GetInt32().Should().Be(400);
        body.RootElement.GetProperty("detail").GetString().Should().Contain("int page");
    }

    // The binder throws by default only in Development, so this host runs as Production.
    [Fact]
    public async Task OutsideDevelopment_APagedRead_MissingItsPageParameter_Returns400Envelope_NotHtml()
    {
        using var production = Factory.WithWebHostBuilder(builder =>
            builder.UseEnvironment(Microsoft.Extensions.Hosting.Environments.Production));

        HttpResponseMessage response = await production.CreateClient().GetAsync("/api/blog-posts/by-author/4?pageSize=2");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("detail").GetString().Should().Contain("int page");
    }

    [Fact]
    public async Task AnEnvelopesTraceId_IsTheBareTraceId_NotTheTraceparent()
    {
        // Program.cs' AddProblemDetails registration is what replaces the default writer's traceparent.
        HttpResponseMessage response = await Factory.CreateClient().GetAsync("/api/blog-posts/by-author/4?pageSize=2");

        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("traceId").GetString().Should().MatchRegex("^[0-9a-f]{32}$");
    }

    [Fact]
    public async Task AWrite_WhoseBodyIsNotJson_Returns400()
    {
        SetActiveUser(await SeedUserAsync("BadBody"));

        HttpResponseMessage response = await Factory.CreateClient().PostAsync("/api/moderation/reports",
            new StringContent("{not json", System.Text.Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AStoryWrite_WhoseTagHasNoTypeDiscriminator_Returns400()
    {
        SetActiveUser(await SeedUserAsync("NoDiscriminator"));

        HttpResponseMessage response = await Factory.CreateClient().PostAsync("/api/stories",
            new StringContent("""{"storyTags":[{"tagId":1,"priority":0}]}""", System.Text.Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // System.Text.Json let the null through to the service, which dereferenced it: a 500.
    [Theory]
    [InlineData("""null""")]
    [InlineData("""[{"externalPlatformId":1,"url":null}]""")]
    [InlineData("""[null]""")]
    public async Task AStoryWrite_HoldingANullItsDtoDeclaresNonNullable_Returns400(string externalLinks)
    {
        SetActiveUser(await SeedUserAsync("NullMember"));

        HttpResponseMessage response = await Factory.CreateClient().PostAsync("/api/stories",
            new StringContent($$"""{"title":"T","externalLinks":{{externalLinks}}}""", System.Text.Encoding.UTF8, "application/json"));

        // The binder's refusal, which is detail-only, not the service's validation errors list.
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.TryGetProperty("errors", out _).Should().BeFalse("the binder refuses the body before any service runs");
    }

    // System.Text.Json filled the absent record parameter with null, which the service dereferenced: a 500.
    [Theory]
    [InlineData("/api/saved-tag-selections", """{}""")]
    [InlineData("/api/saved-tag-selections", """{"nickname":"N"}""")]
    [InlineData("/api/fanon/links", """{"baseTagId":1,"targetTagId":2}""")]
    [InlineData("/api/stories/query", """{}""")]
    [InlineData("/api/content-import/resplit", """{}""")]
    public async Task ABody_LeavingOutAMemberItsDtoDeclaresNonNullable_Returns400(string url, string json)
    {
        SetActiveUser(FakeActiveUserContext.Moderator(await SeedUserAsync("AbsentMember")));

        HttpResponseMessage response = await Factory.CreateClient().PostAsync(url,
            new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ABody_LeavingOutANullableOrValueTypedMember_StillBinds()
    {
        SetActiveUser(await SeedUserAsync("AbsentOptional"));

        HttpResponseMessage response = await Factory.CreateClient().PostAsync("/api/saved-tag-selections",
            new StringContent("""{"nickname":"N","includedTagIds":[],"excludedTagIds":[]}""", System.Text.Encoding.UTF8, "application/json"));

        // The service's own refusal, so the body bound without its description and isPublic.
        (await response.Content.ReadAsStringAsync()).Should().Contain("must include or exclude at least one tag");
    }

    [Fact]
    public async Task AReport_WithAnUnknownReasonId_Returns400NamingTheReason()
    {
        int targetId = await SeedUserAsync("Reported");
        SetActiveUser(await SeedUserAsync("Reporter"));

        HttpResponseMessage response = await Factory.CreateClient().PostAsJsonAsync("/api/moderation/reports",
            new SubmitReportRequest(ReportedEntityType.User, targetId, 0, null));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Choose a reason for this report.");
    }

    [Fact]
    public async Task TheAppearanceWrite_WithAnUnknownThemeId_Returns400NamingTheTheme()
    {
        SetActiveUser(await SeedUserAsync("Themer"));

        HttpResponseMessage response = await Factory.CreateClient().PutAsync(
            "/api/user-settings/appearance?themeId=999999&prefersAnimated=false", null);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Theme 999999 doesn't exist.");
    }

    // A settings write naming a value outside its domain answered 204 having saved nothing.
    [Theory]
    [InlineData("/api/notifications/settings/999?emailEnabled=true&collapsed=false", "Notification type 999 doesn't exist.")]
    [InlineData("/api/discovery-defaults/my-matrix/Nope/Ignored?isEnabled=false", "Search mode Nope has no discovery filter settings.")]
    [InlineData("/api/discovery-defaults/my-matrix/SearchPage/Nope?isEnabled=true", "Discovery filter Nope has no setting.")]
    public async Task ASettingsWrite_NamingAnUnknownValue_Returns400NamingIt(string url, string error)
    {
        SetActiveUser(await SeedUserAsync("UnknownSetting"));

        HttpResponseMessage response = await Factory.CreateClient().PutAsync(url, null);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain(error);
    }

    [Fact]
    public async Task AnAccountVerification_OnAnUnknownPlatform_Returns400NamingThePlatform()
    {
        SetActiveUser(await SeedUserAsync("Verifier"));

        HttpResponseMessage response = await Factory.CreateClient().PostAsJsonAsync("/api/external-verification/accounts",
            new AddExternalAccountRequest(999, "https://example.com/me", "me", null));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Platform 999 doesn't exist.");
    }

    [Fact]
    public async Task ATagWrite_WithAnUnknownTagType_Returns400NamingTheType()
    {
        SetActiveUser(FakeActiveUserContext.Moderator(await SeedUserAsync("TagMod")));

        HttpResponseMessage response = await Factory.CreateClient().PostAsJsonAsync("/api/tags",
            new CreateTagDto { TagName = "Unknown type", TagTypeId = (TagTypeEnum)99 });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Tag type 99 doesn't exist.");
    }

    // ── A refusal no endpoint wrote, routing's or authorization's ─────────
    // It answered with no body, which on a GET became the HTML status-code page.

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task ARefusalNoEndpointWrote_AnswersItsStatusInTheEnvelope(string environment)
    {
        using var host = Factory.WithWebHostBuilder(builder => builder.UseEnvironment(environment));
        FakeActiveUserContext viewer = host.Services.GetRequiredService<FakeActiveUserContext>();
        HttpClient client = host.CreateClient();
        // A browser's own request for the address: the envelope does not depend on asking for JSON.
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html");

        await ShouldAnswerAsync(HttpMethod.Get, "/api/nope-does-not-exist", HttpStatusCode.NotFound);
        await ShouldAnswerAsync(HttpMethod.Get, "/api/blog-posts/abc", HttpStatusCode.NotFound);
        await ShouldAnswerAsync(HttpMethod.Post, "/api/stories/query", HttpStatusCode.UnsupportedMediaType);
        await ShouldAnswerAsync(HttpMethod.Delete, "/api/stories/query", HttpStatusCode.MethodNotAllowed);
        await ShouldAnswerAsync(HttpMethod.Get, "/api/badges", HttpStatusCode.Unauthorized);
        await ShouldAnswerAsync(HttpMethod.Post, "/api/polls/1/close", HttpStatusCode.Unauthorized);

        (viewer.UserId, viewer.IsAuthenticated) = (1, true);
        await ShouldAnswerAsync(HttpMethod.Get, "/api/moderation/submissions", HttpStatusCode.Forbidden);

        async Task ShouldAnswerAsync(HttpMethod method, string url, HttpStatusCode status)
        {
            using HttpRequestMessage request = new(method, url);
            if (method == HttpMethod.Post) request.Content = new StringContent("x"); // text/plain
            using HttpResponseMessage response = await client.SendAsync(request);

            response.StatusCode.Should().Be(status, $"{method} {url}");
            response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json", $"{method} {url}");
            using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            body.RootElement.GetProperty("status").GetInt32().Should().Be((int)status);
        }
    }

    // ── The envelope's other side: outside /api a browser gets a server fault as a page ─────────

    // The registered ProblemDetails service answered it, since a browser's Accept ends in */*.
    [Fact]
    public async Task InDevelopment_AnUnhandledExceptionOutsideApi_AnswersTheDeveloperExceptionPage()
    {
        using var host = Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddSingleton<IPublicUrlProvider>(_ => throw new InvalidOperationException("no url provider"))));
        HttpClient client = host.CreateClient();
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");

        HttpResponseMessage response = await client.GetAsync("/robots.txt");

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Content.Headers.ContentType?.MediaType.Should().Be("text/html");
        (await response.Content.ReadAsStringAsync()).Should().Contain("no url provider");
    }

    // ── GET /api/client-config (WU-ParityAndRemaining) ─────────

    [Fact]
    public async Task ClientConfig_IsAnonymous_AndCarriesTheServersSpriteRoot()
    {
        HttpClient client = Factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync("/api/client-config");

        response.StatusCode.Should().Be(HttpStatusCode.OK, "the WASM host fetches it before any sign-in state matters");
        ClientConfigDto? config = await response.Content.ReadFromJsonAsync<ClientConfigDto>();
        config.Should().Be(new ClientConfigDto("/sprites/themes"), "the shared host leaves Sprites:BaseUrl unset");
    }

    [Fact]
    public async Task ClientConfig_TheWasmLoaderAdoptsWhatTheServerServes()
    {
        ClientRuntimeConfig runtime = new();

        await runtime.LoadAsync(Factory.CreateClient(), NullLogger.Instance);

        runtime.SpriteBaseUrl.Should().Be(
            Factory.Services.GetRequiredService<ClientConfigDto>().SpriteBaseUrl,
            "the client half reads the server's one registered value, never a second copy");
    }
}
