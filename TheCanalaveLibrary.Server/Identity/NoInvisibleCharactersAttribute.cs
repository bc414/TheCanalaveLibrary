using System.ComponentModel.DataAnnotations;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// An address with none of the characters <see cref="PlainText"/> leaves out. Refused rather than cleaned: the page
/// mails the address as typed, so what is stored, or looked up, must be that same address.
/// </summary>
internal sealed class NoInvisibleCharactersAttribute() : ValidationAttribute(
    "The {0} has an invisible character in it, which can come along with a copied address. Type it out instead.")
{
    public override bool IsValid(object? value) => value is not string text || PlainText.Clean(text) == text;
}
