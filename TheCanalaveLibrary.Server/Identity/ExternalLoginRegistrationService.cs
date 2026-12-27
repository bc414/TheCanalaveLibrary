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
        IdentityResult connected = IdentityResult.Failed(new IdentityError
        {
            Code = nameof(IdentityErrorDescriber.LoginAlreadyAssociated),
            Description = $"Your {login.ProviderDisplayName} account is already connected to an account here, so no new one was made. "
                + "If that account's email address is not confirmed yet, follow the link in the email sent to it, "
                + $"or log in with {login.ProviderDisplayName} again to correct the address.",
        });
        try
        {
            return await WriteTransaction.RunAsync<(IdentityResult, User?)>(writeDb, async () =>
            {
                User user = new() { UserName = userName, Email = email };
                IdentityResult created = await users.CreateAsync(user);
                // The name may be taken by the account this very sign-in has, made in another tab for one.
                if (!created.Succeeded)
                    return (await users.FindByLoginAsync(login.LoginProvider, login.ProviderKey) is null ? created : connected, null);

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
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.UniqueViolation, "pk_asp_net_user_logins"))
        {
            return (connected, null);
        }
    }

    /// <summary>
    /// Gives an account whose address was never confirmed another one, to be confirmed in its place. The link sent to
    /// the first then confirms nothing: the change of address changes the security stamp the link was made with.
    /// </summary>
    public Task<IdentityResult> CorrectAddressAsync(int userId, string email) =>
        WriteTransaction.RunAsync(writeDb, async () =>
        {
            // The same address sent from another tab waits here, then finds it stored, as a second click on the button does.
            await writeDb.Database.ExecuteSqlAsync($"""SELECT 1 FROM "AspNetUsers" WHERE id = {userId} FOR NO KEY UPDATE""");
            User? user = await writeDb.Users.SingleOrDefaultAsync(u => u.Id == userId);
            if (user?.Email == email) return IdentityResult.Success;
            if (user is not { EmailConfirmed: false })
                return IdentityResult.Failed(new IdentityError { Description = "The account no longer waits for its address to be confirmed. Log in again." });

            return await users.SetEmailAsync(user, email);
        });
}
