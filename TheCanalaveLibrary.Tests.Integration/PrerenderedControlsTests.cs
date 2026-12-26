using FluentAssertions;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// The page the server sends: what a member would type or pick in it before it is interactive is lost, so its controls
/// are disabled until then, but for those that post by themselves. Tier: Integration, since only the real host gives a
/// page its render mode.
/// </summary>
[Collection("Postgres")]
public class PrerenderedControlsTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private const string Held = "<fieldset disabled";

    [Fact]
    public async Task AFormThatNeedsAnInteractivePage_IsHeldUntilItIs()
    {
        SetActiveUser(await SeedUserAsync("member"));
        using HttpClient client = Factory.CreateClient();

        string html = await client.GetStringAsync("/group/new");

        int field = html.IndexOf("id=\"group-name\"", StringComparison.Ordinal);
        field.Should().BePositive();
        html.IndexOf(Held, StringComparison.Ordinal).Should().BeInRange(0, field);
        html.LastIndexOf("</fieldset>", StringComparison.Ordinal).Should().BeGreaterThan(field);
        html.Should().Contain("This page is still loading");
    }

    [Fact]
    public async Task AFormThatPostsByItself_IsNot()
    {
        int storyId = await SeedStoryAsync(await SeedUserAsync("author"), Rating.M);
        using HttpClient client = Factory.CreateClient();

        string gate = await client.GetStringAsync($"/story/{storyId}");
        string login = await client.GetStringAsync("/Account/Login");

        gate.Should().Contain("action=\"/content-gate/reveal\"").And.NotContain(Held);
        login.Should().Contain("name=\"Input.Email\"").And.NotContain(Held);
    }
}
