using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Backstop for exceptions that escape every endpoint's own translation
/// (<see cref="EndpointHelpers.ExecuteAsync"/>) on the JSON API surface —
/// error-handling.md §"The API error envelope", layer5-wasm.md §"The Error-Translation
/// Contract" (WU-ErrorHandling2, 2026-07-30). Outside <c>/api</c> it answers only a
/// <see cref="BadHttpRequestException"/>, with its bare status, and returns <see langword="false"/>
/// for anything else so the pipeline falls through to the HTML error page Program.cs gives
/// <c>UseExceptionHandler</c> (the developer exception page in Development, <c>Error.razor</c>
/// elsewhere) — an API JSON contract must never answer with an HTML document, and vice versa.
/// </summary>
public sealed class ApiExceptionHandler(
    IProblemDetailsService problemDetailsService, ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        // The request's own path: outside Development UseExceptionHandler("/Error") has already set
        // Request.Path to "/Error" when it calls this handler.
        PathString path = OriginalPathOf(httpContext);
        bool isApi = path.StartsWithSegments("/api");

        // The client's fault, so the exception's own status and no Error line: the binder's refusal
        // of a body it cannot read or a query value it cannot bind (thrown in every environment, as
        // Program.cs sets RouteHandlerOptions.ThrowOnBadRequest), or Kestrel's, such as a 413 for a
        // body past its limit read outside the binder. A call that was under way as its session was logged out in
        // another tab is no fault either: whichever endpoint it came to, it is answered like one after the log-out.
        int? refusal = exception switch
        {
            BadHttpRequestException badRequest => badRequest.StatusCode,
            SessionExpiredException when isApi => StatusCodes.Status401Unauthorized,
            _ => null,
        };
        if (refusal is int status)
        {
            httpContext.Response.StatusCode = status;
            // Outside /api the bare status, with no body: a client's fault is never the HTML /Error
            // page's 500.
            if (!isApi)
                return true;

            return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = httpContext,
                Exception = exception,
                ProblemDetails = new ProblemDetails { Status = status, Detail = exception.Message },
            });
        }

        if (!isApi)
            return false;

        // Same "outermost catcher owns the log" rule as EndpointHelpers/CanalaveErrorBoundary
        // (logging.md §"Unhandled exceptions") — nothing upstream of here has logged this yet.
        logger.LogError(exception, "Unhandled exception on {Path} ({TraceId})",
            path, TraceIdOf(httpContext));

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;

        // The envelope's traceId extension is ConfigureProblemDetails' (registered in Program.cs);
        // the client reconstructs ServerFaultException(traceId) from it in ServerFaultHandler.
        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "An unexpected error occurred.",
            },
        });
    }

    private static PathString OriginalPathOf(HttpContext httpContext) =>
        httpContext.Features.Get<IExceptionHandlerPathFeature>()?.Path is { } original
            ? new PathString(original)
            : httpContext.Request.Path;

    /// <summary>The id the 500 arm logs: the bare W3C trace id, as the circuit's Error ID shows it.</summary>
    private static string TraceIdOf(HttpContext httpContext) =>
        Activity.Current?.TraceId.ToString() ?? httpContext.TraceIdentifier;

    /// <summary>
    /// Every envelope's <c>traceId</c> is <see cref="TraceIdOf"/>: the default writer sets it to the
    /// full traceparent (<c>Activity.Id</c>) over any value the caller gave, so only this customization,
    /// which runs after it, makes the Error ID a WASM user sees the string the server log holds.
    /// </summary>
    public static void ConfigureProblemDetails(ProblemDetailsOptions options) =>
        options.CustomizeProblemDetails = context =>
            context.ProblemDetails.Extensions["traceId"] = TraceIdOf(context.HttpContext);
}
