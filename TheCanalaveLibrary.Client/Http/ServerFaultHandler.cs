using System.Net;
using Microsoft.AspNetCore.Components;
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
///
/// A create (<see cref="ClientHttpHelpers.PostCreateAsync"/>) that gets no answer of the server's throws
/// <see cref="UnansweredCreateException"/> instead, since it may have been stored. Every create carries a key of its
/// own, and with it those of the unanswered ones sent to the same address from the same page, by which the server
/// gives it the answer of the one it repeats.
/// </summary>
public sealed class ServerFaultHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    /// <summary>How long a request may take, its answer's body included: <see cref="HttpClient"/>'s own default.</summary>
    public TimeSpan Limit { get; init; } = TimeSpan.FromSeconds(100);

    // The keys of the creates that got no answer, by the address they were sent to.
    private readonly Dictionary<string, List<string>> _unanswered = [];

    /// <summary>Has the unanswered creates forgotten once their page is left: opened again, it shows what is stored, and
    /// what is sent from it then, though it be the same short reply, is meant anew.</summary>
    public ServerFaultHandler ForgettingOnLeaving(NavigationManager navigation)
    {
        string page = new Uri(navigation.Uri).AbsolutePath;
        navigation.LocationChanged += (_, to) =>
        {
            string next = new Uri(to.Location).AbsolutePath;
            if (next == page) return;
            page = next;
            _unanswered.Clear();
        };
        return this;
    }

    /// <summary>The client over this handler, as the WASM host registers it.</summary>
    public HttpClient NewClient(Uri baseAddress) =>
        new(this) { BaseAddress = baseAddress, Timeout = Timeout.InfiniteTimeSpan };

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // A reinstatement is no DELETE, and undoes what an account action made.
        if (request.Method == HttpMethod.Delete || request.RequestUri!.AbsolutePath.EndsWith("/reinstate"))
            ForgetCreatesOfTheKindOf(request.RequestUri!.AbsolutePath);
        HttpResponseMessage response = request.Options.TryGetValue(ClientHttpHelpers.MakesSomething, out _)
            ? await SendCreateAsync(request, cancellationToken)
            : await SendWithinLimitAsync(request, cancellationToken);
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

    // What is deleted or undone may be what an unanswered create had made. The same one sent after that is meant anew, and
    // lost if it were given the first one's answer.
    private void ForgetCreatesOfTheKindOf(string undone)
    {
        foreach (string address in _unanswered.Keys.Where(a => Kind(a) == Kind(undone)).ToList()) _unanswered.Remove(address);

        static string? Kind(string address) => address.Split('/').ElementAtOrDefault(2); // "comments" of "/api/comments/chapter"
    }

    private async Task<HttpResponseMessage> SendCreateAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string address = request.RequestUri!.AbsolutePath;
        string key = Guid.NewGuid().ToString("N");
        if (!_unanswered.TryGetValue(address, out List<string>? earlier)) _unanswered[address] = earlier = [];
        request.Headers.Add(UnansweredCreateException.KeyHeader, string.Join(',', earlier.Prepend(key)));

        HttpResponseMessage response;
        try
        {
            response = await SendWithinLimitAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException)
        {
            throw Unanswered(ex);
        }
        // A server fault without the envelope is a proxy's page: the server's own answer never came.
        if (response.StatusCode >= HttpStatusCode.InternalServerError && await ClientHttpHelpers.ReadTraceIdAsync(response) is null)
        {
            using (response) throw Unanswered(new HttpRequestException(null, null, response.StatusCode));
        }

        if (response.Headers.TryGetValues(UnansweredCreateException.KeyHeader, out IEnumerable<string>? repeated))
            earlier.Remove(repeated.Single());
        return response;

        UnansweredCreateException Unanswered(Exception ex)
        {
            earlier.Add(key);
            return new(recognized: _unanswered.GetValueOrDefault(address) == earlier, ex); // or forgotten while it was on its way
        }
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
