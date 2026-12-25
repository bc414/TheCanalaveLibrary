namespace TheCanalaveLibrary.Core;

/// <summary>
/// Write side of the SiteSettings cluster. Mod-gated at the service (the mod page's
/// <c>[Authorize]</c> is affordance, this is the enforcement) — every method requires
/// Moderator/Admin per <c>IActiveUserContext</c>.
/// </summary>
public interface ISiteSettingsWriteService : ISiteSettingsReadService
{
    /// <summary>Upserts each setting of <paramref name="values"/>, by its key, all of them or none.
    /// Throws <see cref="UnauthorizedAccessException"/> for non-moderators and
    /// <see cref="SiteSettingValidationException"/> for a key <see cref="SiteSettingKeys"/> does not name
    /// or, naming each, for values outside their keys' ranges.</summary>
    Task SetIntsAsync(Dictionary<string, int> values);
}
