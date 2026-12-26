using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Of two saves of one form at once, the later is stored whole. A save stores only what differs from what it read, so
/// one that had read the row before the other's save landed left the other's value in every field it sent as it had
/// read it. A form with several fields is a row here (<c>SplitSaveTests</c> finds one that takes no lock); the site
/// settings' is in <see cref="ModerationEndpointsTests"/>. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class SimultaneousSaveTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _storyId, _seriesId, _groupId;
    private long _contentId, _commentId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        int userId = await SeedUserAsync();
        SetActiveUser(userId);
        _storyId = await SeedStoryAsync(userId);
        int chapterId = await CallAsync<IChapterWriteService, int>(s => s.CreateChapterAsync(new() { StoryId = _storyId, ChapterText = "<p>text</p>" }));
        _contentId = await CountAsync($"SELECT chapter_content_id::int AS \"Value\" FROM chapter_contents");
        _commentId = await CallAsync<ICommentWriteService, long>(s => s.PostChapterCommentAsync(new() { ChapterId = chapterId, CommentText = "<p>text</p>" }));
        _seriesId = await CallAsync<ISeriesWriteService, int>(s => s.CreateSeriesAsync(new() { Name = "Series" }));
        _groupId = await CallAsync<IGroupWriteService, int>(s => s.CreateGroupAsync(new() { GroupName = "Group" }));
        foreach (string badge in new[] { SiteBadges.BetaReader, SiteBadges.Recommender })
            await CallAsync<IBadgeWriteService, bool>(s => s.AwardAsync(userId, badge, 1));
    }

    /// <summary>Each form with its save, in which the text changes and the rest stays, the other save's statements, what
    /// is read back, and what that is once the save of "mine" is stored whole.</summary>
    private static readonly Dictionary<string, (Func<SimultaneousSaveTests, string, Task> Save, string Theirs, string Stored, string Mine)> Forms = new()
    {
        ["profile"] = (
            (t, text) => t.CallAsync<IUserSettingsService>(s => s.UpdateProfileAsync(new("mine", $"<p>{text}</p>"))),
            "UPDATE \"AspNetUsers\" SET tagline = 'theirs'; UPDATE user_profiles SET text = '<p>theirs</p>'",
            "tagline, text FROM \"AspNetUsers\" JOIN user_profiles ON user_id = id", "(mine,<p>mine</p>)"),
        ["privacy settings"] = (
            (t, text) => t.CallAsync<IUserSettingsService>(s => s.UpdatePrivacySettingsAsync(new(ProfileVisibility.Public, true,
                SocialInteractionPermission.Public, SocialInteractionPermission.Public, true, true, AllowDiscoveryFromHiddenFavorites: text == "mine"))),
            "UPDATE \"AspNetUsers\" SET show_mature_content = false, privacy_settings = jsonb_set(privacy_settings, '{ShowUserStats}', 'false')",
            "show_mature_content, privacy_settings ->> 'ShowUserStats', allow_discovery_from_hidden_favorites FROM \"AspNetUsers\"", "(t,true,t)"),
        ["author settings"] = (
            (t, text) => t.CallAsync<IUserSettingsService>(s => s.UpdateAuthorSettingsAsync(new(Rating.M, text == "mine" ? t._storyId : null))),
            "UPDATE \"AspNetUsers\" SET author_settings = jsonb_set(author_settings, '{DefaultStoryRating}', '0')",
            "author_settings ->> 'DefaultStoryRating', pinned_story_id IS NOT NULL FROM \"AspNetUsers\"", $"({(int)Rating.M},t)"),
        ["order of the badges"] = (
            (t, text) => t.CallAsync<IBadgeWriteService>(s => s.SetDisplayOrderAsync(text == "mine"
                ? new([SiteBadges.BetaReader], [SiteBadges.Recommender])
                : new([SiteBadges.BetaReader, SiteBadges.Recommender], []))),
            $"UPDATE user_badges SET display_order = CASE badge_key WHEN '{SiteBadges.BetaReader}' THEN 0 ELSE 1 END",
            $"max(display_order) FILTER (WHERE badge_key = '{SiteBadges.BetaReader}'), max(display_order) FILTER (WHERE badge_key = '{SiteBadges.Recommender}') FROM user_badges",
            "(1,0)"),
        ["series"] = (
            (t, text) => t.CallAsync<ISeriesWriteService>(s => s.UpdateSeriesAsync(new() { SeriesId = t._seriesId, Name = "mine", Description = text })),
            "UPDATE series SET name = 'theirs', description = 'theirs'", "name, description FROM series", "(mine,mine)"),
        ["group"] = (
            (t, text) => t.CallAsync<IGroupWriteService>(s => s.UpdateGroupAsync(
                new() { GroupId = t._groupId, GroupName = "mine", Description = text, AudienceType = GroupAudienceType.SfwOnly })),
            $"UPDATE groups SET group_name = 'theirs', description = 'theirs', max_content_rating = {(int)Rating.M}",
            "group_name, description, max_content_rating FROM groups", $"(mine,mine,{(int)Rating.T})"),
        ["chapter's version, with its title"] = (
            (t, text) => t.CallAsync<IChapterWriteService>(s => s.UpdateChapterContentAsync(
                new() { ChapterContentId = t._contentId, Title = "mine", VersionName = "mine", ChapterText = $"<p>{text}</p>" })),
            "SELECT 1 FROM stories FOR NO KEY UPDATE; " +
            "UPDATE chapter_contents SET chapter_text = '<p>theirs too</p>', version_name = 'theirs', word_count = 2; UPDATE chapters SET title = 'theirs'",
            "title, version_name, chapter_text, word_count FROM chapters JOIN chapter_contents USING (chapter_id)", "(mine,mine,<p>mine</p>,1)"),
        ["chapter comment, with its spoiler mark"] = (
            (t, text) => t.CallAsync<ICommentWriteService>(s => s.EditCommentAsync(new() { CommentId = t._commentId, CommentText = $"<p>{text}</p>", IsSpoiler = true })),
            "UPDATE base_comments SET comment_text = '<p>theirs</p>'; UPDATE chapter_comments SET is_spoiler = false",
            "comment_text, is_spoiler FROM base_comments JOIN chapter_comments USING (comment_id)", "(<p>mine</p>,t)"),
    };

    public static TheoryData<string> FormNames => new(Forms.Keys);

    [Theory]
    [MemberData(nameof(FormNames))]
    public async Task AFormSavedTwiceAtOnce_IsWholeTheOneSavedLast(string name)
    {
        (Func<SimultaneousSaveTests, string, Task> save, string theirs, string stored, string mine) = Forms[name];
        await save(this, "before");

        await WhileUncommittedAsync(theirs, () => save(this, "mine"));

        string read = $"SELECT stored::text AS \"Value\" FROM (SELECT {stored}) AS stored";
        (await CallAsync<ApplicationDbContext, string>(db => db.Database.SqlQueryRaw<string>(read).SingleAsync())).Should().Be(mine);
    }

    private async Task<T> CallAsync<TService, T>(Func<TService, Task<T>> call) where TService : notnull
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await call(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private Task CallAsync<TService>(Func<TService, Task> call) where TService : notnull =>
        CallAsync<TService, bool>(async s =>
        {
            await call(s);
            return true;
        });
}
