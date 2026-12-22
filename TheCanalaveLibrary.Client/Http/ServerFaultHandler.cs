using System.Net;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Client;

/// <summary>
/// The 5xx row of the error-translation contract for every request the client services send: a
/// server fault carrying <c>ApiExceptionHandler</c>'s <c>traceId</c> throws
/// <see cref="ServerFaultException"/>, whatever call the service made. <c>CanalaveErrorBoundary</c>
/// and <c>CatchSiteLogging</c> skip that type, so neither logs again at Error what the server logged;
/// a catch site that degrades and continues still logs its own Warning. The translation sits in the
/// <see cref="HttpClient"/> because a plain <c>GetFromJsonAsync</c> never shows its caller the
/// response. The status is checked first because a 4xx envelope carries a <c>traceId</c> too. A 5xx
/// without one, such as a proxy's page, passes through for the caller's own status check.
/// </summary>
public sealed class ServerFaultHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode >= HttpStatusCode.InternalServerError
            && await ClientHttpHelpers.ReadTraceIdAsync(response) is { } traceId)
        {
            response.Dispose();
            throw new ServerFaultException(traceId);
        }
        return response;
    }
}
