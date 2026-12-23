using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Makes the account a first outside sign-in registers: one transaction stores the account with its sign-in,
/// or neither. It also corrects that account's address while it waits to be confirmed. Server-only (the static-SSR
/// <c>ExternalLogin</c> and <c>ResendEmailConfirmation</c> pages resolve it by type); it has no Core interface.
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

    /// <summary>
    /// Gives an account whose address was never confirmed another one, to be confirmed in its place. The link sent to
    /// the first then confirms nothing: the change of address changes the security stamp the link was made with.
    /// </summary>
    public async Task<IdentityResult> CorrectAddressAsync(int userId, string email)
    {
        try
        {
            return await WriteTransaction.RunAsync(writeDb, async () =>
            {
                // A second click on the button waits here, then finds the address it was sent with.
                await writeDb.Database.ExecuteSqlAsync($"""SELECT 1 FROM "AspNetUsers" WHERE id = {userId} FOR NO KEY UPDATE""");
                User? user = await writeDb.Users.SingleOrDefaultAsync(u => u.Id == userId);
                if (user?.Email == email) return IdentityResult.Success;
                if (user is not { EmailConfirmed: false })
                    return IdentityResult.Failed(new IdentityError { Description = "The account no longer waits for its address to be confirmed. Log in again." });

                return await users.SetEmailAsync(user, email);
            });
        }
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.UniqueViolation, "EmailIndex"))
        {
            // Another account took it between the check and the save.
            return IdentityResult.Failed(users.ErrorDescriber.DuplicateEmail(email));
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
                        + "If that account's email address is not confirmed yet, follow the link in the email sent to it, "
                        + $"or log in with {login.ProviderDisplayName} again to correct the address.",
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
