namespace TheCanalaveLibrary.Core;

/// <summary>Thrown by <c>ISiteSettingsWriteService</c> for a key <see cref="SiteSettingKeys"/> does not
/// name or a value outside its key's range. Mirrors <see cref="GroupValidationException"/>.</summary>
public class SiteSettingValidationException(IReadOnlyList<string> errors)
    : CanalaveValidationException(string.Join(" ", errors), errors);
