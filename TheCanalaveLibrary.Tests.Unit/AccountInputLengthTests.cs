using System.ComponentModel.DataAnnotations;
using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// An account page that stores an address or a phone number refuses one past its Identity column's 256
/// characters in its form, where the save would answer with a 500; one that creates an account refuses a
/// username outside 3 to 32 characters, which the save would store; one that takes an address refuses an
/// invisible character in it, and one that takes any text to store refuses a text of nothing else. Tier: Unit.
/// </summary>
public class AccountInputLengthTests
{
    [Theory]
    [InlineData(typeof(Register), "Email")]
    [InlineData(typeof(ExternalLogin), "Email")]
    [InlineData(typeof(ResendEmailConfirmation), "Email")]
    [InlineData(typeof(Server.Email), "NewEmail")]
    [InlineData(typeof(Server.Index), "PhoneNumber")]
    public void AStoredValuePastItsColumn_IsRefused(Type page, string property)
    {
        object input = Activator.CreateInstance(page.GetNestedType("InputModel", BindingFlags.NonPublic)!)!;

        Accepts(256).Should().BeTrue();
        Accepts(257).Should().BeFalse();

        bool Accepts(int length) => Validator.TryValidateProperty(
            property == "PhoneNumber" ? new string('5', length) : new string('a', length - 7) + "@b.test",
            new ValidationContext(input) { MemberName = property }, validationResults: []);
    }

    [Theory]
    [InlineData(typeof(Register), "Email")]
    [InlineData(typeof(ExternalLogin), "Email")]
    [InlineData(typeof(ResendEmailConfirmation), "Email")]
    [InlineData(typeof(Server.Email), "NewEmail")]
    public void AnAddressThatOutgrowsItsNormalizedColumn_IsRefused(Type page, string property)
    {
        // Within the limit as typed; NFC keeps this letter decomposed, as two characters.
        string address = new string('\u0958', 200) + "@b.test";
        new UpperInvariantLookupNormalizer().NormalizeEmail(address).Should().HaveLength(407);
        object input = Activator.CreateInstance(page.GetNestedType("InputModel", BindingFlags.NonPublic)!)!;

        Validator.TryValidateProperty(address, new ValidationContext(input) { MemberName = property }, validationResults: [])
            .Should().BeFalse();
    }

    /// <summary>The page mails or looks up the address as typed, and the stored one lacks the character. Asked of
    /// every page's address field, so of a new page's too.</summary>
    [Fact]
    public void AnAddressWithAnInvisibleCharacter_IsRefused_OnEveryPage()
    {
        PropertyInfo[] addresses = [.. typeof(Register).Assembly.GetTypes().SelectMany(type => type.GetProperties())
            .Where(property => property.IsDefined(typeof(EmailAddressAttribute)))];

        addresses.Should().Contain(property => property.DeclaringType!.DeclaringType == typeof(Register));
        addresses.Where(property => !Accepts(property, "a@b.test")).Should().BeEmpty();
        addresses.Where(property => Accepts(property, "\u202Aa@b.test\u202C")).Should().BeEmpty();

        static bool Accepts(PropertyInfo property, string address) => Validator.TryValidateProperty(address,
            new ValidationContext(Activator.CreateInstance(property.DeclaringType!)!) { MemberName = property.Name }, validationResults: []);
    }

    /// <summary>The save refuses such a text, which these pages would answer with the error page: renaming a passkey
    /// did (2026-12-23). Asked of every text a form takes, so of a new page's too, but for a password and a code, which
    /// are never stored as typed.</summary>
    [Fact]
    public void ATextOfNothingButAnInvisibleCharacter_IsRefused_ByEveryForm()
    {
        PropertyInfo[] texts = [.. typeof(Register).Assembly.GetTypes().Where(type => type.Name == "InputModel")
            .SelectMany(type => type.GetProperties())
            .Where(property => property.PropertyType == typeof(string) && property.Name is not ("Code" or "RecoveryCode")
                && property.GetCustomAttributes<DataTypeAttribute>().All(attribute => attribute.DataType != DataType.Password))];

        texts.Should().Contain(property => property.DeclaringType!.DeclaringType == typeof(RenamePasskey));
        texts.Where(property => Accepts(property, "\u202E") || Accepts(property, "\u200B")).Should().BeEmpty();

        static bool Accepts(PropertyInfo property, string text)
        {
            object input = Activator.CreateInstance(property.DeclaringType!)!;
            property.SetValue(input, text);
            return Validator.TryValidateProperty(property.GetValue(input),
                new ValidationContext(input) { MemberName = property.Name }, validationResults: []);
        }
    }

    [Theory]
    [InlineData(typeof(Register))]
    [InlineData(typeof(ExternalLogin))]
    public void AUsernameOutside3To32Characters_IsRefused(Type page)
    {
        object input = Activator.CreateInstance(page.GetNestedType("InputModel", BindingFlags.NonPublic)!)!;

        int[] accepted = [.. Enumerable.Range(1, 40).Where(length => Validator.TryValidateProperty(
            new string('a', length), new ValidationContext(input) { MemberName = "UserName" }, validationResults: []))];

        accepted.Should().Equal(Enumerable.Range(3, 30));
    }
}
