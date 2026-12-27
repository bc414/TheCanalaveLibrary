using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// Unit tests for <see cref="ApiExceptionHandler"/> (WU-ErrorHandling2, 2026-07-30) — constructed
/// directly over a minimal <see cref="IProblemDetailsService"/>, no host. The behavior worth
/// pinning: outside <c>/api/*</c> the handler answers only a bad request, with its bare status
/// (everything else falls through to the error page Program.cs gives <c>UseExceptionHandler</c>), and
/// the JSON body it writes carries a
/// <c>traceId</c> extension the client reconstructs into <c>ServerFaultException</c>. Tier: Unit.
/// </summary>
public class ApiExceptionHandlerTests
{
    [Fact]
    public async Task TryHandleAsync_ApiPath_Returns500WithTraceIdEnvelope()
    {
        ApiExceptionHandler handler = NewHandler();
        DefaultHttpContext httpContext = NewHttpContext("/api/stories/query");
        using MemoryStream body = new();
        httpContext.Response.Body = body;

        bool handled = await handler.TryHandleAsync(
            httpContext, new InvalidOperationException("boom"), CancellationToken.None);

        handled.Should().BeTrue();
        httpContext.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);

        body.Position = 0;
        using JsonDocument doc = await JsonDocument.ParseAsync(body);
        doc.RootElement.GetProperty("status").GetInt32().Should().Be(500);
        doc.RootElement.TryGetProperty("traceId", out JsonElement traceId).Should().BeTrue();
        traceId.GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task TryHandleAsync_TheEnvelopesTraceId_IsTheBareTraceIdTheLogLineCarries()
    {
        // The default writer sets traceId to the full traceparent (00-<trace>-<span>-01); the Error ID
        // a WASM user reads must be the string the server log holds.
        using Activity activity = new Activity("request").Start();
        FakeLogger<ApiExceptionHandler> log = new();
        DefaultHttpContext httpContext = NewHttpContext("/api/notifications/2/mark-read");
        using MemoryStream body = new();
        httpContext.Response.Body = body;

        await NewHandler(log).TryHandleAsync(httpContext, new InvalidOperationException("boom"), CancellationToken.None);

        body.Position = 0;
        using JsonDocument doc = await JsonDocument.ParseAsync(body);
        string bare = activity.TraceId.ToString();
        doc.RootElement.GetProperty("traceId").GetString().Should().Be(bare);
        log.LatestRecord.Message.Should().Contain($"({bare})");
    }

    [Theory]
    [InlineData(StatusCodes.Status400BadRequest)]
    [InlineData(StatusCodes.Status415UnsupportedMediaType)]
    public async Task TryHandleAsync_TheBindersRefusal_KeepsItsOwnStatus_NotA500(int status)
    {
        FakeLogger<ApiExceptionHandler> log = new();
        ApiExceptionHandler handler = NewHandler(log);
        DefaultHttpContext httpContext = NewHttpContext("/api/blog-posts/by-author/4");
        using MemoryStream body = new();
        httpContext.Response.Body = body;

        bool handled = await handler.TryHandleAsync(
            httpContext, new BadHttpRequestException("Required parameter \"int page\" was not provided.", status),
            CancellationToken.None);

        handled.Should().BeTrue();
        httpContext.Response.StatusCode.Should().Be(status);
        body.Position = 0;
        using JsonDocument doc = await JsonDocument.ParseAsync(body);
        doc.RootElement.GetProperty("status").GetInt32().Should().Be(status);
        doc.RootElement.GetProperty("detail").GetString().Should().Contain("int page");
        log.Collector.Count.Should().Be(0, "the client's fault writes no Error line an alert would watch");
    }

    [Fact]
    public async Task TryHandleAsync_ACallUnderWayAtTheLogOut_IsAnswered401_AndIsNoFault()
    {
        FakeLogger<ApiExceptionHandler> log = new();
        DefaultHttpContext httpContext = NewHttpContext("/api/stories/by-ids");
        using MemoryStream body = new();
        httpContext.Response.Body = body;

        // Through the endpoints' own translation too, which leaves it to the handler.
        Exception passedOn = (await FluentActions.Awaiting(() => EndpointHelpers.ExecuteAsync(() => throw new SessionExpiredException()))
            .Should().ThrowAsync<SessionExpiredException>()).Which;
        bool handled = await NewHandler(log).TryHandleAsync(httpContext, passedOn, CancellationToken.None);

        handled.Should().BeTrue();
        httpContext.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        body.Length.Should().BePositive();
        log.Collector.Count.Should().Be(0);
    }

    [Fact]
    public async Task TryHandleAsync_NonApiPath_ReturnsFalse_AndLeavesResponseUntouched()
    {
        ApiExceptionHandler handler = NewHandler();
        DefaultHttpContext httpContext = NewHttpContext("/status-code/500");
        using MemoryStream body = new();
        httpContext.Response.Body = body;

        bool handled = await handler.TryHandleAsync(
            httpContext, new InvalidOperationException("boom"), CancellationToken.None);

        // Falls through to the error page Program.cs gives UseExceptionHandler — this handler
        // must not have written a response, or that fallback would double-write.
        handled.Should().BeFalse();
        httpContext.Response.StatusCode.Should().Be(StatusCodes.Status200OK); // untouched default
        body.Length.Should().Be(0);
    }

    [Fact]
    public async Task TryHandleAsync_TheBindersRefusal_OnANonApiPath_AnswersItsBareStatus_NotThe500Page()
    {
        DefaultHttpContext httpContext = NewHttpContext("/Account/Logout");
        using MemoryStream body = new();
        httpContext.Response.Body = body;

        bool handled = await NewHandler().TryHandleAsync(
            httpContext, new BadHttpRequestException("Required parameter \"string returnUrl\" was not provided."),
            CancellationToken.None);

        handled.Should().BeTrue();
        httpContext.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        body.Length.Should().Be(0);
    }

    [Fact]
    public async Task TryHandleAsync_ReExecutedToTheErrorPage_JudgesTheRequestsOwnPath()
    {
        // Outside Development UseExceptionHandler("/Error") rewrites Request.Path before the handlers run.
        DefaultHttpContext httpContext = NewHttpContext("/Error");
        httpContext.Features.Set<IExceptionHandlerPathFeature>(new ExceptionHandlerFeature
        {
            Error = new InvalidOperationException("boom"), Path = "/api/stories/query",
        });
        using MemoryStream body = new();
        httpContext.Response.Body = body;

        bool handled = await NewHandler().TryHandleAsync(
            httpContext, new InvalidOperationException("boom"), CancellationToken.None);

        handled.Should().BeTrue();
        httpContext.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        body.Length.Should().BePositive();
    }

    private static ApiExceptionHandler NewHandler(ILogger<ApiExceptionHandler>? logger = null)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddProblemDetails(ApiExceptionHandler.ConfigureProblemDetails);
        ServiceProvider provider = services.BuildServiceProvider();
        return new ApiExceptionHandler(
            provider.GetRequiredService<IProblemDetailsService>(),
            logger ?? NullLogger<ApiExceptionHandler>.Instance);
    }

    private static DefaultHttpContext NewHttpContext(string path)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddProblemDetails();
        ServiceProvider provider = services.BuildServiceProvider();

        DefaultHttpContext httpContext = new() { RequestServices = provider };
        httpContext.Request.Path = path;
        return httpContext;
    }
}
