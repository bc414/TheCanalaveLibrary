using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Overrides <see cref="SignInManager{TUser}.CanSignInAsync"/> to enforce <see cref="User.AccountStatus"/>
/// at the single choke point every sign-in path funnels through — WU38a (account-status login
/// enforcement, folded in from the deferred follow-up after WU39).
///
/// <para><b>Why this method, not each page.</b> <see cref="SignInManager{TUser}.PasswordSignInAsync"/>,
/// <c>PasskeySignInAsync</c>, <c>TwoFactorAuthenticatorSignInAsync</c>, and <c>ExternalLoginSignInAsync</c>
/// (Login, LoginWith2fa, ExternalLogin) all route through <c>PreSignInCheck</c>, which calls
/// <see cref="CanSignInAsync"/> once the account is known: for a password or an authenticator code before
/// it is looked at. A blocked attempt surfaces uniformly as <see cref="SignInResult.NotAllowed"/>, and the
/// page tells whoever has proved the account why (<see cref="StandingRefusal"/>).</para>
///
/// <para>CORRECTION (2026-12-23): this said that every sign-in path routes through <c>PreSignInCheck</c>. The
/// framework's recovery code sign-in does not, so a member suspended or banned between the password and the
/// code was signed in; <see cref="TwoFactorRecoveryCodeSignInAsync"/> asks here.</para>
///
/// <para><b>Suspended expiry is read-only here.</b> Once <see cref="User.SuspendedUntilUtc"/> is in the
/// past, sign-in is allowed again — this method does not write back to <c>AccountStatus</c> (no lazy
/// restore at the choke point); the row keeps reading <c>Suspended</c> until a moderator changes it.</para>
///
/// <para><b>A Suspended/Banned user's open sessions are only kept from renewal here</b>
/// (<c>RefreshSignInAsync</c>). What ends them is a separate mechanism: a security-stamp bump in
/// <c>ServerModerationWriteService.ApplyAccountActionAsync</c>, which two checks compare every 30 minutes, the
/// cookie's by Identity's own <c>SecurityStampValidator</c> and a circuit's by
/// <c>IdentityRevalidatingAuthenticationStateProvider</c>; the account pages compare it at every request. See
/// <c>canalave-conventions/security.md</c> "Account-Status Enforcement" for the full mechanism.</para>
/// </summary>
public class CanalaveSignInManager(
    UserManager<User> userManager,
    IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<User> claimsFactory,
    IOptions<IdentityOptions> optionsAccessor,
    ILogger<SignInManager<User>> logger,
    IAuthenticationSchemeProvider schemes,
    IUserConfirmation<User> confirmation,
    IUserStore<User> store,
    IOptions<AntiforgeryOptions> antiforgery,
    IMemoryCache memory,
    SignInsMade signIns)
    : SignInManager<User>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
{
    public override async Task<bool> CanSignInAsync(User user) =>
        StandingRefusal(user) is null && await base.CanSignInAsync(user);

    /// <summary>
    /// What a suspended or banned member is told when a sign-in is refused, or null where the account's standing
    /// allows it. For a sign-in that has proved whose account it is: a stranger is not told a member's standing.
    /// </summary>
    public static string? StandingRefusal(User user) => user.AccountStatus switch
    {
        AccountStatusEnum.Banned => "Error: This account has been permanently banned.",
        AccountStatusEnum.Suspended when user.SuspendedUntilUtc > DateTime.UtcNow =>
            $"Error: This account is suspended until {user.SuspendedUntilUtc:d}.",
        _ => null,
    };

    /// <summary>
    /// The framework takes the code in one write and clears the count of wrong passwords in a second, whose failure
    /// refused the sign-in with the code spent. Cleared before it, the count is saved by the code's own write; a wrong
    /// code saves nothing. One transaction with the reads that the session is made of, so a code whose sign-in fails at
    /// one of them is not spent. The cookies of the sign-in go back with it, since the page that then says that something went
    /// wrong is answered with them: the end of the password's own among them, without which the code cannot be sent again.
    /// So they do where the transaction starts over, whose next attempt can refuse the sign-in that the last one made.
    /// </summary>
    public override async Task<SignInResult> TwoFactorRecoveryCodeSignInAsync(string recoveryCode)
    {
        StringValues cookies = Context.Response.Headers.SetCookie;
        ClaimsPrincipal held = Context.User;
        void TakeBack() => (Context.Response.Headers.SetCookie, Context.User) = (cookies, held);

        User? user = await GetTwoFactorAuthenticationUserAsync();
        SignInResult result;
        try
        {
            result = await WriteTransaction.RunAsync(Store.Context, async () =>
            {
                TakeBack();
                if (user is not null)
                {
                    // The page's copy, by which it tells of a refusal: each start of the transaction lets go of it.
                    await Store.Context.Entry(user).ReloadAsync();
                    if (!await CanSignInAsync(user)) return SignInResult.NotAllowed;
                    user.AccessFailedCount = 0;
                }

                return await base.TwoFactorRecoveryCodeSignInAsync(recoveryCode);
            });
        }
        catch
        {
            TakeBack();
            throw;
        }

        if (Context.User.GetUserId() != held.GetUserId()) memory.End(held);
        return result;
    }

    /// <summary>
    /// The account of a session that was live before this request's own changes to it, or null. The stamp check, the
    /// account pages (the session cookie's events in Program.cs) and a renewal all ask here.
    ///
    /// <para>A form sent again before its first answer came, which the browser then drops with the new cookie in it,
    /// arrives with the old one, and where something in it was corrected in between, or its page shows what it made, it
    /// is run again (<see cref="SentAgainMiddleware"/>). It is known by its antiforgery token, which only the page it was
    /// sent from holds, so neither another session nor a copy of this one's cookie passes for it.</para>
    /// </summary>
    public override async Task<User?> ValidateSecurityStampAsync(ClaimsPrincipal? principal)
    {
        if (principal is null || await UserManager.GetUserAsync(principal) is not { } user) return null;

        string? live = StampBeforeChanges(user);
        return principal.FindFirstValue(Options.ClaimsIdentity.SecurityStampClaimType) == live
            || (await FormTokenAsync() is { } form && memory.Get<string>(form) == live)
                ? user
                : null;
    }

    /// <summary>
    /// The framework gives the account's newest stamp to whatever session of it asks, so one that a new password has
    /// ended would pass the stamp check that is to end it. Only a live session is renewed; any other is left as it is.
    /// </summary>
    public override async Task RefreshSignInAsync(User user)
    {
        AuthenticateResult session = await Context.AuthenticateAsync(AuthenticationScheme);
        if ((await ValidateSecurityStampAsync(session.Principal))?.Id != user.Id) return;

        // For as long as the old cookie can pass for signed in: until its next stamp check.
        if (user.SecurityStamp != StampBeforeChanges(user) && await FormTokenAsync() is { } form)
            memory.Set(form, user.SecurityStamp, TimeSpan.FromMinutes(30));
        await base.RefreshSignInAsync(user);
    }

    /// <summary>
    /// <see cref="RefreshSignInAsync"/> after a change that is stored, which a failed renewal must not have answered as
    /// refused: it is logged. False where the member then has to sign in again, the change having given the account a new
    /// stamp that their session lacks.
    /// </summary>
    public async Task<bool> TryRefreshSignInAsync(User user)
    {
        try
        {
            await RefreshSignInAsync(user);
            return true;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "The session of user {UserId} could not be renewed after a stored change", user.Id);
            return user.SecurityStamp == StampBeforeChanges(user);
        }
    }

    private CanalaveUserStore Store => (CanalaveUserStore)store;

    private string? StampBeforeChanges(User user) => Store.StampBeforeChanges(user);

    private async Task<string?> FormTokenAsync() => Context.Request.HasFormContentType
        ? (await Context.Request.ReadFormAsync(Context.RequestAborted))[antiforgery.Value.FormFieldName]
        : default(string);

    /// <summary>
    /// Every sign-in and every <c>RefreshSignInAsync</c> writes its session cookie here, and that one and
    /// <c>SignInAsync</c> do not ask before whether the account may sign in. A suspended or banned member gets none,
    /// and one they hold is left as it is. The browser's session goes on where it is the member's own, and any other
    /// member's ends.
    /// </summary>
    public override async Task SignInWithClaimsAsync(
        User user, AuthenticationProperties? authenticationProperties, IEnumerable<Claim> additionalClaims)
    {
        if (!await CanSignInAsync(user)) return;

        ClaimsPrincipal held = Context.User; // the sign-in puts its own there
        bool goesOn = held.GetUserId() == user.Id;
        await base.SignInWithClaimsAsync(user, authenticationProperties,
            [.. additionalClaims, EndedSessions.IdOf(goesOn ? held : null)]);
        // In its transaction the recovery code's sign-in can still fail, and an ended session cannot be given back, so that
        // method ends it after the commit.
        if (!goesOn && Store.Context.Database.CurrentTransaction is null) memory.End(held);
        Store.Leave(user);
        signIns.Tell(Context.Response, user.Id);
    }

    /// <summary>
    /// Stores the account as it is, with a new concurrency stamp: a form answered before, sent again after this, would
    /// otherwise be given its answer with the session in it (<see cref="SentAgainMiddleware"/>). The session ends for the
    /// pages that the browser has open, too.
    /// </summary>
    public override async Task SignOutAsync()
    {
        if (await UserManager.GetUserAsync(Context.User) is { } user) await Store.UpdateAsync(user);
        await EndSessionAsync();
    }

    /// <summary>Signs out without a look at the account, for one that is deleted: it has no row for a form to be answered
    /// by, and a read that failed would leave the browser its session.</summary>
    public async Task EndSessionAsync()
    {
        await base.SignOutAsync();
        memory.End(Context.User);
    }
}
