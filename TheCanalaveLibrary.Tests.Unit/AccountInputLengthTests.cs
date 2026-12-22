using System.ComponentModel.DataAnnotations;
using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// An account page that stores an address or a phone number refuses one past its Identity column's 256
/// characters in its form, where the save would answer with a 500; one that creates an account refuses a
/// username outside 3 to 32 characters, which the save would store. Tier: Unit.
/// </summary>
public class AccountInputLengthTests
{
    [Theory]
    [InlineData(typeof(Register), "Email")]
    [InlineData(typeof(ExternalLogin), "Email")]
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
