using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// The Identity user store, saving a passkey whose authenticator reported no transports with an empty
/// list instead of null. EF Core 10.0.16 writes a null list into the passkey's JSON column but throws
/// `Invalid token type: 'Null'` reading it back, so one such passkey made its owner's passkey list
/// and every lookup of it fail. Identity reads null and empty alike (`Transports ?? []`).
/// </summary>
public class CanalaveUserStore(ApplicationDbContext context, IdentityErrorDescriber? describer = null)
    : UserStore<User, ApplicationRole, ApplicationDbContext, int>(context, describer)
{
    public override Task AddOrUpdatePasskeyAsync(User user, UserPasskeyInfo passkey, CancellationToken cancellationToken)
        => base.AddOrUpdatePasskeyAsync(user, passkey.Transports is not null ? passkey : new UserPasskeyInfo(
            passkey.CredentialId, passkey.PublicKey, passkey.CreatedAt, passkey.SignCount, [], passkey.IsUserVerified,
            passkey.IsBackupEligible, passkey.IsBackedUp, passkey.AttestationObject, passkey.ClientDataJson)
        { Name = passkey.Name }, cancellationToken);

    /// <summary>
    /// Text that is no number, as an emailed link altered on its way can carry, is no account's id: the base
    /// throws on it, where 0 finds no one.
    /// </summary>
    public override int ConvertIdFromString(string? id) => int.TryParse(id, out int number) ? number : 0;
}
