using System.Net;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Client;

/// <summary>
/// The 401 and 5xx rows of the error-translation contract for every request the client services send,
/// whatever call the service made. A 401 throws <see cref="SessionExpiredException"/>, so no gated read
/// needs a translation of its own to show an expired session as one. A server fault carrying
/// <c>ApiExceptionHandler</c>'s <c>traceId</c> throws <see cref="ServerFaultException"/>.
/// <c>CanalaveErrorBoundary</c> and <c>CatchSiteLogging</c> skip that type, so neither logs again at Error
/// what the server logged; a catch site that degrades and continues still logs its own Warning. The
/// translation sits in the <see cref="HttpClient"/> because a plain <c>GetFromJsonAsync</c> never shows its
/// caller the response. The 5xx status is checked first because a 4xx envelope carries a <c>traceId</c>
/// too. A 5xx without one, such as a proxy's page, passes through for the caller's own status check.
///
/// It also keeps the client's time limit, so the <see cref="HttpClient"/> over it has none
/// (<see cref="NewClient"/>): that one's answers as a cancellation, which Blazor drops, so a page whose
/// load timed out showed no error and stayed as it was. Here a request that takes too long throws
/// <see cref="TimeoutException"/>, a failure like any other.
/// </summary>
public sealed class ServerFaultHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    /// <summary>How long a request may take, its answer's body included: <see cref="HttpClient"/>'s own default.</summary>
    public TimeSpan Limit { get; init; } = TimeSpan.FromSeconds(100);

    /// <summary>The client over this handler, as the WASM host registers it.</summary>
    public HttpClient NewClient(Uri baseAddress) =>
        new(this) { BaseAddress = baseAddress, Timeout = Timeout.InfiniteTimeSpan };

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response = await SendWithinLimitAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            response.Dispose();
            throw new SessionExpiredException();
        }
        if (response.StatusCode >= HttpStatusCode.InternalServerError
            && await ClientHttpHelpers.ReadTraceIdAsync(response) is { } traceId)
        {
            response.Dispose();
            throw new ServerFaultException(traceId);
        }
        return response;
    }

    private async Task<HttpResponseMessage> SendWithinLimitAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Limit);
        try
        {
            HttpResponseMessage response = await base.SendAsync(request, limit.Token);
            // The caller reads the body only after this handler has returned, past the limit's reach.
            await response.Content.LoadIntoBufferAsync(limit.Token);
            return response;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The server did not answer within {Limit.TotalSeconds} seconds.", ex);
        }
    }
}
