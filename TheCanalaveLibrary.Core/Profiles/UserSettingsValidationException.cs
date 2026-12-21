namespace TheCanalaveLibrary.Core;

/// <summary>
/// Thrown by a profile, notification or discovery-filter settings write that is refused by a
/// business rule or names a value that does not exist — never for an authentication failure.
/// Inherits <see cref="CanalaveValidationException"/> so the shared
/// <c>EndpointHelpers.ExecuteAsync</c> maps it to 400, not the auth-safety-net 401. Mirrors
/// <see cref="GroupValidationException"/>.
/// </summary>
public class UserSettingsValidationException(IReadOnlyList<string> errors)
    : CanalaveValidationException(string.Join(" ", errors), errors);
