using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A write that looks for a name or a row, finds none and stores its own meets a unique key (23505) when another
/// request stores that one in between. Each answers as it does when the other came first, never with a 500. That was
/// fixed for a few writes (2026-12-17) while tags, linked names, custom lists, series, saved selections, reveals and
/// badges still held the mistake, so every unique key of the model whose values a request brings is in one of two tables
/// here: <see cref="Writes"/> drives the writes that can lose it, the other's row interleaved on its own connection
/// just before theirs, and <see cref="NotDriven"/> holds the keys no case drives, each group with its reason. A new key
/// fails the inventory until it is placed; a new write to a key already here does not.
/// Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class UniqueKeyTakenMidWriteTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _actorId; // the active user, a moderator
    private int _baseTagId; // the species whose custom name "Riley" is linked
    private int _targetTagId;

    /// <summary>Keyed "table.columns · write".</summary>
    private static readonly Dictionary<string, Func<UniqueKeyTakenMidWriteTests, Task>> Writes = new()
    {
        ["tags.tag_name_lower+tag_type_id · CreateTag"] = t => t.RefusesAsync<ServerTagWriteService, TagValidationException>(
            "INSERT INTO tags", InsertTag("Silver"),
            s => s.CreateTagAsync(new() { TagName = "Silver", TagTypeId = TagTypeEnum.Character }), "A Character tag named \"Silver\" already exists."),
        ["tags.tag_name_lower+tag_type_id · CreateTag, in another case"] = async t =>
        {
            await t.RefusesAsync<ServerTagWriteService, TagValidationException>("INSERT INTO tags", InsertTag("silver"),
                s => s.CreateTagAsync(new() { TagName = "Silver", TagTypeId = TagTypeEnum.Character }), "A Character tag named \"Silver\" already exists.");
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM tags WHERE lower(tag_name) = 'silver'")).Should().Be(1);
        },
        ["tags.tag_name_lower+tag_type_id · UpdateTag"] = t => t.RefusesAsync<ServerTagWriteService, TagValidationException>(
            "UPDATE tags", InsertTag("silver"),
            s => s.UpdateTagAsync(new() { TagId = t._targetTagId, TagName = "Silver", TagTypeId = TagTypeEnum.Character }),
            "A Character tag named \"Silver\" already exists."),
        ["tags.tag_name_lower+tag_type_id · LinkGroup"] = async t =>
        {
            await t.RefusesAsync<ServerFanonWriteService, TagValidationException>("INSERT INTO tags", InsertTag("silver"),
                s => s.LinkGroupAsync(new("Riley", t._baseTagId, null, "Silver")),
                "A Character tag named \"Silver\" already exists.");
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM fanon_links")).Should().Be(0);
        },

        ["fanon_links.normalized_name+base_tag_id · LinkGroup"] = t => t.RefusesAsync<ServerFanonWriteService, TagValidationException>(
            "INSERT INTO fanon_links", $"INSERT INTO fanon_links (normalized_name, base_tag_id, target_tag_id, tag_type_id) VALUES ('riley', {t._baseTagId}, {t._targetTagId}, 0);",
            s => s.LinkGroupAsync(new("Riley", t._baseTagId, t._targetTagId)), "“Riley” on Species is already linked."),
        ["fanon_links.normalized_name+base_tag_id · LinkGroup, to the same new tag"] = t => t.RefusesAsync<ServerFanonWriteService, TagValidationException>(
            "INSERT INTO tags", $"""
                WITH made AS (INSERT INTO tags (tag_name, tag_type_id, is_fanon, allow_custom_name) VALUES ('Silver', 0, true, false) RETURNING tag_id)
                INSERT INTO fanon_links (normalized_name, base_tag_id, target_tag_id, tag_type_id) SELECT 'riley', {t._baseTagId}, tag_id, 0 FROM made;
                """,
            s => s.LinkGroupAsync(new("Riley", t._baseTagId, null, "Silver")), "“Riley” on Species is already linked."),

        ["tag_adoption_states.user_id+target_tag_id · LinkGroup"] = async t =>
        {
            // Four authors use the name. Before the invitation the first has a dismissal; at that moment another
            // moderator's invitation tells the first two, and the third dismisses the tag.
            int[] authors = [await t.SeedAuthorAsync(), await t.SeedAuthorAsync(), await t.SeedAuthorAsync(), await t.SeedAuthorAsync()];
            await t.ExecuteAsync($"INSERT INTO tag_adoption_states (user_id, target_tag_id, is_dismissed) VALUES ({authors[0]}, {t._targetTagId}, true);");
            await t.InterleaveAsync<ServerFanonWriteService>("INSERT INTO tag_adoption_states", $"""
                INSERT INTO tag_adoption_states (user_id, target_tag_id, date_notified, is_dismissed)
                VALUES ({authors[0]}, {t._targetTagId}, now(), false), ({authors[1]}, {t._targetTagId}, now(), false), ({authors[2]}, {t._targetTagId}, NULL, true)
                ON CONFLICT (user_id, target_tag_id) DO UPDATE SET date_notified = EXCLUDED.date_notified;
                """,
                async s => (await s.LinkGroupAsync(new("Riley", t._baseTagId, t._targetTagId)))
                    .Should().Be(2, "the other invitation told the first two"));

            using IServiceScope scope = t.Factory.Services.CreateScope();
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Notifications.Where(n => n.NotificationTypeId == NotificationTypeEnum.TagUpdateSuggestion).Select(n => n.RecipientUserId).ToListAsync())
                .Should().BeEquivalentTo(authors[2..]);
            (await db.TagAdoptionStates.OrderBy(s => s.UserId).Select(s => new { Told = s.DateNotified != null, s.IsDismissed }).ToListAsync())
                .Should().Equal(new { Told = true, IsDismissed = true }, new { Told = true, IsDismissed = false },
                    new { Told = true, IsDismissed = true }, new { Told = true, IsDismissed = false });
        },

        ["custom_lists.user_id+list_name_lower · CreateList"] = t => t.RefusesAsync<ServerCustomListWriteService, CustomListValidationException>(
            "INSERT INTO custom_lists", t.InsertList("mine"), s => s.CreateListAsync("Mine", isPublic: false), "*already have a list named*"),
        ["custom_lists.user_id+list_name_lower · RenameList"] = async t =>
        {
            int listId = await t.WithAsync<ICustomListWriteService, int>(s => s.CreateListAsync("Old", isPublic: false));
            await t.RefusesAsync<ServerCustomListWriteService, CustomListValidationException>(
                "UPDATE custom_lists", t.InsertList("mine"), s => s.RenameListAsync(listId, "Mine"), "*already have a list named*");
        },
        ["custom_lists.user_id+list_name_lower · CloneList"] = async t =>
        {
            int listId = await t.WithAsync<ICustomListWriteService, int>(s => s.CreateListAsync("Mine", isPublic: false));
            int cloneId = 0;
            await t.InterleaveAsync<ServerCustomListWriteService>("INSERT INTO custom_lists", t.InsertList("mine (Copy)"),
                async s => cloneId = await s.CloneListAsync(listId));
            await t.NameOfAsync($"SELECT list_name AS \"Value\" FROM custom_lists WHERE custom_list_id = {cloneId}", "Mine (copy 2)");
        },

        ["series.author_id+name_lower · CreateSeries"] = t => t.RefusesAsync<ServerSeriesWriteService, SeriesValidationException>(
            "INSERT INTO series", t.InsertSeries("saga"), s => s.CreateSeriesAsync(new() { Name = "Saga" }), "You already have a series named \"Saga\"."),
        ["series.author_id+name_lower · UpdateSeries"] = async t =>
        {
            int seriesId = await t.WithAsync<ISeriesWriteService, int>(s => s.CreateSeriesAsync(new() { Name = "Old" }));
            await t.RefusesAsync<ServerSeriesWriteService, SeriesValidationException>("UPDATE series", t.InsertSeries("saga"),
                s => s.UpdateSeriesAsync(new() { SeriesId = seriesId, Name = "Saga" }), "You already have a series named \"Saga\".");
        },

        ["saved_tag_selections.user_id+nickname_lower · Create"] = t => t.RefusesAsync<ServerSavedTagSelectionWriteService, SavedTagSelectionValidationException>(
            "INSERT INTO saved_tag_selections", t.InsertSelection("mine"), s => s.CreateAsync(t.Selection("Mine")), "*already have a saved selection named*"),
        ["saved_tag_selections.user_id+nickname_lower · Update"] = async t =>
        {
            int id = await t.WithAsync<ISavedTagSelectionWriteService, int>(s => s.CreateAsync(t.Selection("Old")));
            await t.RefusesAsync<ServerSavedTagSelectionWriteService, SavedTagSelectionValidationException>("UPDATE saved_tag_selections", t.InsertSelection("mine"),
                s => s.UpdateAsync(id, new() { Nickname = "Mine" }), "*already have a saved selection named*");
        },
        ["saved_tag_selections.user_id+nickname_lower · CopyPublicSelection"] = async t =>
        {
            int id = await t.WithAsync<ISavedTagSelectionWriteService, int>(s => s.CreateAsync(t.Selection("Mine")));
            int copyId = 0;
            await t.InterleaveAsync<ServerSavedTagSelectionWriteService>("INSERT INTO saved_tag_selections", t.InsertSelection("mine (Copy)"),
                async s => copyId = await s.CopyPublicSelectionAsync(id));
            await t.NameOfAsync($"SELECT nickname AS \"Value\" FROM saved_tag_selections WHERE saved_tag_selection_id = {copyId}", "Mine (copy 2)");
        },

        ["user_content_reveals.user_id+entity_type+entity_id · Record"] = async t =>
        {
            int storyId = await t.SeedStoryAsync();
            await t.InterleaveAsync<ContentRevealRecorder>("INSERT INTO user_content_reveals",
                $"INSERT INTO user_content_reveals (user_id, entity_type, entity_id, date_revealed) VALUES ({t._actorId}, {(short)RevealedEntityType.Story}, {storyId}, now());",
                s => s.RecordAsync(RevealedEntityType.Story, storyId));
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM user_content_reveals")).Should().Be(1);
        },
        ["user_badges.user_id+badge_key · Award"] = async t =>
        {
            await t.InterleaveAsync<ServerBadgeWriteService>("INSERT INTO user_badges",
                $"INSERT INTO user_badges (user_id, badge_key, display_order, earned_count) VALUES ({t._actorId}, '{SiteBadges.Recommender}', 1, 1);",
                async s => (await s.AwardAsync(t._actorId, SiteBadges.Recommender, 2)).Should().BeFalse());
            (await t.CountAsync($"SELECT earned_count AS \"Value\" FROM user_badges")).Should().Be(2, "the second award brings the count up to date");
        },
        ["user_badges.user_id+badge_key · Award, its count read before the other's"] = async t =>
        {
            await t.SeedUserStatAsync(t._actorId, s => s.RecommendationSuccessesEarned = 1);
            await t.InterleaveAsync<ServerBadgeWriteService>("INSERT INTO user_badges", $"""
                UPDATE user_stats SET recommendation_successes_earned = 2 WHERE user_id = {t._actorId};
                INSERT INTO user_badges (user_id, badge_key, display_order, earned_count) VALUES ({t._actorId}, '{SiteBadges.Recommender}', 1, 2);
                """,
                async s => (await s.AwardAsync(t._actorId, SiteBadges.Recommender, 1)).Should().BeFalse());
            (await t.CountAsync($"SELECT earned_count AS \"Value\" FROM user_badges")).Should().Be(2, "the counter stands at 2");
        },

        // The code is random, so its key's refusal is thrown in place of a statement that meets it.
        ["AspNetUsers.verification_code · EnsureMyVerificationCode"] = async t =>
        {
            InterleavingCommandInterceptor interceptor = new(t.ConnectionString, "UPDATE \"AspNetUsers\"",
                failWith: new PostgresException("The code is taken.", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation), interceptReaders: true);
            string code = "";
            await t.RunAsync<ServerExternalVerificationWriteService>(interceptor, async s => code = await s.EnsureMyVerificationCodeAsync());
            await t.NameOfAsync($"SELECT verification_code AS \"Value\" FROM \"AspNetUsers\" WHERE id = {t._actorId}", code);
        },
    };

    private static readonly string[] NotDriven =
    [
        // The insert yields to the row already there (ON CONFLICT).
        "blog_post_likes.blog_post_id+user_id", "comment_likes.comment_id+user_id", "create_answers.request_hash", "custom_list_entries.list_id+story_id",
        "followed_users.user_id+followed_user_id", "group_members.user_id+group_id", "recommendation_likes.user_id+recommendation_id",
        "recommendation_successes.user_id+recommendation_id", "series_entries.series_id+story_id", "site_daily_stats.stat_date",
        "site_settings.setting_key", "story_acknowledgments.story_id+acknowledged_user_id+acknowledgment_role_id",
        "story_lineages.source_story_id+target_story_id+relationship_type_id", "user_chapter_interactions.user_id+chapter_id",
        "user_external_identities.user_id+external_platform_id", "user_notification_settings.user_id+notification_type_id", "user_profiles.user_id",
        "user_story_interaction_dates.user_id+story_id",
        "user_story_interaction_filter_settings.user_id+search_mode_key+user_story_interaction_filter_key",
        "user_story_interactions.user_id+story_id", "vouches.vouching_user_id+vouched_user_id",

        // The write catches its key by name and refuses, starts over or takes it for done: AccountKeyTakenMidSaveTests,
        // ExternalLoginRegistrationTests, GroupCreateIntegrityTests, GroupFolderIntegrityTests, ModerationIntegrityTests,
        // CounterSymmetryTests.
        "AspNetUserLogins.login_provider+provider_key", "AspNetUserPasskeys.credential_id", "AspNetUserTokens.user_id+login_provider+name",
        "AspNetUsers.normalized_email", "AspNetUsers.normalized_user_name", "groups.group_name", "group_folders.group_id+parent_folder_id+name",
        "group_stories.group_id+story_id", "recommendations.recommender_id+story_id",
        "reports.reporter_user_id+reported_entity_type+reported_entity_id", "user_story_recommendation_sources.user_id+story_id",

        // Looked for under a lock that every write to the rows takes first, on the row they belong to or on all bookings.
        "chapter_contents.chapter_id+sort_order", "chapters.story_id+chapter_number", "community_spotlights.slot_id",
        "group_folder_group_story.group_folders_group_folder_id+group_stories_group_story_id",
        "poll_options.poll_id+sort_order", "poll_options.poll_id+text", "poll_votes.poll_option_id+user_id",
        "poll_votes.single_choice_poll_id+user_id", "saved_tag_selection_entries.saved_tag_selection_id+tag_id",
        "story_arcs.story_id+start_chapter_number", "story_arcs.story_id+title", "story_characters.story_id+character_tag_id+custom_name",
        "story_external_links.story_id+url", "story_tags.story_id+tag_id",

        // Stored only with its parent, by the save that makes it.
        "conversation_participants.conversation_id+user_id", "recommendation_details.recommendation_id",
        "story_character_pairing_members.story_character_pairing_id+story_character_id", "story_details.story_id", "story_listings.story_id",

        // The next free slug is taken: StoryWriteServiceTests.
        "story_details.slug",

        // The nightly recount alone stores one.
        "user_stats.user_id",

        // Lookup rows, and rows no request stores.
        "AspNetRoles.normalized_name", "AspNetUserRoles.user_id+role_id", "badges.badge_key", "badges.display_name",
        "beta_readers.story_id+beta_reader_user_id", "co_authors.story_id+co_author_user_id",
        "default_user_story_interaction_filter_settings.search_mode_key+user_story_interaction_filter_key", "external_platforms.name",
        "notification_categories.category_name", "notification_categories.notification_category_id", "notification_types.display_name",
        "notification_types.notification_type_id", "recommendation_statuses.status_name", "report_reasons.reason_name",
        "report_statuses.report_status_id", "report_statuses.status_name", "search_modes.name", "search_modes.search_mode_key",
        "story_statuses.story_status_id", "tag_types.tag_type_id", "tag_types.type_name", "themes.name", "themes.slug",
        "user_story_interaction_filter_types.name", "user_story_interaction_filter_types.user_story_interaction_filter_key",
    ];

    public static TheoryData<string> WriteNames => new(Writes.Keys);

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _actorId = await SeedUserAsync();
        SetActiveUser(FakeActiveUserContext.Moderator(_actorId));

        Tag species = new() { TagName = "Species", TagTypeId = TagTypeEnum.Character, AllowCustomName = true };
        Tag target = new() { TagName = "Riley (Saga)", TagTypeId = TagTypeEnum.Character };
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Tags.AddRange(species, target);
        await db.SaveChangesAsync();
        (_baseTagId, _targetTagId) = (species.TagId, target.TagId);
    }

    [Theory]
    [MemberData(nameof(WriteNames))]
    public Task KeyTakenBeforeTheSave_AnswersAsIfTheOtherCameFirst(string name) => Writes[name](this);

    [Fact]
    public void EveryUniqueKeyARequestCanBring_IsInOneTable()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IEnumerable<string> keys = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Model.GetRelationalModel().Tables
            .SelectMany(t => t.UniqueConstraints.Select(key => key.Columns).Concat(t.Indexes.Where(i => i.IsUnique).Select(i => i.Columns))
                // An id the database gives, alone or in a key made for a foreign key, is never taken.
                .Where(columns => !columns.Any(c => c.PropertyMappings.Any(m => m.Property.ValueGenerated == ValueGenerated.OnAdd)))
                .Select(columns => $"{t.Name}.{string.Join('+', columns.Select(c => c.Name))}"));

        Writes.Keys.Select(name => name.Split(" · ")[0]).Distinct().Concat(NotDriven).Should().BeEquivalentTo(keys);
    }

    private static string InsertTag(string name) =>
        $"INSERT INTO tags (tag_name, tag_type_id, is_fanon, allow_custom_name) VALUES ('{name}', 0, false, false);";

    private string InsertList(string name) =>
        $"INSERT INTO custom_lists (user_id, list_name, is_public) VALUES ({_actorId}, '{name}', false);";

    private string InsertSeries(string name) => $"INSERT INTO series (author_id, name) VALUES ({_actorId}, '{name}');";

    private string InsertSelection(string name) =>
        $"INSERT INTO saved_tag_selections (user_id, nickname, is_public) VALUES ({_actorId}, '{name}', false);";

    private SavedTagSelectionInput Selection(string nickname) => new(nickname, null, IsPublic: false, [_baseTagId], []);

    /// <summary>An author with a story whose character is a species named "Riley".</summary>
    private async Task<int> SeedAuthorAsync()
    {
        int authorId = await SeedUserAsync();
        int storyId = await SeedStoryAsync(authorId);
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.StoryCharacters.Add(new StoryCharacter
        {
            StoryId = storyId, CharacterTagId = _baseTagId, Priority = TagPriority.Supporting, IsOc = true, CustomName = "Riley",
        });
        await db.SaveChangesAsync();
        return authorId;
    }

    private async Task<T> WithAsync<TService, T>(Func<TService, Task<T>> call) where TService : notnull
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await call(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private async Task NameOfAsync(FormattableString sql, string expected)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.SqlQuery<string>(sql).SingleAsync()).Should().Be(expected);
    }

    private Task RefusesAsync<TService, TException>(string marker, string otherSql, Func<TService, Task> write, string message)
        where TService : notnull where TException : Exception =>
        InterleaveAsync<TService>(marker, otherSql, async s =>
            (await FluentActions.Awaiting(() => write(s)).Should().ThrowAsync<TException>()).WithMessage(message));

    /// <summary>Runs the write with <paramref name="otherSql"/> committed on another connection just before the first
    /// command that contains <paramref name="marker"/>.</summary>
    private Task InterleaveAsync<TService>(string marker, string otherSql, Func<TService, Task> write) where TService : notnull =>
        RunAsync(new InterleavingCommandInterceptor(ConnectionString, marker, interleavedSql: otherSql, interceptReaders: true), write);

    private async Task RunAsync<TService>(InterleavingCommandInterceptor interceptor, Func<TService, Task> write) where TService : notnull
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        (TService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<TService>(scope, ConnectionString, interceptor);
        await using (writeDb)
            await write(svc);
        interceptor.Fired.Should().BeTrue();
    }
}
