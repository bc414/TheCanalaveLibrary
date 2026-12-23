using System.Diagnostics;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>The Identity user store, where the base's own ways do not fit the site's accounts.</summary>
public class CanalaveUserStore(ApplicationDbContext context, IdentityErrorDescriber? describer = null)
    : UserStore<User, ApplicationRole, ApplicationDbContext, int>(context, describer)
{
    /// <summary>
    /// Stores the columns changed on <paramref name="user"/> and no others. The base writes the whole row back as it
    /// was read, and the concurrency stamp it checks is Identity's alone, so it undid whatever any other save had
    /// stored since, a ban among them.
    /// </summary>
    public override async Task<IdentityResult> UpdateAsync(User user, CancellationToken cancellationToken = default)
    {
        EntityEntry<User> account = Context.Entry(user);
        // What changed on it cannot be told, and storing nothing would answer success.
        if (account.State == EntityState.Detached)
            throw new UnreachableException("The account was not read by the context that saves it.");

        user.ConcurrencyStamp = Guid.NewGuid().ToString();
        try
        {
            await SaveChanges(cancellationToken);
        }
        // Another change to the account, or a login or passkey this one removes that is already gone.
        catch (Exception ex) when (ex is DbUpdateConcurrencyException or RowDeletedException)
        {
            return IdentityResult.Failed(ErrorDescriber.ConcurrencyFailure());
        }
        // A sign-in made or renewed after this is made from this copy, so it takes what others stored meanwhile. Not
        // where one of them, a ban say, ended the account's sessions: with the new stamp this one would outlive it.
        PropertyValues? stored = await account.GetDatabaseValuesAsync(cancellationToken);
        if (stored is not null && stored.GetValue<string?>(nameof(User.SecurityStamp)) == user.SecurityStamp)
        {
            account.CurrentValues.SetValues(stored);
            account.OriginalValues.SetValues(stored);
            account.State = EntityState.Unchanged;
        }
        return IdentityResult.Success;
    }

    /// <summary>
    /// Saves a passkey whose authenticator reported no transports with an empty list instead of null. EF Core
    /// 10.0.16 writes a null list into the passkey's JSON column but throws `Invalid token type: 'Null'` reading it
    /// back, so one such passkey made its owner's passkey list and every lookup of it fail. Identity reads null and
    /// empty alike (`Transports ?? []`). Each is cleaned here, the one list of texts the site stores, which the context
    /// does not clean: Postgres refuses the null character that a forged registration can put in one.
    /// </summary>
    public override Task AddOrUpdatePasskeyAsync(User user, UserPasskeyInfo passkey, CancellationToken cancellationToken)
        => base.AddOrUpdatePasskeyAsync(user, new UserPasskeyInfo(
            passkey.CredentialId, passkey.PublicKey, passkey.CreatedAt, passkey.SignCount,
            [.. (passkey.Transports ?? []).Select(transport => PlainText.Clean(transport))], passkey.IsUserVerified,
            passkey.IsBackupEligible, passkey.IsBackedUp, passkey.AttestationObject, passkey.ClientDataJson)
        { Name = passkey.Name }, cancellationToken);

    /// <summary>
    /// Text that is no number, as an emailed link altered on its way can carry, is no account's id: the base
    /// throws on it, where 0 finds no one.
    /// </summary>
    public override int ConvertIdFromString(string? id) => int.TryParse(id, out int number) ? number : 0;
}
