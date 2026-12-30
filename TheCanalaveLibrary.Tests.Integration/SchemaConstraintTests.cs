using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// The database's own guarantees, written around the service layer (WU-SchemaHardening):
/// every CHECK in <c>DocumentedChecks</c>, the group-folder
/// self-FK and its NULLS NOT DISTINCT name index, <c>group_stories</c>' uniqueness (owner ruling) and the filter
/// settings' natural key. Each test runs one raw statement that a writer which skipped the service
/// would run, and asserts the exact SQLSTATE and constraint name, so a later migration that drops or
/// renames one fails here. The inventory test compares the catalog's CHECK set with the documented one:
/// a nuke-and-rebuild that lost a constraint, or a new one nobody documented, fails it.
/// <para>
/// <b>Per-test seeding:</b> users via <c>SeedUserAsync</c>, stories via <c>SeedStoryAsync</c>, a group
/// and its folder via <see cref="IGroupWriteService"/> (the creator becomes Admin), tags inline through
/// <see cref="ApplicationDbContext"/> with a <c>HasData</c> tag type (the <c>FanonPipelineTests</c>
/// pattern). Lookup keys (lineage type 1, search modes, filter kinds) are <c>HasData</c> rows Respawn
/// keeps. Every violating statement runs on its own autocommit connection.
/// </para>
/// Tier: Integration (Testcontainers Postgres; the migrations under test are the schema).
/// </summary>
[Collection("Postgres")]
public class SchemaConstraintTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    /// <summary>The documented CHECK set, its one list: layer1-data-model.md §"CHECK constraints" says to add each new CHECK here.</summary>
    private static readonly string[] DocumentedChecks =
    [
        "ck_base_polls_anonymity_mode",
        "ck_base_polls_dates",
        "ck_base_polls_results_visibility",
        "ck_chapter_contents_rating",
        "ck_chapters_first_published_date",
        "ck_fanon_links_no_self",
        "ck_followed_users_no_self",
        "ck_group_blog_posts_rating",
        "ck_group_folders_max_rating",
        "ck_group_folders_no_self",
        "ck_groups_audience_rating",
        "ck_groups_max_content_rating",
        "ck_profile_blog_posts_rating",
        "ck_reports_moderator_action",
        "ck_reports_reported_entity_type",
        "ck_site_settings_value",
        "ck_spotlight_slots_max_story_rating",
        "ck_spotlight_slots_source",
        "ck_stories_published_date",
        "ck_stories_rating",
        "ck_story_arcs_bounds",
        "ck_story_character_pairings_pairing_type",
        "ck_story_character_pairings_priority",
        "ck_story_characters_priority",
        "ck_story_details_post_approval_status",
        "ck_story_lineages_no_self",
        "ck_story_tags_priority",
        "ck_user_chapter_interactions_read_progress",
        "ck_user_content_reveals_entity_type",
        "ck_users_allow_private_messages",
        "ck_users_allow_profile_comments",
        "ck_users_default_pagination_size",
        "ck_users_default_search_sort",
        "ck_users_default_story_rating",
        "ck_users_font_name",
        "ck_users_font_size",
        "ck_users_line_height",
        "ck_users_profile_visibility",
        "ck_users_reading_background",
        "ck_users_saved_tag_selection_sort",
        "ck_users_suspension",
        "ck_users_text_width",
        "ck_vouches_no_self",
    ];

    [Fact]
    public async Task TheCatalogsCheckConstraints_AreExactlyTheDocumentedSet()
    {
        List<string> actual = [];
        await using NpgsqlConnection conn = new(ConnectionString);
        await conn.OpenAsync();
        // conrelid <> 0 leaves out domain checks (information_schema's own); NOT NULL is contype 'n'.
        await using NpgsqlCommand cmd = new("""
            SELECT conname FROM pg_constraint
             WHERE contype = 'c' AND conrelid <> 0 AND connamespace = 'public'::regnamespace
            """, conn);
        await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync())
            while (await reader.ReadAsync())
                actual.Add(reader.GetString(0));

        actual.Should().BeEquivalentTo(DocumentedChecks);
    }

    /// <summary>The enum columns that need no check: no request sets one, and the server's code names each value it writes.</summary>
    private static readonly string[] EnumColumnsOnlyTheServerSets =
    [
        "AspNetUsers.account_status",
        "group_members.role",
        "site_blog_posts.rating",
        "spotlight_slots.status",
        "story_acknowledgments.status_id",
        "story_external_links.verification_status",
        "story_lineages.status_id",
        "user_external_identities.verification_status",
    ];

    /// <summary>
    /// An enum binds from any integer, and its column stores it. That was fixed a few columns at a time (a story's
    /// overlays, the user settings) while others still held the mistake, so a new enum column fails here until
    /// its configuration declares a <c>DefinedEnum.In</c> check, it names a lookup row, or it is listed above.
    /// </summary>
    [Fact]
    public void EveryEnumColumn_HasACheckALookupRowOrAReason()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IModel model = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().GetService<IDesignTimeModel>().Model;

        IEnumerable<string> withoutCheck =
            from entity in model.GetEntityTypes()
            from property in entity.GetDeclaredProperties()
                .Concat(entity.GetDeclaredComplexProperties().SelectMany(c => c.ComplexType.GetProperties()))
            let type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType
            where type.IsEnum && !property.IsForeignKey()
                && !(entity.FindPrimaryKey()?.Properties is [var key] && key == property) // the lookup row itself
            let column = property.DeclaringType is IComplexType json
                ? $"({json.GetContainerColumnName()}->>'{property.Name}')::int"
                : property.GetColumnName()
            let check = $"{column} IN ({string.Join(", ", Enum.GetValuesAsUnderlyingType(type).Cast<object>())})"
            where entity.GetCheckConstraints().All(c => c.Sql != check)
            select $"{entity.GetTableName()}.{column}";

        withoutCheck.Should().BeEquivalentTo(EnumColumnsOnlyTheServerSets);
    }

    // ── CHECK constraints (23514) ──────────────────────────────────────────────────

    [Fact]
    public async Task StoryArcs_InvertedRange_IsRefused()
    {
        int storyId = await SeedStoryAsync();

        await ExpectViolationAsync(
            $"INSERT INTO story_arcs (story_id, title, start_chapter_number, end_chapter_number) VALUES ({storyId}, 'Backwards', 5, 2)",
            PostgresErrorCodes.CheckViolation, "ck_story_arcs_bounds");
    }

    [Fact]
    public async Task Stories_PublishedStatusWithoutAPublishDate_IsRefused()
    {
        int storyId = await SeedStoryAsync(status: StoryStatusEnum.Completed);

        await ExpectViolationAsync(
            $"UPDATE stories SET published_date = NULL WHERE story_id = {storyId}",
            PostgresErrorCodes.CheckViolation, "ck_stories_published_date");
    }

    [Fact]
    public async Task Stories_UnpublishedStatusesMayKeepOrLackADate()
    {
        // One direction only: a draft has no date, and an unpublished story keeps its original one.
        int draftId = await SeedStoryAsync(status: StoryStatusEnum.Draft);
        int unpublishedId = await SeedStoryAsync(status: StoryStatusEnum.InProgress);

        await ExecuteAsync($"UPDATE stories SET story_status_id = {(short)StoryStatusEnum.Draft} WHERE story_id = {unpublishedId}");
        await ExecuteAsync($"UPDATE stories SET story_status_id = {(short)StoryStatusEnum.Rejected} WHERE story_id = {draftId}");
    }

    [Fact]
    public async Task Chapters_PublishedWithoutAFirstPublishDate_IsRefused()
    {
        int storyId = await SeedStoryAsync();

        await ExpectViolationAsync(
            $"INSERT INTO chapters (story_id, chapter_number, title, is_published, version_count) VALUES ({storyId}, 1, 'Ch', true, 1)",
            PostgresErrorCodes.CheckViolation, "ck_chapters_first_published_date");
        // An unpublished chapter may keep its anchor (owner ruling: never moved).
        await ExecuteAsync(
            $"INSERT INTO chapters (story_id, chapter_number, title, is_published, version_count, first_published_date) VALUES ({storyId}, 2, 'Ch', false, 1, now())");
    }

    [Fact]
    public async Task FollowedUsers_SelfFollow_IsRefused()
    {
        int userId = await SeedUserAsync("SelfFollower");

        await ExpectViolationAsync(
            $"INSERT INTO followed_users (user_id, followed_user_id, receive_alerts) VALUES ({userId}, {userId}, false)",
            PostgresErrorCodes.CheckViolation, "ck_followed_users_no_self");
    }

    [Fact]
    public async Task Vouches_SelfVouch_IsRefused()
    {
        int userId = await SeedUserAsync("SelfVoucher");

        await ExpectViolationAsync(
            $"INSERT INTO vouches (vouching_user_id, vouched_user_id) VALUES ({userId}, {userId})",
            PostgresErrorCodes.CheckViolation, "ck_vouches_no_self");
    }

    [Fact]
    public async Task StoryLineages_SelfLineage_IsRefused()
    {
        int storyId = await SeedStoryAsync();

        await ExpectViolationAsync(
            $"INSERT INTO story_lineages (source_story_id, target_story_id, relationship_type_id, status_id) VALUES ({storyId}, {storyId}, 1, 0)",
            PostgresErrorCodes.CheckViolation, "ck_story_lineages_no_self");
    }

    [Fact]
    public async Task FanonLinks_LinkToItsOwnBaseTag_IsRefused()
    {
        int tagId;
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Tag tag = new() { TagName = $"Species-{Guid.NewGuid():N}"[..20], TagTypeId = TagTypeEnum.Character, AllowCustomName = true };
            db.Tags.Add(tag);
            await db.SaveChangesAsync();
            tagId = tag.TagId;
        }

        await ExpectViolationAsync(
            $"INSERT INTO fanon_links (normalized_name, base_tag_id, target_tag_id) VALUES ('oc', {tagId}, {tagId})",
            PostgresErrorCodes.CheckViolation, "ck_fanon_links_no_self");
    }

    /// <summary>A link's two tags are of its one type, and stay so while it names them.</summary>
    [Fact]
    public async Task FanonLinks_TagsOfTwoTypes_IsRefused()
    {
        Tag species = new() { TagName = "Species", TagTypeId = TagTypeEnum.Character };
        Tag character = new() { TagName = "Riley", TagTypeId = TagTypeEnum.Character };
        Tag setting = new() { TagName = "Orre", TagTypeId = TagTypeEnum.Setting };
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.AddRange(species, character, setting);
            await db.SaveChangesAsync();
        }

        await ExpectViolationAsync(
            $"INSERT INTO fanon_links (normalized_name, base_tag_id, target_tag_id, tag_type_id) VALUES ('oc', {species.TagId}, {setting.TagId}, 0)",
            PostgresErrorCodes.ForeignKeyViolation, "fk_fanon_links_tags_target_tag_id_tag_type_id");
        await ExpectViolationAsync(
            $"INSERT INTO fanon_links (normalized_name, base_tag_id, target_tag_id, tag_type_id) VALUES ('oc', {species.TagId}, {setting.TagId}, 1)",
            PostgresErrorCodes.ForeignKeyViolation, "fk_fanon_links_tags_base_tag_id_tag_type_id");

        await ExecuteAsync(
            $"INSERT INTO fanon_links (normalized_name, base_tag_id, target_tag_id, tag_type_id) VALUES ('oc', {species.TagId}, {character.TagId}, 0)");
        await ExpectViolationAsync($"UPDATE tags SET tag_type_id = 1 WHERE tag_id = {species.TagId}",
            PostgresErrorCodes.ForeignKeyViolation, "fk_fanon_links_tags_base_tag_id_tag_type_id");
        await ExpectViolationAsync($"UPDATE tags SET tag_type_id = 1 WHERE tag_id = {character.TagId}",
            PostgresErrorCodes.ForeignKeyViolation, "fk_fanon_links_tags_target_tag_id_tag_type_id");
    }

    /// <summary>A story's characters are character tags and its other tags are not, and both stay so while it has them.</summary>
    [Fact]
    public async Task StoryRows_TagOfTheOtherKind_IsRefused()
    {
        int storyId = await SeedStoryAsync();
        Tag character = new() { TagName = "Riley", TagTypeId = TagTypeEnum.Character };
        Tag setting = new() { TagName = "Orre", TagTypeId = TagTypeEnum.Setting };
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.AddRange(character, setting);
            await db.SaveChangesAsync();
        }
        string Character(int tagId) => $"INSERT INTO story_characters (story_id, character_tag_id, priority, is_oc) VALUES ({storyId}, {tagId}, 0, false)";
        string Other(int tagId) => $"INSERT INTO story_tags (story_id, tag_id, priority) VALUES ({storyId}, {tagId}, 0)";
        string Retype(int tagId, TagTypeEnum type) => $"UPDATE tags SET tag_type_id = {(short)type} WHERE tag_id = {tagId}";

        await ExpectViolationAsync(Character(setting.TagId),
            PostgresErrorCodes.ForeignKeyViolation, "fk_story_characters_tags_character_tag_id_is_character");
        await ExpectViolationAsync(Other(character.TagId),
            PostgresErrorCodes.ForeignKeyViolation, "fk_story_tags_tags_tag_id_is_character");

        await ExecuteAsync(Character(character.TagId));
        await ExecuteAsync(Other(setting.TagId));
        await ExpectViolationAsync(Retype(character.TagId, TagTypeEnum.Setting),
            PostgresErrorCodes.ForeignKeyViolation, "fk_story_characters_tags_character_tag_id_is_character");
        await ExpectViolationAsync(Retype(setting.TagId, TagTypeEnum.Character),
            PostgresErrorCodes.ForeignKeyViolation, "fk_story_tags_tags_tag_id_is_character");
        await ExecuteAsync(Retype(setting.TagId, TagTypeEnum.Genre));
    }

    [Fact]
    public async Task StoryOverlayRows_PriorityOrPairingTypeOutsideItsEnum_IsRefused()
    {
        int storyId = await SeedStoryAsync();
        int settingId, characterId;
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Tag setting = new() { TagName = $"Place-{Guid.NewGuid():N}"[..20], TagTypeId = TagTypeEnum.Setting };
            Tag character = new() { TagName = $"Species-{Guid.NewGuid():N}"[..20], TagTypeId = TagTypeEnum.Character };
            db.Tags.AddRange(setting, character);
            await db.SaveChangesAsync();
            (settingId, characterId) = (setting.TagId, character.TagId);
        }

        await ExpectViolationAsync(
            $"INSERT INTO story_tags (story_id, tag_id, priority) VALUES ({storyId}, {settingId}, 7)",
            PostgresErrorCodes.CheckViolation, "ck_story_tags_priority");
        await ExpectViolationAsync(
            $"INSERT INTO story_characters (story_id, character_tag_id, priority, is_oc) VALUES ({storyId}, {characterId}, 7, false)",
            PostgresErrorCodes.CheckViolation, "ck_story_characters_priority");
        await ExpectViolationAsync(
            $"INSERT INTO story_character_pairings (story_id, pairing_type, priority) VALUES ({storyId}, 0, 7)",
            PostgresErrorCodes.CheckViolation, "ck_story_character_pairings_priority");
        await ExpectViolationAsync(
            $"INSERT INTO story_character_pairings (story_id, pairing_type, priority) VALUES ({storyId}, 7, 0)",
            PostgresErrorCodes.CheckViolation, "ck_story_character_pairings_pairing_type");
    }

    [Fact]
    public async Task EnumColumnsARequestSets_OutsideTheirEnum_AreRefused()
    {
        int userId = await SeedUserAsync("Sender");
        int storyId = await SeedStoryAsync(userId);
        int chapterId = await SeedChapterAsync(storyId);
        (int groupId, _) = await SeedGroupWithFolderAsync("Rated");
        await SeedProfileBlogPostAsync(userId);
        await SeedReportAsync(ReportedEntityType.Story, storyId, userId);
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.AddRange(
                new ChapterContent { ChapterId = chapterId, ChapterText = "<p>text</p>" },
                new GroupBlogPost { GroupId = groupId, AuthorId = userId, Title = "Post", Content = "<p>body</p>" },
                new SitePoll { OwnerId = userId, PollName = "Poll" },
                new SpotlightSlot { GrantedToUserId = userId },
                new UserContentReveal { UserId = userId, EntityType = RevealedEntityType.Story, EntityId = storyId, DateRevealed = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        // Each table holds a row by now: an update of an empty one would violate nothing, and fail here.
        foreach ((string table, string column) in new[]
        {
            ("stories", "rating"), ("story_details", "post_approval_status"), ("chapter_contents", "rating"),
            ("profile_blog_posts", "rating"), ("group_blog_posts", "rating"),
            ("base_polls", "results_visibility"), ("base_polls", "anonymity_mode"),
            ("groups", "audience_rating"), ("groups", "max_content_rating"), ("group_folders", "max_rating"),
            ("spotlight_slots", "source"), ("spotlight_slots", "max_story_rating"),
            ("reports", "reported_entity_type"), ("user_content_reveals", "entity_type"),
        })
        foreach (int value in new[] { -1, 99 })
            await ExpectViolationAsync($"UPDATE {table} SET {column} = {value}",
                PostgresErrorCodes.CheckViolation, $"ck_{table}_{column}");

        await ExecuteAsync("UPDATE chapter_contents SET rating = NULL"); // the story's own rating
    }

    [Fact]
    public async Task UserChapterInteractions_ReadProgressOutsideZeroToOne_IsRefused()
    {
        int userId = await SeedUserAsync("Reader");
        int chapterId = await SeedChapterAsync(await SeedStoryAsync());
        string Insert(string progress) =>
            "INSERT INTO user_chapter_interactions (user_id, chapter_id, is_read, read_progress, last_interaction_date) " +
            $"VALUES ({userId}, {chapterId}, false, {progress}, now())";

        foreach (string progress in new[] { "1.5", "-0.1", "'NaN'" })
            await ExpectViolationAsync(Insert(progress), PostgresErrorCodes.CheckViolation, "ck_user_chapter_interactions_read_progress");
        await ExecuteAsync(Insert("1"));
    }

    [Fact]
    public async Task GroupFolders_OwnParent_IsRefused()
    {
        (_, int folderId) = await SeedGroupWithFolderAsync("Loop");

        await ExpectViolationAsync(
            $"UPDATE group_folders SET parent_folder_id = group_folder_id WHERE group_folder_id = {folderId}",
            PostgresErrorCodes.CheckViolation, "ck_group_folders_no_self");
    }

    [Fact]
    public async Task BasePolls_ClosingBeforeOpening_IsRefused()
    {
        int ownerId = await SeedUserAsync("PollOwner");

        await ExpectViolationAsync(
            "INSERT INTO base_polls (owner_id, poll_name, date_opened, date_closed, allow_multiple, results_visibility, anonymity_mode) " +
            $"VALUES ({ownerId}, 'Backwards', now(), now() - interval '1 day', false, 0, 0)",
            PostgresErrorCodes.CheckViolation, "ck_base_polls_dates");
    }

    [Fact]
    public async Task SiteSettings_AValueOutsideItsKeysRange_IsRefused()
    {
        foreach (SiteSettingDefinition setting in SiteSettingKeys.All)
        foreach (int value in new[] { setting.Min - 1, setting.Max + 1 })
            await ExpectViolationAsync(
                $"INSERT INTO site_settings (setting_key, value) VALUES ('{setting.Key}', '{value}')",
                PostgresErrorCodes.CheckViolation, "ck_site_settings_value");
    }

    [Fact]
    public async Task Users_SuspensionDateWhileNotSuspended_IsRefused()
    {
        int userId = await SeedUserAsync("Warned");

        await ExpectViolationAsync(
            $"UPDATE \"AspNetUsers\" SET account_status = {(short)AccountStatusEnum.Warned}, suspended_until_utc = now() + interval '1 day' WHERE id = {userId}",
            PostgresErrorCodes.CheckViolation, "ck_users_suspension");
    }

    [Fact]
    public async Task Users_DefaultPaginationSizeOutsideOneToTheCeiling_IsRefused()
    {
        int userId = await SeedUserAsync("Pager");
        string Update(int size) =>
            $"UPDATE \"AspNetUsers\" SET reader_settings = jsonb_set(reader_settings, '{{DefaultPaginationSize}}', '{size}') WHERE id = {userId}";

        foreach (int size in new[] { 0, Paging.MaxSize + 1 })
            await ExpectViolationAsync(Update(size), PostgresErrorCodes.CheckViolation, "ck_users_default_pagination_size");
        await ExecuteAsync(Update(Paging.MaxSize));
    }

    [Theory]
    [InlineData("reader_settings", "FontSize", "ck_users_font_size", new[] { "11", "33" }, new[] { "12", "32" })]
    [InlineData("reader_settings", "LineHeight", "ck_users_line_height", new[] { "0.9", "3.1" }, new[] { "1", "3" })]
    [InlineData("reader_settings", "TextWidth", "ck_users_text_width", new[] { "399", "1401" }, new[] { "400", "1400" })]
    [InlineData("reader_settings", "DefaultSearchSort", "ck_users_default_search_sort", new[] { "-1", "5" }, new[] { "0", "4" })]
    [InlineData("reader_settings", "ReadingBackground", "ck_users_reading_background", new[] { "-1", "4" }, new[] { "0", "3" })]
    [InlineData("reader_settings", "SavedTagSelectionSort", "ck_users_saved_tag_selection_sort", new[] { "-1", "4" }, new[] { "0", "3" })]
    [InlineData("privacy_settings", "ProfileVisibility", "ck_users_profile_visibility", new[] { "-1", "3" }, new[] { "0", "2" })]
    [InlineData("privacy_settings", "AllowProfileComments", "ck_users_allow_profile_comments", new[] { "-1", "4" }, new[] { "0", "3" })]
    [InlineData("privacy_settings", "AllowPrivateMessages", "ck_users_allow_private_messages", new[] { "-1", "4" }, new[] { "0", "3" })]
    [InlineData("author_settings", "DefaultStoryRating", "ck_users_default_story_rating", new[] { "-1", "3" }, new[] { "0", "2" })]
    public async Task Users_ASettingOutsideItsDomain_IsRefused(
        string column, string field, string check, string[] refused, string[] accepted)
    {
        int userId = await SeedUserAsync("Settings");
        // create_missing is false: a field the JSON does not hold would leave the accepted updates proving nothing.
        string Update(string value) =>
            $"UPDATE \"AspNetUsers\" SET {column} = jsonb_set({column}, '{{{field}}}', '{value}', false) WHERE id = {userId}";

        foreach (string value in refused)
            await ExpectViolationAsync(Update(value), PostgresErrorCodes.CheckViolation, check);
        foreach (string value in accepted)
            await ExecuteAsync(Update(value));
    }

    [Fact]
    public async Task Users_FontNamePastItsLength_IsRefused()
    {
        int userId = await SeedUserAsync("Font");
        string Update(int length) =>
            $"UPDATE \"AspNetUsers\" SET reader_settings = jsonb_set(reader_settings, '{{FontName}}', to_jsonb(repeat('a', {length}))) WHERE id = {userId}";

        await ExpectViolationAsync(Update(UserSettingsValidations.MaxFontNameLength + 1),
            PostgresErrorCodes.CheckViolation, "ck_users_font_name");
        await ExecuteAsync(Update(UserSettingsValidations.MaxFontNameLength));
    }

    [Fact]
    public async Task Users_SuspendedWithOrWithoutADate_IsAccepted()
    {
        // One direction only: whether a suspension needs an end date is the service's call.
        int userId = await SeedUserAsync("Suspended");

        await ExecuteAsync(
            $"UPDATE \"AspNetUsers\" SET account_status = {(short)AccountStatusEnum.Suspended}, suspended_until_utc = now() + interval '1 day' WHERE id = {userId}");
        await ExecuteAsync(
            $"UPDATE \"AspNetUsers\" SET suspended_until_utc = NULL WHERE id = {userId}");
    }

    // ── Keys, unique indexes and the folder self-FK ──────────────────────────────────

    [Fact]
    public async Task GroupFolders_DuplicateTopLevelName_IsRefusedByTheNullsNotDistinctIndex()
    {
        (int groupId, _) = await SeedGroupWithFolderAsync("Favorites");

        await ExpectViolationAsync(
            $"INSERT INTO group_folders (group_id, name, max_rating, sort_order) VALUES ({groupId}, 'Favorites', 2, 1)",
            PostgresErrorCodes.UniqueViolation, "ix_group_folders_group_id_parent_folder_id_name");
    }

    [Fact]
    public async Task GroupFolders_NonexistentParent_IsRefusedByTheSelfForeignKey()
    {
        (int groupId, _) = await SeedGroupWithFolderAsync("Real");

        await ExpectViolationAsync(
            $"INSERT INTO group_folders (group_id, parent_folder_id, name, max_rating, sort_order) VALUES ({groupId}, 999999, 'Orphan', 2, 0)",
            PostgresErrorCodes.ForeignKeyViolation, "fk_group_folders_group_folders_parent_folder_id");
    }

    [Fact]
    public async Task GroupFolders_DeletingAParent_SetsItsChildrenToTheTopLevel()
    {
        (int groupId, int parentId) = await SeedGroupWithFolderAsync("Parent");
        await ExecuteAsync(
            $"INSERT INTO group_folders (group_id, parent_folder_id, name, max_rating, sort_order) VALUES ({groupId}, {parentId}, 'Child', 2, 0)");

        await ExecuteAsync($"DELETE FROM group_folders WHERE group_folder_id = {parentId}");

        (await ScalarAsync($"SELECT COUNT(*) FROM group_folders WHERE group_id = {groupId} AND parent_folder_id IS NULL AND name = 'Child'"))
            .Should().Be(1, "ON DELETE SET NULL — before WU-SchemaHardening the child kept a dangling parent id");
    }

    [Fact]
    public async Task GroupStories_SameStoryTwiceInOneGroup_IsRefused()
    {
        (int groupId, _) = await SeedGroupWithFolderAsync("Any");
        int storyId = await SeedStoryAsync();
        await ExecuteAsync($"INSERT INTO group_stories (group_id, story_id, date_added) VALUES ({groupId}, {storyId}, now())");

        await ExpectViolationAsync(
            $"INSERT INTO group_stories (group_id, story_id, date_added) VALUES ({groupId}, {storyId}, now())",
            PostgresErrorCodes.UniqueViolation, "ix_group_stories_group_id_story_id");
    }

    [Fact]
    public async Task FilterSettings_DuplicateTriple_IsRefusedByTheNaturalKey()
    {
        int userId = await SeedUserAsync("Filterer");
        string insert = "INSERT INTO user_story_interaction_filter_settings " +
                        "(user_id, search_mode_key, user_story_interaction_filter_key, is_enabled) " +
                        $"VALUES ({userId}, '{SiteSearchModes.SearchPage}', '{UserStoryInteractionFilters.Completed}', true)";
        await ExecuteAsync(insert);

        await ExpectViolationAsync(insert, PostgresErrorCodes.UniqueViolation, "pk_user_story_interaction_filter_settings");
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────

    private async Task<(int GroupId, int FolderId)> SeedGroupWithFolderAsync(string folderName)
    {
        int adminId = await SeedUserAsync("GroupAdmin");
        SetActiveUser(adminId);
        using IServiceScope scope = Factory.Services.CreateScope();
        IGroupWriteService groups = scope.ServiceProvider.GetRequiredService<IGroupWriteService>();
        int groupId = await groups.CreateGroupAsync(new CreateGroupDto { GroupName = $"Schema {Guid.NewGuid():N}"[..24] });
        int folderId = await groups.CreateFolderAsync(new CreateFolderDto { GroupId = groupId, Name = folderName });
        return (groupId, folderId);
    }

    private async Task<long> ScalarAsync(string sql)
    {
        await using NpgsqlConnection conn = new(ConnectionString);
        await conn.OpenAsync();
        await using NpgsqlCommand cmd = new(sql, conn);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }
}
