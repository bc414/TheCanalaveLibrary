using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Backstop for exceptions that escape every endpoint's own translation
/// (<see cref="EndpointHelpers.ExecuteAsync"/>), scoped to the JSON API surface only —
/// error-handling.md §"The API error envelope", layer5-wasm.md §"The Error-Translation
/// Contract" (WU-ErrorHandling2, 2026-07-30). Requests outside <c>/api</c> return
/// <see langword="false"/> so the pipeline falls through to the existing HTML
/// <c>UseExceptionHandler("/Error")</c> path (<c>Error.razor</c>) untouched — an API JSON
/// contract must never answer with an HTML document, and vice versa.
/// </summary>
public sealed class ApiExceptionHandler(
    IProblemDetailsService problemDetailsService, ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (!httpContext.Request.Path.StartsWithSegments("/api"))
            return false;

        // The client's fault, so the exception's own status and no Error line: the binder's refusal
        // of a body it cannot read or a query value it cannot bind (thrown where
        // RouteHandlerOptions.ThrowOnBadRequest is on, the Development default; elsewhere the binder
        // answers the same status without throwing), or Kestrel's, such as a 413 for a body past its
        // limit read outside the binder.
        if (exception is BadHttpRequestException badRequest)
        {
            httpContext.Response.StatusCode = badRequest.StatusCode;
            return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = httpContext,
                Exception = exception,
                ProblemDetails = new ProblemDetails { Status = badRequest.StatusCode, Detail = badRequest.Message },
            });
        }

        // Same "outermost catcher owns the log" rule as EndpointHelpers/CanalaveErrorBoundary
        // (logging.md §"Unhandled exceptions") — nothing upstream of here has logged this yet.
        logger.LogError(exception, "Unhandled exception on {Path} ({TraceId})",
            httpContext.Request.Path, TraceIdOf(httpContext));

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;

        // The envelope's traceId extension is ConfigureProblemDetails' (registered in Program.cs);
        // the client reconstructs ServerFaultException(traceId) from it, ClientHttpHelpers' default arm.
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
