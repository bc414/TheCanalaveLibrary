using System.Net;
using System.Text;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>The host-free HttpClient a <c>Client{Feature}Service</c> test builds its service over.</summary>
internal static class HttpTestSupport
{
    public static HttpClient NewClient(HttpMessageHandler handler) =>
        new(handler) { BaseAddress = new Uri("http://localhost/") };
}

/// <summary>Returns one canned JSON response and records the last request for URL/verb/body assertions.</summary>
internal sealed class CannedHandler(HttpStatusCode status, string jsonBody) : HttpMessageHandler
{
    public HttpRequestMessage? LastRequest { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Buffer the body before the caller disposes the request content.
        if (request.Content is not null) await request.Content.LoadIntoBufferAsync(cancellationToken);
        LastRequest = request;
        return new HttpResponseMessage(status)
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
        };
    }
}
