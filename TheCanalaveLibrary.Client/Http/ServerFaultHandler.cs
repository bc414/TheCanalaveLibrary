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
/// </summary>
public sealed class ServerFaultHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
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
}
