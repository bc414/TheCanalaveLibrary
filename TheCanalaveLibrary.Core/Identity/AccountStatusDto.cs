namespace TheCanalaveLibrary.Core;

/// <summary>
/// Live snapshot of the viewer's own <see cref="User.AccountStatus"/> — the read half of
/// WU-AccountEnforcement's mid-session-responsiveness fix. <see cref="SuspendedUntilUtc"/> is
/// carried alongside the status (not just the bare enum) so a Suspended-state consumer can render
/// the same "suspended until {date}" copy <c>Login.razor</c> already shows, rather than a second,
/// diverging sentence.
/// </summary>
public record AccountStatusDto(AccountStatusEnum Status, DateTime? SuspendedUntilUtc)
{
    /// <summary>What a stored standing comes to now: a suspension is over at its end, when the sign-in lets the member in
    /// again, though the row says Suspended until a moderator changes it.</summary>
    public static AccountStatusDto Now(AccountStatusEnum stored, DateTime? suspendedUntilUtc) =>
        stored != AccountStatusEnum.Suspended || suspendedUntilUtc > DateTime.UtcNow
            ? new(stored, suspendedUntilUtc)
            : new(AccountStatusEnum.Active, null);

    /// <summary>The standing as a moderator reads it, e.g. "Suspended until 2027-01-31 12:00 UTC".</summary>
    public string InWords() => Status == AccountStatusEnum.Suspended
        ? $"Suspended until {SuspendedUntilUtc:yyyy-MM-dd HH:mm} UTC"
        : Status.ToString();
}
