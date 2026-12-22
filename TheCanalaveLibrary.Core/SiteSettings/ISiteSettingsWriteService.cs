namespace TheCanalaveLibrary.Core;

/// <summary>
/// Write side of the SiteSettings cluster. Mod-gated at the service (the mod page's
/// <c>[Authorize]</c> is affordance, this is the enforcement) — every method requires
/// Moderator/Admin per <c>IActiveUserContext</c>.
/// </summary>
public interface ISiteSettingsWriteService : ISiteSettingsReadService
{
    /// <summary>Upserts <paramref name="settingKey"/> to <paramref name="value"/>.
    /// Throws <see cref="UnauthorizedAccessException"/> for non-moderators and
    /// <see cref="SiteSettingValidationException"/> for a key <see cref="SiteSettingKeys"/> does not name
    /// or a value outside its key's range.</summary>
    Task SetIntAsync(string settingKey, int value);
}
