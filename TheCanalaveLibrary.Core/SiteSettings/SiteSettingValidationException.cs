namespace TheCanalaveLibrary.Core;

/// <summary>Thrown by <c>ISiteSettingsWriteService</c> for a key <see cref="SiteSettingKeys"/> does not
/// name. Mirrors <see cref="GroupValidationException"/>.</summary>
public class SiteSettingValidationException(IReadOnlyList<string> errors)
    : CanalaveValidationException(string.Join(" ", errors), errors);
