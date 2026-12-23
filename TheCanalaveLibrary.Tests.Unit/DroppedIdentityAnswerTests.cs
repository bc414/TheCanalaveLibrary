using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// No file of the server drops the answer of an Identity manager's write: it returns a refusal instead of throwing
/// it, so a dropped one leaves a change that was not stored reported as made. That was fixed for the security stamp
/// of a suspended account while the authenticator key's reset, turning two-factor sign-in on, the consent pages and
/// the seeder still held it. The scan sees a statement that drops the answer, not an expression body that does, nor
/// an answer taken and not looked at. Tier: Unit.
/// </summary>
public class DroppedIdentityAnswerTests
{
    [Fact]
    public void EveryIdentityWrite_HasItsAnswerTaken() =>
        new[] { "*.cs", "*.razor" }
            .SelectMany(pattern => UncaughtRefusalTests.Sources("TheCanalaveLibrary.Server", pattern))
            .SelectMany(f => Dropped(f.Text).Select(call => $"{f.Name}: {call}"))
            .Should().BeEmpty();

    [Theory]
    [InlineData("await Users.UpdateAsync(user);", true)]
    [InlineData("if (user is not null) await Users.UpdateAsync(user);", true)]
    [InlineData("if (user is null) return; else await Users.UpdateAsync(user);", true)]
    [InlineData("_ = await Users.UpdateAsync(user);", true)]
    [InlineData("await Roles.CreateAsync(role);", true)]
    [InlineData("var result = await Users.UpdateAsync(user);", false)]
    [InlineData("if (!(await Users.UpdateAsync(user)).Succeeded) return;", false)]
    [InlineData("Check(await Users.UpdateAsync(user));", false)]
    [InlineData("return await Users.UpdateAsync(user);", false)]
    [InlineData("await Things.UpdateAsync(user);", false)]
    [InlineData("// await Users.UpdateAsync(user);", false)]
    public void TheScanSeesADroppedAnswer_AndNotATakenOne(string line, bool found) =>
        Dropped($$"""
            @inject UserManager<User> Users
            @code {
                private async Task HandleAsync(RoleManager<ApplicationRole> Roles)
                {
                    {{line}}
                }
            }
            """).Any().Should().Be(found);

    private static IEnumerable<string> Dropped(string source)
    {
        source = UncaughtRefusalTests.WithoutComments(source);
        string managers = string.Join('|', Regex.Matches(source, @"\b(?:User|Role)Manager<\w+>\s+(\w+)").Select(m => m.Groups[1].Value).Distinct());
        // A statement of its own: after the end of another, a condition or an else, with nothing between it and the await.
        return managers == "" ? [] : Regex.Matches(source, $@"(?<=(?:[;{{}})]|\belse)\s*(?:_ = )?)await (?:{managers})\.\w+Async\(").Select(m => m.Value);
    }
}
