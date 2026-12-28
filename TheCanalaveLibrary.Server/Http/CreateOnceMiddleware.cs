using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.Extensions.Caching.Memory;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Stores a create once though it is sent twice, as when the answer to the first was lost on its way to the browser. The
/// client names each create by a key, and with it the unanswered ones it may repeat
/// (<see cref="UnansweredCreateException.KeyHeader"/>). One that was stored and held the same gives its answer again; one
/// still running is waited for. Otherwise this one runs. Its own key is looked for too, since a browser sends a request
/// again by itself where the connection it went out on turns out to be closed.
///
/// <para>Whose key it is, is the signed-in member's own: nobody is given another's answer. After UseAuthentication for
/// that, and after UseAuthorization and the rate limiter, so that a member who may not send it is refused first.</para>
///
/// <para>shortcut: kept in this process's memory, so a create whose answer was lost before the server was started again is
/// stored again when it is sent again, to be kept in the database before the site is restarted while people use it.</para>
/// </summary>
public sealed class CreateOnceMiddleware(RequestDelegate next)
{
    // A cache of its own, for the limit, in bytes: a key can be put on any POST, so any member can have any answer kept. An
    // answer that finds it full is not kept, and those unused for longest make room for the next.
    private readonly MemoryCache _answers = new(new MemoryCacheOptions { SizeLimit = 64 * 1024 * 1024 });
    private readonly ConcurrentDictionary<string, Task> _running = new();

    private sealed record Answer(string Sent, int Status, string? ContentType, byte[] Body);

    public async Task InvokeAsync(HttpContext http)
    {
        string[] keys = http.Request.Headers[UnansweredCreateException.KeyHeader].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (keys.Length == 0 || !HttpMethods.IsPost(http.Request.Method)
            || http.User.FindFirstValue(ClaimTypes.NameIdentifier) is not { } member)
        {
            await next(http);
            return;
        }

        http.Request.EnableBuffering(bufferThreshold: (int)RequestBodyLimits.Default);
        string sent = http.Request.QueryString + Convert.ToHexString(await SHA256.HashDataAsync(http.Request.Body, http.RequestAborted));
        http.Request.Body.Position = 0;

        // The earlier ones first, holding nothing meanwhile, so that no two can wait for each other.
        foreach (string key in keys.Skip(1))
        {
            if (_running.TryGetValue(NameOf(key), out Task? earlier)) await earlier.WaitAsync(http.RequestAborted);
        }
        string own = NameOf(keys[0]);
        TaskCompletionSource mine = new(TaskCreationOptions.RunContinuationsAsynchronously);
        while (_running.GetOrAdd(own, mine.Task) is var running && running != mine.Task)
            await running.WaitAsync(http.RequestAborted);
        try
        {
            (string key, Answer? same) = keys.Select(key => (key, _answers.Get<Answer>(NameOf(key)))).FirstOrDefault(k => k.Item2?.Sent == sent);
            if (same is null)
            {
                await RunAsync(http, own, sent);
                return;
            }
            http.Response.Headers[UnansweredCreateException.KeyHeader] = key;
            http.Response.StatusCode = same.Status;
            http.Response.ContentType = same.ContentType;
            // Kestrel refuses even an empty write to a 204.
            if (same.Body.Length > 0) await http.Response.Body.WriteAsync(same.Body, http.RequestAborted);
        }
        finally
        {
            _running.TryRemove(own, out _);
            mine.SetResult();
        }

        string NameOf(string key) => $"{member} {http.Request.Path} {key}";
    }

    private async Task RunAsync(HttpContext http, string own, string sent)
    {
        Stream toBrowser = http.Response.Body;
        CancellationToken browserGone = http.RequestAborted;
        using MemoryStream body = new();
        http.Response.Body = body;
        // The answer is written whole though the browser has gone: it is the one the next press is given.
        http.RequestAborted = CancellationToken.None;
        try
        {
            await next(http);
        }
        finally
        {
            http.Response.Body = toBrowser;
            http.RequestAborted = browserGone;
        }

        if (http.Response.StatusCode is >= 200 and < 300)
        {
            _answers.Set(own, new Answer(sent, http.Response.StatusCode, http.Response.ContentType, body.ToArray()), new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(1),
                // The key and the query are as long as the client made them, two bytes a character. The rest takes about 1000.
                Size = body.Length + 2 * (own.Length + sent.Length) + 1000,
            });
        }
        body.Position = 0;
        await body.CopyToAsync(toBrowser, browserGone);
    }
}
