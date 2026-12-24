using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Which request each endpoint takes. The test host's server enforces no Kestrel limit, so these pin
/// the configuration Kestrel enforces, so an endpoint that loses its declared limit (an upload refused
/// at the default) or gains one fails here first, and drive the refusal that names the limit, which
/// runs in the pipeline. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class RequestBodyLimitsTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Fact]
    public void Kestrel_RefusesABodyPastTheDefault() =>
        Factory.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value.Limits.MaxRequestBodySize
            .Should().Be(RequestBodyLimits.Default);

    // The ceiling of an id list a read takes in its query string; a whole id set the server built rides a body.
    [Fact]
    public void Kestrel_BoundsAnIdListInTheUrl_AtItsDefaultRequestLine() =>
        Factory.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value.Limits.MaxRequestLineSize
            .Should().Be(8 * 1024);

    // A page's persisted state rides the circuit's first message; at SignalR's 32 KB default a page of
    // listings closed the circuit as it started. ComponentHub is internal, so its options are found by name.
    [Fact]
    public void TheCircuit_TakesWhatOneBodyMayCarry()
    {
        Type hub = Type.GetType("Microsoft.AspNetCore.Components.Server.ComponentHub, Microsoft.AspNetCore.Components.Server", throwOnError: true)!;
        Type options = typeof(IOptions<>).MakeGenericType(typeof(HubOptions<>).MakeGenericType(hub));
        object value = options.GetProperty("Value")!.GetValue(Factory.Services.GetRequiredService(options))!;

        ((HubOptions)value).MaximumReceiveMessageSize.Should().Be(RequestBodyLimits.Default);
    }

    [Fact]
    public async Task ABodyPastItsEndpointsCeiling_Answers413_NamingTheLimit()
    {
        using HttpClient client = Factory.CreateClient();
        using ByteArrayContent body = new(new byte[RequestBodyLimits.Default + 1]);
        body.Headers.ContentType = new("application/json");

        HttpResponseMessage response = await client.PostAsync("/api/stories/query", body);

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        (await response.Content.ReadAsStringAsync()).Should().Contain("at most 1 MB");
    }

    [Fact]
    public async Task ABodyPastTheDefault_PassesAnEndpointThatDeclaresMore()
    {
        using HttpClient client = Factory.CreateClient();
        using ByteArrayContent body = new(new byte[RequestBodyLimits.Default + 1]);
        body.Headers.ContentType = new("application/json");

        HttpResponseMessage response = await client.PostAsync("/api/chapters/", body);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public void OnlyTheUploadsAndChapterTextDeclareALargerBody()
    {
        const long image = ImageUploadRules.MaxBytes + RequestBodyLimits.MultipartOverhead;
        const long importFile = ImportLimits.MaxFileBytes + RequestBodyLimits.MultipartOverhead;

        Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IRequestSizeLimitMetadata>() is not null)
            .ToDictionary(
                e => $"{e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Single()} {e.RoutePattern.RawText}",
                e => e.Metadata.GetMetadata<IRequestSizeLimitMetadata>()!.MaxRequestBodySize)
            .Should().BeEquivalentTo(new Dictionary<string, long?>
            {
                ["POST /api/stories/{storyId:int}/cover"] = image,
                ["POST /api/user-settings/profile-picture"] = image,
                ["POST /api/content-import/single"] = importFile,
                ["POST /api/content-import/document"] = importFile,
                ["POST /api/content-import/epub"] = importFile,
                ["POST /api/content-import/resplit"] = RequestBodyLimits.ChapterText,
                ["POST /api/chapters/"] = RequestBodyLimits.ChapterText,
                ["POST /api/chapters/import"] = ImportLimits.MaxCommitBytes,
                ["POST /api/chapters/{chapterId:int}/versions"] = RequestBodyLimits.ChapterText,
                ["PUT /api/chapters/content/{chapterContentId:long}"] = RequestBodyLimits.ChapterText,
            });
    }
}
