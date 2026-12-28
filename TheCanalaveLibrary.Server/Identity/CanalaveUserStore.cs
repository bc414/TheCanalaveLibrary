using System.Diagnostics;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Npgsql;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>The Identity user store, where the base's own ways do not fit the site's accounts.</summary>
public class CanalaveUserStore(
    ApplicationDbContext context, ILogger<CanalaveUserStore> logger, IdentityErrorDescriber? describer = null)
    : UserStore<User, ApplicationRole, ApplicationDbContext, int>(context, describer)
{
    private readonly Dictionary<int, string?> _stampsBeforeChanges = [];

    /// <summary>
    /// The security stamp the account had before the changes this store has saved, which a session that was live
    /// before them holds: most of Identity's own changes give the account a new one.
    /// </summary>
    public string? StampBeforeChanges(User user) => _stampsBeforeChanges.GetValueOrDefault(user.Id, user.SecurityStamp);

    /// <summary>
    /// The account that this request has stored or signed in, with the concurrency stamp it left it with. Every change
    /// an account page makes, and signing out, gives the account a new one. <see cref="SentAgainMiddleware"/> goes by it.
    /// </summary>
    public (int Id, string? Stamp)? LeftAs { get; private set; }

    public void Leave(User user) => LeftAs = (user.Id, user.ConcurrencyStamp);

    /// <summary>
    /// Identity checks that a username, an address or a sign-in is free and saves after it, so one that another request
    /// takes between the two is refused by its unique index, which throws. Here and in <see cref="UpdateAsync"/> that is
    /// answered as the check answers it.
    /// </summary>
    public override async Task<IdentityResult> CreateAsync(User user, CancellationToken cancellationToken = default)
    {
        // Stored with the account: its counters are moved by updates, which change nothing where it has no row.
        user.UserStat ??= new UserStat();
        try
        {
            IdentityResult created = await base.CreateAsync(user, cancellationToken);
            Leave(user);
            return created;
        }
        catch (DbUpdateException ex) when (IsRefusedBy(ex, UserNameIndex) || IsRefusedBy(ex, EmailIndex))
        {
            return await NameOrAddressTakenAsync(user, ex, cancellationToken);
        }
    }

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

        string? stampBefore = account.OriginalValues.GetValue<string?>(nameof(User.SecurityStamp));
        user.ConcurrencyStamp = Guid.NewGuid().ToString();
        try
        {
            await SaveChanges(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsRefusedBy(ex, UserNameIndex) || IsRefusedBy(ex, EmailIndex))
        {
            return await NameOrAddressTakenAsync(user, ex, cancellationToken);
        }
        catch (DbUpdateException ex) when (IsRefusedBy(ex, "pk_asp_net_user_logins"))
        {
            return IdentityResult.Failed(ErrorDescriber.LoginAlreadyAssociated());
        }
        // Another change to the account, a login or passkey this one removes that is already gone, or a first
        // authenticator key, first recovery codes or a passkey this one adds that is already there.
        catch (Exception ex) when (ex is DbUpdateConcurrencyException or RowDeletedException
            || IsRefusedBy(ex, "pk_asp_net_user_tokens") || IsRefusedBy(ex, "pk_asp_net_user_passkeys"))
        {
            return IdentityResult.Failed(ErrorDescriber.ConcurrencyFailure());
        }
        _stampsBeforeChanges.TryAdd(user.Id, stampBefore);
        Leave(user);
        // A sign-in made or renewed after this is made from this copy, so it takes what others stored meanwhile. Not
        // where one of them, a ban say, ended the account's sessions: with the new stamp this one would outlive it.
        PropertyValues? stored = null;
        try
        {
            stored = await account.GetDatabaseValuesAsync(cancellationToken);
        }
        // The change is stored, so it is not answered as refused; in a transaction it is not yet, and the failure undoes it.
        catch (Exception ex) when (Context.Database.CurrentTransaction is null)
        {
            logger.LogWarning(ex, "The account of user {UserId} could not be read again after a stored change", user.Id);
        }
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

    private const string UserNameIndex = "UserNameIndex";
    private const string EmailIndex = "EmailIndex";

    private static bool IsRefusedBy(Exception ex, string uniqueKey) =>
        DbErrors.IsViolationOf(ex, PostgresErrorCodes.UniqueViolation, uniqueKey);

    /// <summary>Names the username, the address or both, as Identity's check does: the database names one alone.</summary>
    private async Task<IdentityResult> NameOrAddressTakenAsync(User user, DbUpdateException ex, CancellationToken cancellationToken)
    {
        IQueryable<User> others = Users.Where(other => other.Id != user.Id);
        List<IdentityError> taken = [];
        if (IsRefusedBy(ex, UserNameIndex)
            || await others.AnyAsync(other => other.NormalizedUserName == user.NormalizedUserName, cancellationToken))
            taken.Add(ErrorDescriber.DuplicateUserName(user.UserName!));
        if (IsRefusedBy(ex, EmailIndex)
            || await others.AnyAsync(other => other.NormalizedEmail == user.NormalizedEmail, cancellationToken))
            taken.Add(ErrorDescriber.DuplicateEmail(user.Email!));
        return IdentityResult.Failed([.. taken]);
    }
}
