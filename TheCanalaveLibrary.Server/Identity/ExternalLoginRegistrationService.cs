using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Makes the account a first outside sign-in registers: one transaction stores the account with its sign-in,
/// or neither. Server-only (the static-SSR <c>ExternalLogin</c> page resolves it by type); it has no Core
/// interface.
/// </summary>
public class ExternalLoginRegistrationService(ApplicationDbContext writeDb, UserManager<User> users)
{
    /// <summary>
    /// The new account with <paramref name="login"/> attached; or no account, and in the result's errors
    /// whether the sign-in, the username or the address is what another account already has.
    /// </summary>
    public async Task<(IdentityResult Result, User? User)> RegisterAsync(string userName, string email, UserLoginInfo login)
    {
        try
        {
            return await CheckAndStoreAsync(userName, email, login);
        }
        catch (DbUpdateException ex) when (
            DbErrors.IsViolationOf(ex, PostgresErrorCodes.UniqueViolation, "pk_asp_net_user_logins")
            || DbErrors.IsViolationOf(ex, PostgresErrorCodes.UniqueViolation, "UserNameIndex")
            || DbErrors.IsViolationOf(ex, PostgresErrorCodes.UniqueViolation, "EmailIndex"))
        {
            // Taken between the check and the save, by a second click on Register for one. Whoever took it
            // has committed, so the checks now find it and say which it was.
            return await CheckAndStoreAsync(userName, email, login);
        }
    }

    private Task<(IdentityResult Result, User? User)> CheckAndStoreAsync(string userName, string email, UserLoginInfo login) =>
        WriteTransaction.RunAsync<(IdentityResult, User?)>(writeDb, async () =>
        {
            if (await users.FindByLoginAsync(login.LoginProvider, login.ProviderKey) is not null)
                return (IdentityResult.Failed(new IdentityError
                {
                    Code = nameof(IdentityErrorDescriber.LoginAlreadyAssociated),
                    Description = $"Your {login.ProviderDisplayName} account is already connected to an account here, so no new one was made. "
                        + "If that account's email address is not confirmed yet, follow the link in the email sent to it.",
                }), null);

            User user = new() { UserName = userName, Email = email };
            IdentityResult created = await users.CreateAsync(user);
            if (!created.Succeeded) return (created, null);

            // Not AddLoginAsync: it returns its refusal, and only a throw takes the account back.
            writeDb.UserLogins.Add(new IdentityUserLogin<int>
            {
                UserId = user.Id,
                LoginProvider = login.LoginProvider,
                ProviderKey = login.ProviderKey,
                ProviderDisplayName = login.ProviderDisplayName,
            });
            await writeDb.SaveChangesAsync();
            return (created, user);
        });
}
