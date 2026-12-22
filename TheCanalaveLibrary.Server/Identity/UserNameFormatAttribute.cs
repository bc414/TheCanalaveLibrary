using System.ComponentModel.DataAnnotations;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// The form a username takes on every page that creates an account. Identity's
/// <c>AllowedUserNameCharacters</c> (Program.cs) holds the characters again, not the length, when
/// <c>UserManager</c> creates or updates a user; a write through the context passes neither check.
/// </summary>
internal sealed class UserNameFormatAttribute : RegularExpressionAttribute
{
    public UserNameFormatAttribute() : base(@"^[a-zA-Z0-9_\-]{3,32}$") =>
        ErrorMessage = "The {0} must be 3 to 32 characters long, with letters, digits, underscores, and hyphens only.";
}
