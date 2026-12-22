using System.ComponentModel.DataAnnotations;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// An address within the 256 characters of Identity's two email columns. The second,
/// <c>NormalizedEmail</c>, holds it in Unicode NFC, which can be longer than what was typed.
/// </summary>
internal sealed class StoredEmailLengthAttribute : StringLengthAttribute
{
    public StoredEmailLengthAttribute() : base(256) => ErrorMessage = "The {0} must be at max {1} characters long.";

    public override bool IsValid(object? value) =>
        base.IsValid(value) && base.IsValid((value as string)?.Normalize());
}
