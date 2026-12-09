using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Shared write-endpoint exception→status translation (layer5-wasm.md §"The Error-Translation
/// Contract"), and the paged reads' envelope (<see cref="Paged{T}"/>). Every <c>{Feature}Endpoints.cs</c> write handler wraps its body in
/// <see cref="ExecuteAsync"/> (a write whose service returns nothing calls <see cref="NoContentAsync"/>,
/// which delegates to it) instead of hand-rolling its own try/catch — this is the single
/// copy of the mapping, extended past TagEndpoints' original 3-case version to the full set of
/// exception types thrown across the service layer.
/// </summary>
public static class EndpointHelpers
{
    /// <summary>The 429 body's <c>ProblemDetails</c> extension carrying the seconds until a retry.</summary>
    public const string RetryAfterSecondsExtension = "retryAfterSeconds";

    /// <summary>The 429 body's <c>ProblemDetails</c> extension naming the throttled
    /// <see cref="WriteActionKind"/> (its enum name).</summary>
    public const string WriteActionKindExtension = "writeActionKind";

    /// <summary>The validation 400 body's <c>ProblemDetails</c> extension carrying the
    /// <see cref="CanalaveValidationException.Errors"/> list as a string array
    /// (WU-ParityAndRemaining, 2026-10-13).</summary>
    public const string ErrorsExtension = "errors";

    /// <summary>A paged read's <c>(Items, TotalCount)</c> tuple as a 200 <see cref="PagedResult{T}"/> body.</summary>
    public static IResult Paged<T>((T[] Items, int TotalCount) page) =>
        Results.Ok(new PagedResult<T>(page.Items, page.TotalCount));

    /// <summary>The 400 a PUT answers when its route id differs from its body's id.</summary>
    public static IResult RouteBodyMismatch(string routeName, string bodyName) =>
        Results.Problem(detail: $"Route {routeName} does not match body {bodyName}.",
            statusCode: StatusCodes.Status400BadRequest);

    /// <summary>A write whose service call returns nothing: 204 inside <see cref="ExecuteAsync"/>'s translation.</summary>
    public static Task<IResult> NoContentAsync(Func<Task> action) =>
        ExecuteAsync(async () =>
        {
            await action();
            return Results.NoContent();
        });

    public static async Task<IResult> ExecuteAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (Exception ex) when (ex is CanalaveValidationException or ArgumentException or VouchLimitException or ImportException)
        {
            // Every `{Feature}ValidationException` (matched via the shared
            // CanalaveValidationException base) plus
            // ArgumentException/ArgumentOutOfRangeException, VouchLimitException, and
            // ImportException: all are "the request was malformed/rejected, message is user-facing."
            // The validation family also ships its whole error list as an `errors` string array, so
            // the WASM client rebuilds the same bullets the circuit shows: Detail alone carried one
            // joined string, and for StoryValidationException only the fixed "Story validation
            // failed." (WU-ParityAndRemaining). Never Results.ValidationProblem: its `errors` is a
            // field → messages dictionary, the same key in another shape.
            return ex is CanalaveValidationException { Errors.Count: > 0 } validation
                ? Results.Problem(
                    detail: ex.Message,
                    statusCode: StatusCodes.Status400BadRequest,
                    extensions: new Dictionary<string, object?>
                    {
                        [ErrorsExtension] = validation.Errors.ToArray(),
                    })
                : Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden);
        }
        catch (Exception ex) when (ex is MessagingPermissionException or ContentRatingExceededException)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status403Forbidden);
        }
        catch (KeyNotFoundException)
        {
            // Results.Problem, NOT Results.NotFound(): the app's UseStatusCodePagesWithReExecute
            // re-executes a BODY-LESS error on a GET into the HTML /status-code/{code} page, so the
            // API caller gets an HTML page as the error's body. Bodied results are skipped by that
            // middleware. Applies to every API error status.
            return Results.Problem(statusCode: StatusCodes.Status404NotFound);
        }
        catch (WriteRateLimitExceededException ex)
        {
            // security.md §"Write Throttling". RetryAfter surfaces in the body (extensions) rather
            // than a response header — the client-side translation reads it the same way it reads
            // ProblemDetails.Detail, no header-plumbing needed. writeActionKind lets the WASM client
            // rebuild the exception for ANY throttled write from the body alone
            // (ClientHttpHelpers.ThrowIfWriteFailedAsync; WU-ThrottleCoverage).
            return Results.Problem(
                detail: ex.Message,
                statusCode: StatusCodes.Status429TooManyRequests,
                extensions: new Dictionary<string, object?>
                {
                    [RetryAfterSecondsExtension] = Math.Ceiling(ex.RetryAfter.TotalSeconds),
                    [WriteActionKindExtension] = ex.Kind.ToString(),
                });
        }
        catch (InvalidOperationException ex)
        {
            // Auth safety net. Every service method that throws this does so for "...requires an
            // authenticated user" — and every endpoint that calls such a method also carries
            // .RequireAuthorization() as defense-in-depth, so in practice the cookie handler's own
            // 401 (Program.cs OnRedirectToLogin) wins the race and this catch is rarely reached.
            // It exists so a missing .RequireAuthorization() fails as 401, not 500.
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status401Unauthorized);
        }
        // Anything else (e.g. the one domain-invariant NotSupportedException) → unhandled → 500;
        // the client surfaces it via HttpRequestException/EnsureSuccessStatusCode().
    }
}
