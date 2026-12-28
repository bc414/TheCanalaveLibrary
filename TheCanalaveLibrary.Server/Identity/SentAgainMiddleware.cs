using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Answers an account form that is sent again as it was answered the first time. When its button is pressed again
/// before the next page has come, the browser drops the first answer, mostly with the cookies in it, and sends the form
/// once more. Run again, it would meet what the first press has changed: the old password, the emailed link or the
/// recovery code no longer good, the username taken, the session ended.
///
/// <para>The presses of one page run one after the other. The form is known by all that it holds, its antiforgery token
/// among it, which every page drawn has anew, and by that token's cookie, so only the page it was first sent from can
/// have its answer. Given again is an answer that leads on to another page and that changed an account or signed it in
/// or out (<see cref="CanalaveUserStore.LeftAs"/>), for as long as the account stays as that left it, which signing out
/// ends too. Every other form is run again: a refused one, and one whose page shows what it made, as recovery codes.</para>
///
/// <para>Before UseAuthentication: a second press that comes while the first is stored holds the session that the first
/// ends and has not renewed yet, and would be asked to sign in. Before UseAntiforgery: one that comes later can hold
/// newer cookies than its page was drawn for, which its token does not fit. The rate limit on account forms comes
/// after this too: it does not count a form given its answer again, which stores nothing and sends no mail.</para>
/// </summary>
public sealed class SentAgainMiddleware(
    RequestDelegate next, IMemoryCache answers, IOptions<AntiforgeryOptions> antiforgery, SignInsMade signIns)
{
    private readonly ConcurrentDictionary<string, Task> _running = new();

    private sealed record Answer(string Location, StringValues Cookies, int UserId, string? Stamp);

    public async Task InvokeAsync(HttpContext http)
    {
        if (await ReadFormAsync(http) is not { } form || form[antiforgery.Value.FormFieldName].ToString() is not { Length: > 0 } token)
        {
            await next(http);
            return;
        }

        string sent = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',
            http.Request.GetEncodedPathAndQuery(), http.Request.Cookies[antiforgery.Value.Cookie.Name!], QueryString.Create(form)))));

        TaskCompletionSource mine = new(TaskCreationOptions.RunContinuationsAsynchronously);
        while (_running.GetOrAdd(token, mine.Task) is var running && running != mine.Task)
            await running.WaitAsync(http.RequestAborted);
        try
        {
            if (answers.Get<Answer>(sent) is { } answer
                && await http.RequestServices.GetRequiredService<ApplicationDbContext>().Users
                    .AnyAsync(u => u.Id == answer.UserId && u.ConcurrencyStamp == answer.Stamp, http.RequestAborted))
            {
                http.Response.Redirect(answer.Location);
                http.Response.Headers.SetCookie = answer.Cookies;
                signIns.Tell(http.Response, answer.UserId);
                return;
            }

            await next(http);

            if (http.Response.StatusCode == StatusCodes.Status302Found
                && ((CanalaveUserStore)http.RequestServices.GetRequiredService<IUserStore<User>>()).LeftAs is { } account)
                // For as long as CanalaveSignInManager.RefreshSignInAsync knows the form's session.
                answers.Set(sent, new Answer(http.Response.Headers.Location!, http.Response.Headers.SetCookie, account.Id, account.Stamp),
                    TimeSpan.FromMinutes(30));
        }
        finally
        {
            _running.TryRemove(token, out _);
            mine.SetResult();
        }
    }

    private static async Task<IFormCollection?> ReadFormAsync(HttpContext http)
    {
        if (!HttpMethods.IsPost(http.Request.Method) || !http.Request.HasFormContentType
            || !http.Request.Path.StartsWithSegments("/Account")) return null;
        try
        {
            return await http.Request.ReadFormAsync(http.RequestAborted);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null; // The antiforgery check refuses a form that cannot be read.
        }
    }
}
