using System.Net;
using System.Text.RegularExpressions;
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
/// gives it the answer of the one it repeats. That answer says what the first one made, which nothing here knew until
/// then: where the page has changed it since, the create is sent once more as a new one.
/// </summary>
public sealed partial class ServerFaultHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    /// <summary>How long a request may take, its answer's body included: <see cref="HttpClient"/>'s own default.</summary>
    public TimeSpan Limit { get; init; } = TimeSpan.FromSeconds(100);

    // The creates that got no answer, by the address they were sent to, its query included.
    private readonly Dictionary<string, LostCreates> _unanswered = [];

    private sealed class LostCreates
    {
        public List<string> Keys { get; } = [];

        // How many requests may have undone what they made: those sent since and not refused. Any one has them forgotten.
        public int Undoings { get; set; }
    }

    // The addresses of the changes sent from the page.
    private List<string> _changed = [];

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
            _changed = []; // a create still on its way goes by the page it was sent from
        };
        return this;
    }

    /// <summary>The client over this handler, as the WASM host registers it.</summary>
    public HttpClient NewClient(Uri baseAddress) =>
        new(this) { BaseAddress = baseAddress, Timeout = Timeout.InfiniteTimeSpan };

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string address = request.RequestUri!.AbsolutePath;
        bool makes = request.Options.TryGetValue(ClientHttpHelpers.MakesSomething, out _);
        List<string> changed = _changed;
        // What it undoes or changes counts from here on, since it may be stored before its answer is in, or without one. A
        // reinstatement is no DELETE, and undoes what an account action made; an action that gives the same account another
        // standing takes its place, while a second warning stands beside the first.
        List<LostCreates> forgotten =
            request.Method == HttpMethod.Delete || address.EndsWith("/reinstate") ? Forget(a => Kind(a) == Kind(address))
            : address.EndsWith("/account-action")
                ? Forget(a => a.StartsWith(address + '?') && Standing(a) != Standing(request.RequestUri.PathAndQuery))
            : [];
        bool changes = !makes && request.Method != HttpMethod.Get && !LeavesAsMade().IsMatch(address);
        if (changes) changed.Add(address);
        HttpResponseMessage response = makes
            ? await SendCreateAsync(request, cancellationToken)
            : await SendWithinLimitAsync(request, cancellationToken);
        // Refused, it has changed and undone nothing; not found, what it was meant for is gone.
        if ((int)response.StatusCode is >= 400 and < 500 and not 404)
        {
            if (changes) changed.Remove(address);
            foreach (LostCreates creates in forgotten) creates.Undoings--;
        }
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
    private List<LostCreates> Forget(Func<string, bool> undone)
    {
        List<LostCreates> forgotten = [.. _unanswered.Where(create => undone(create.Key)).Select(create => create.Value)];
        foreach (LostCreates creates in forgotten) creates.Undoings++;
        return forgotten;
    }

    private static string? Kind(string address) => address.Split('/', '?').ElementAtOrDefault(2); // "comments" of "/api/comments/chapter"

    // What an account action's address says but for its reason and the standing it was decided on: the action, and a suspension's end.
    private static string Standing(string address) => ReasonOrShown().Replace(address, "");

    [GeneratedRegex("(reasonId|shown[A-Za-z]+)=[^&]*&?")]
    private static partial Regex ReasonOrShown();

    private async Task<HttpResponseMessage> SendCreateAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string address = request.RequestUri!.PathAndQuery;
        string key = Guid.NewGuid().ToString("N");
        List<string> changed = _changed;
        if (!_unanswered.TryGetValue(address, out LostCreates? earlier) || earlier.Undoings > 0) _unanswered[address] = earlier = new();
        request.Headers.Remove(UnansweredCreateException.KeyHeader); // there where it is sent once more
        request.Headers.Add(UnansweredCreateException.KeyHeader, string.Join(',', earlier.Keys.Prepend(key)));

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

        if (response.Headers.TryGetValues(UnansweredCreateException.KeyHeader, out IEnumerable<string>? repeated)
            && earlier.Keys.Remove(repeated.Single())
            && HasChanged(await response.Content.ReadAsStringAsync(cancellationToken)))
        {
            response.Dispose();
            return await SendCreateAsync(request, cancellationToken);
        }
        return response;

        // Where its page can change what a create made, the first number in the answer is that thing's id, and so it is in the
        // change's address. The other creates are answered without a number or, an import and a fanon link, with a count: the
        // import's page changes only the chapters' order, and the link's sends no change with a number in its address.
        bool HasChanged(string made) => FirstNumber().Match(made) is { Success: true } id
            && changed.Any(c => Kind(c) == Kind(address) && FirstNumber().Match(c).Value == id.Value);

        UnansweredCreateException Unanswered(Exception ex)
        {
            earlier.Keys.Add(key);
            // Or its page was left, or it was forgotten, while it was on its way.
            return new(recognized: earlier.Undoings == 0 && _unanswered.GetValueOrDefault(address) == earlier, ex);
        }
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex FirstNumber();

    // What a member does with a thing that leaves it as it was made: a mark of their own on it, or its place among others.
    [GeneratedRegex("/(like|vote|read|archived|move)$")]
    private static partial Regex LeavesAsMade();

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
