using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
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
/// <para>The answers are in the database, so that they outlive the server's restart. shortcut: an answer is kept only after
/// its create has committed, so where the process ends in between, or the answer cannot be kept, the create sent again is
/// stored again, until the create's own transaction keeps the answer.</para>
/// </summary>
public sealed class CreateOnceMiddleware(RequestDelegate next, ILogger<CreateOnceMiddleware> logger)
{
    private static readonly TimeSpan KeptFor = TimeSpan.FromDays(1);

    // A key can be put on any POST, so any member can have any answer kept, but only their newest, and none that is longer
    // than a create's: the longest of those holds the message it sent, which a request brought.
    public const int KeptPerMember = 100;
    private const long LongestKept = 2 * RequestBodyLimits.Default;

    private readonly ConcurrentDictionary<string, Task> _running = new();

    public async Task InvokeAsync(HttpContext http)
    {
        string[] keys = http.Request.Headers[UnansweredCreateException.KeyHeader].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (keys.Length == 0 || !HttpMethods.IsPost(http.Request.Method)
            || !int.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out int member))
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
            List<string> hashes = [.. keys.Select(key => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{NameOf(key)} {sent}"))))];
            ApplicationDbContext db = http.RequestServices.GetRequiredService<ApplicationDbContext>();
            DateTime oldest = DateTime.UtcNow - KeptFor;
            CreateAnswer? same = await db.CreateAnswers.AsNoTracking()
                .FirstOrDefaultAsync(a => hashes.Contains(a.RequestHash) && a.DateAnswered > oldest, http.RequestAborted);
            if (same is null)
            {
                await RunAsync(http, db, member, hashes[0]);
                return;
            }
            http.Response.Headers[UnansweredCreateException.KeyHeader] = keys[hashes.IndexOf(same.RequestHash)];
            http.Response.StatusCode = same.StatusCode;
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

    private async Task RunAsync(HttpContext http, ApplicationDbContext db, int member, string hash)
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

        if (http.Response.StatusCode is >= 200 and < 300 && body.Length <= LongestKept)
            await KeepAsync(db, member, hash, http.Response, body.ToArray());
        body.Position = 0;
        await body.CopyToAsync(toBrowser, browserGone);
    }

    private async Task KeepAsync(ApplicationDbContext db, int member, string hash, HttpResponse answer, byte[] body)
    {
        DateTime now = DateTime.UtcNow;
        try
        {
            await WriteTransaction.RunAsync(db, async () =>
            {
                // One a day old that the sweep has not reached.
                await db.CreateAnswers.Where(a => a.RequestHash == hash).ExecuteDeleteAsync();
                await db.CreateAnswers.Where(a => a.UserId == member)
                    .OrderByDescending(a => a.DateAnswered).Skip(KeptPerMember - 1).ExecuteDeleteAsync();
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO create_answers (request_hash, user_id, date_answered, status_code, content_type, body)
                    VALUES ({hash}, {member}, {now}, {answer.StatusCode}, {answer.ContentType}, {body})
                    ON CONFLICT (request_hash) DO NOTHING
                    """);
            });
        }
        catch (Exception ex)
        {
            // The create is stored, so it is answered as accepted all the same.
            logger.LogWarning(ex, "The answer to a create of user {UserId} was not kept; sent again, it is stored again", member);
        }
    }

    /// <summary>Deletes the answers that are no longer given.</summary>
    public static Task<int> DeleteExpiredAsync(ApplicationDbContext db, CancellationToken ct = default)
    {
        DateTime oldest = DateTime.UtcNow - KeptFor;
        return db.CreateAnswers.Where(a => a.DateAnswered <= oldest).ExecuteDeleteAsync(ct);
    }
}
