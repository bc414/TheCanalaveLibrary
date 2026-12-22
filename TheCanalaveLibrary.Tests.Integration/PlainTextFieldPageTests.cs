using System.Net;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Text typed in a plain text box reaches the reader as typed: each page that shows it encodes it once, so an
/// ampersand is not shown as <c>&amp;amp;</c> and a typed tag is neither dropped nor run as markup, and the page's
/// link preview reads it as text, not as HTML. Tier: Integration, since the preview is in the page's head, which
/// only the real host renders.
/// </summary>
[Collection("Postgres")]
public class PlainTextFieldPageTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private const string Typed = "Fire & Ice <3 a <b>bold</b> &amp; end";

    [Fact]
    public async Task TypedSigns_AreShownAsTyped_OnEveryPageAndLinkPreview()
    {
        int userId = await SeedUserAsync("author");
        SetActiveUser(userId);
        int groupId, seriesId, storyId;
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            IServiceProvider services = scope.ServiceProvider;
            groupId = await services.GetRequiredService<IGroupWriteService>()
                .CreateGroupAsync(new() { GroupName = "Group", Description = Typed });
            seriesId = await services.GetRequiredService<ISeriesWriteService>()
                .CreateSeriesAsync(new() { Name = "Series", Description = Typed });
            await services.GetRequiredService<IUserSettingsService>().UpdateProfileAsync(new(Typed, null));
            storyId = await SeedStoryAsync(userId);
            IChapterWriteService chapters = services.GetRequiredService<IChapterWriteService>();
            int chapterId = await chapters.CreateChapterAsync(new() { StoryId = storyId, ChapterText = "<p>text</p>" });
            await chapters.SetPublishedAsync(chapterId, true);
        }
        await ExecuteAsync($"UPDATE story_listings SET short_description = '{Typed}' WHERE story_id = {storyId}");

        using HttpClient client = Factory.CreateClient();
        string encoded = WebUtility.HtmlEncode(Typed);
        string shown = $">{encoded}</p>";
        string preview = $"<meta name=\"description\" content=\"{encoded}\"";

        (await client.GetStringAsync($"/group/{groupId}")).Should().Contain(shown).And.Contain(preview);
        (await client.GetStringAsync("/groups")).Should().Contain(shown);
        (await client.GetStringAsync($"/series/{seriesId}")).Should().Contain(shown).And.Contain(preview);
        (await client.GetStringAsync("/series")).Should().Contain(shown);
        (await client.GetStringAsync($"/user/{userId}")).Should().Contain(shown).And.Contain(preview);
        (await client.GetStringAsync($"/story/{storyId}")).Should().Contain(preview);
        (await client.GetStringAsync($"/story/{storyId}/1")).Should().Contain(preview);
    }
}
