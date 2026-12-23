using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.SeedTool;

/// <summary>
/// Loads a generated <see cref="SeedGraph"/> via PostgreSQL binary COPY (the AD requirement —
/// EF SaveChanges is orders of magnitude slower at this volume). Column lists mirror the live
/// EF migration snapshot; any schema drift fails LOUDLY at COPY time (column-count/type
/// mismatch), never silently. Insert order respects FK dependencies; the circular
/// chapters↔chapter_contents FK is closed with one post-COPY UPDATE (the same two-step
/// DataSeeder uses). Identity sequences are re-synced with setval afterwards.
/// </summary>
public sealed class SeedBulkWriter(NpgsqlConnection connection)
{
    public async Task WriteAsync(SeedGraph graph, string sharedPasswordHash)
    {
        // Serialized complex-JSON defaults must match EF Core's ToJson shape: PascalCase
        // property names, enums as numbers (both are the System.Text.Json defaults here).
        string readerSettings = JsonSerializer.Serialize(new ReaderSettings());
        string privacySettings = JsonSerializer.Serialize(new PrivacySettings());
        string authorSettings = JsonSerializer.Serialize(new AuthorSettings());

        await CopyUsersAsync(graph.Users, sharedPasswordHash, readerSettings, privacySettings, authorSettings);
        await CopyUserProfilesAsync(graph.Users);
        await CopyUserStatsAsync(graph);
        await CopyStoriesAsync(graph.Stories);
        await CopyStoryListingsAsync(graph.Stories);
        await CopyStoryDetailsAsync(graph.Stories);
        await CopyChaptersAsync(graph.Chapters, graph.ChapterContents);
        await CopyChapterContentsAsync(graph.ChapterContents, graph.Chapters);
        await ExecuteAsync("""
            UPDATE chapters c SET primary_content_id = cc.chapter_content_id
            FROM chapter_contents cc
            WHERE cc.chapter_id = c.chapter_id AND cc.sort_order = 1 AND c.primary_content_id IS NULL
            """);
        // Story-approval trust (WU-StoryLifecycle, owner ruling): a seed author who owns published stories is
        // recorded as approved, so their submits take the trust waiver. Scoped to this tool's own
        // users — the Full dev seed's TestUser is deliberately left untrusted.
        await ExecuteAsync("""
            UPDATE "AspNetUsers" u SET approved_story_submissions = s.n
            FROM (SELECT author_id, COUNT(*) AS n FROM stories
                  WHERE story_status_id BETWEEN 2 AND 7 AND author_id IS NOT NULL
                  GROUP BY author_id) s
            WHERE u.id = s.author_id AND u.user_name LIKE 'seed-user-%'
            """);
        await CopyInteractionsAsync(graph.Interactions);
        await CopyInteractionDatesAsync(graph.Interactions);
        await CopyRecommendationsAsync(graph.Recommendations);
        await CopyRecommendationDetailsAsync(graph.Recommendations);
        await CopyVouchesAsync(graph.Vouches);
        await CopyAcknowledgmentsAsync(graph.Acknowledgments);
        await CopyLineagesAsync(graph.Lineages);
        await CopyChapterCommentsAsync(graph.ChapterComments);
        await CopyNotificationsAsync(graph.Notifications);
        // ── Tag world (WU-TagFanon) — FK order: tags → per-story rows → pairings → the rest ──
        await CopyTagsAsync(graph.Tags);
        await CopyStoryTagsAsync(graph.StoryTags);
        await CopyStoryCharactersAsync(graph.StoryCharacters);
        await CopyPairingsAsync(graph.Pairings);
        await CopyPairingMembersAsync(graph.PairingMembers);
        await CopySavedSelectionsAsync(graph.SavedSelections);
        await CopySavedSelectionEntriesAsync(graph.SavedSelectionEntries);
        await CopyNotificationSettingsAsync(graph.NotificationSettings);
        await CopyFanonLinksAsync(graph.FanonLinks);
        await CopyAdoptionStatesAsync(graph.AdoptionStates);
        await ResyncSequencesAsync();
    }

    // ── Tag world writers (WU-TagFanon) ────────────────────────────────────────────

    private async Task CopyTagsAsync(List<SeedTagRow> tags)
    {
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync("""
            COPY tags (tag_id, tag_name, tag_type_id, is_fanon, description, parent_tag_id,
                sprite_identifier, allow_custom_name)
            FROM STDIN (FORMAT BINARY)
            """);
        foreach (SeedTagRow tag in tags)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(tag.Id, NpgsqlDbType.Integer);
            await writer.WriteAsync(tag.Name, NpgsqlDbType.Varchar);
            await writer.WriteAsync((short)tag.TypeId, NpgsqlDbType.Smallint);
            await writer.WriteAsync(tag.IsFanon, NpgsqlDbType.Boolean);
            if (tag.Description is null) await writer.WriteNullAsync();
            else await writer.WriteAsync(tag.Description, NpgsqlDbType.Varchar);
            if (tag.ParentTagId is int parent) await writer.WriteAsync(parent, NpgsqlDbType.Integer);
            else await writer.WriteNullAsync();
            if (tag.SpriteIdentifier is null) await writer.WriteNullAsync();
            else await writer.WriteAsync(tag.SpriteIdentifier, NpgsqlDbType.Varchar);
            await writer.WriteAsync(tag.AllowCustomName, NpgsqlDbType.Boolean);
        }
        await writer.CompleteAsync();
    }

    private async Task CopyStoryTagsAsync(List<SeedStoryTagRow> rows)
    {
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(
            "COPY story_tags (story_id, tag_id, priority, custom_name, nuance) FROM STDIN (FORMAT BINARY)");
        foreach (SeedStoryTagRow row in rows)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(row.StoryId, NpgsqlDbType.Integer);
            await writer.WriteAsync(row.TagId, NpgsqlDbType.Integer);
            await writer.WriteAsync((short)row.Priority, NpgsqlDbType.Smallint);
            if (row.CustomName is null) await writer.WriteNullAsync();
            else await writer.WriteAsync(row.CustomName, NpgsqlDbType.Varchar);
            if (row.Nuance is null) await writer.WriteNullAsync();
            else await writer.WriteAsync(row.Nuance, NpgsqlDbType.Varchar);
        }
        await writer.CompleteAsync();
    }

    private async Task CopyStoryCharactersAsync(List<SeedStoryCharacterRow> rows)
    {
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync("""
            COPY story_characters (story_character_id, story_id, character_tag_id, priority,
                is_oc, custom_name, nuance)
            FROM STDIN (FORMAT BINARY)
            """);
        foreach (SeedStoryCharacterRow row in rows)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(row.Id, NpgsqlDbType.Integer);
            await writer.WriteAsync(row.StoryId, NpgsqlDbType.Integer);
            await writer.WriteAsync(row.CharacterTagId, NpgsqlDbType.Integer);
            await writer.WriteAsync((short)row.Priority, NpgsqlDbType.Smallint);
            await writer.WriteAsync(row.IsOc, NpgsqlDbType.Boolean);
            if (row.CustomName is null) await writer.WriteNullAsync();
            else await writer.WriteAsync(row.CustomName, NpgsqlDbType.Varchar);
            if (row.Nuance is null) await writer.WriteNullAsync();
            else await writer.WriteAsync(row.Nuance, NpgsqlDbType.Varchar);
        }
        await writer.CompleteAsync();
    }

    private async Task CopyPairingsAsync(List<SeedPairingRow> rows)
    {
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync("""
            COPY story_character_pairings (story_character_pairing_id, story_id, pairing_type, priority)
            FROM STDIN (FORMAT BINARY)
            """);
        foreach (SeedPairingRow row in rows)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(row.Id, NpgsqlDbType.Integer);
            await writer.WriteAsync(row.StoryId, NpgsqlDbType.Integer);
            await writer.WriteAsync((short)row.PairingType, NpgsqlDbType.Smallint);
            await writer.WriteAsync((short)row.Priority, NpgsqlDbType.Smallint);
        }
        await writer.CompleteAsync();
    }

    private async Task CopyPairingMembersAsync(List<SeedPairingMemberRow> rows)
    {
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync("""
            COPY story_character_pairing_members (story_character_pairing_id, story_character_id)
            FROM STDIN (FORMAT BINARY)
            """);
        foreach (SeedPairingMemberRow row in rows)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(row.PairingId, NpgsqlDbType.Integer);
            await writer.WriteAsync(row.StoryCharacterId, NpgsqlDbType.Integer);
        }
        await writer.CompleteAsync();
    }

    private async Task CopySavedSelectionsAsync(List<SeedSavedSelectionRow> rows)
    {
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync("""
            COPY saved_tag_selections (saved_tag_selection_id, user_id, nickname, description,
                is_public, date_created)
            FROM STDIN (FORMAT BINARY)
            """);
        foreach (SeedSavedSelectionRow row in rows)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(row.Id, NpgsqlDbType.Integer);
            await writer.WriteAsync(row.UserId, NpgsqlDbType.Integer);
            await writer.WriteAsync(row.Nickname, NpgsqlDbType.Varchar);
            if (row.Description is null) await writer.WriteNullAsync();
            else await writer.WriteAsync(row.Description, NpgsqlDbType.Varchar);
            await writer.WriteAsync(row.IsPublic, NpgsqlDbType.Boolean);
            await writer.WriteAsync(row.DateCreatedUtc, NpgsqlDbType.TimestampTz);
        }
        await writer.CompleteAsync();
    }

    private async Task CopySavedSelectionEntriesAsync(List<SeedSavedSelectionEntryRow> rows)
    {
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync("""
            COPY saved_tag_selection_entries (saved_tag_selection_entry_id, saved_tag_selection_id,
                tag_id, is_excluded)
            FROM STDIN (FORMAT BINARY)
            """);
        foreach (SeedSavedSelectionEntryRow row in rows)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(row.Id, NpgsqlDbType.Integer);
            await writer.WriteAsync(row.SelectionId, NpgsqlDbType.Integer);
            await writer.WriteAsync(row.TagId, NpgsqlDbType.Integer);
            await writer.WriteAsync(row.IsExcluded, NpgsqlDbType.Boolean);
        }
        await writer.CompleteAsync();
    }

    private async Task CopyNotificationSettingsAsync(List<SeedNotificationSettingRow> rows)
    {
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync("""
            COPY user_notification_settings (user_id, notification_type_id, email_enabled, collapsed)
            FROM STDIN (FORMAT BINARY)
            """);
        foreach (SeedNotificationSettingRow row in rows)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(row.UserId, NpgsqlDbType.Integer);
            await writer.WriteAsync(row.NotificationTypeId, NpgsqlDbType.Smallint);
            // Both columns are nullable (owner ruling): NULL = follow the type default for that field.
            if (row.EmailEnabled is bool email) await writer.WriteAsync(email, NpgsqlDbType.Boolean);
            else await writer.WriteNullAsync();
            if (row.Collapsed is bool collapsed) await writer.WriteAsync(collapsed, NpgsqlDbType.Boolean);
            else await writer.WriteNullAsync();
        }
        await writer.CompleteAsync();
    }

    private async Task CopyFanonLinksAsync(List<SeedFanonLinkRow> rows)
    {
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync("""
            COPY fanon_links (fanon_link_id, normalized_name, base_tag_id, target_tag_id,
                tag_type_id, linked_by_user_id, date_linked)
            FROM STDIN (FORMAT BINARY)
            """);
        foreach (SeedFanonLinkRow row in rows)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(row.Id, NpgsqlDbType.Integer);
            await writer.WriteAsync(row.NormalizedName, NpgsqlDbType.Varchar);
            await writer.WriteAsync(row.BaseTagId, NpgsqlDbType.Integer);
            await writer.WriteAsync(row.TargetTagId, NpgsqlDbType.Integer);
            await writer.WriteAsync((short)row.TypeId, NpgsqlDbType.Smallint);
            if (row.LinkedByUserId is int userId) await writer.WriteAsync(userId, NpgsqlDbType.Integer);
            else await writer.WriteNullAsync();
            await writer.WriteAsync(row.DateLinkedUtc, NpgsqlDbType.TimestampTz);
        }
        await writer.CompleteAsync();
    }

    private async Task CopyAdoptionStatesAsync(List<SeedAdoptionStateRow> rows)
    {
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync("""
            COPY tag_adoption_states (user_id, target_tag_id, date_notified, is_dismissed)
            FROM STDIN (FORMAT BINARY)
            """);
        foreach (SeedAdoptionStateRow row in rows)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(row.UserId, NpgsqlDbType.Integer);
            await writer.WriteAsync(row.TargetTagId, NpgsqlDbType.Integer);
            await WriteNullableAsync(writer, row.DateNotifiedUtc);
            await writer.WriteAsync(row.IsDismissed, NpgsqlDbType.Boolean);
        }
        await writer.CompleteAsync();
    }

    private async Task CopyUsersAsync(
        List<SeedUserRow> users, string passwordHash, string readerJson, string privacyJson, string authorJson)
    {
        const string copy = """
            COPY "AspNetUsers" (id, access_failed_count, account_status, active_report_count,
                allow_discovery_from_hidden_favorites, concurrency_stamp, email, email_confirmed,
                lockout_enabled, lockout_end, normalized_email, normalized_user_name, password_hash,
                phone_number, phone_number_confirmed, prefers_animated_sprites,
                profile_picture_relative_url, security_stamp, show_mature_content, suspended_until_utc,
                tagline, theme_id, two_factor_enabled, user_name,
                author_settings, privacy_settings, reader_settings)
            FROM STDIN (FORMAT BINARY)
            """;
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(copy);
        foreach (SeedUserRow user in users)
        {
            string email = $"{user.UserName}@seed.invalid";
            await writer.StartRowAsync();
            await writer.WriteAsync(user.Id, NpgsqlDbType.Integer);
            await writer.WriteAsync(0, NpgsqlDbType.Integer);                       // access_failed_count
            await writer.WriteAsync((short)AccountStatusEnum.Active, NpgsqlDbType.Smallint);
            await writer.WriteAsync(0, NpgsqlDbType.Integer);                       // active_report_count
            await writer.WriteAsync(user.AllowDiscoveryFromHiddenFavorites, NpgsqlDbType.Boolean);
            await writer.WriteAsync(Guid.NewGuid().ToString(), NpgsqlDbType.Text);  // concurrency_stamp
            await writer.WriteAsync(email, NpgsqlDbType.Varchar);
            await writer.WriteAsync(true, NpgsqlDbType.Boolean);                    // email_confirmed
            await writer.WriteAsync(true, NpgsqlDbType.Boolean);                    // lockout_enabled
            await writer.WriteNullAsync();                                          // lockout_end
            await writer.WriteAsync(email.ToUpperInvariant(), NpgsqlDbType.Varchar);
            await writer.WriteAsync(user.UserName.ToUpperInvariant(), NpgsqlDbType.Varchar);
            await writer.WriteAsync(passwordHash, NpgsqlDbType.Text);
            await writer.WriteNullAsync();                                          // phone_number
            await writer.WriteAsync(false, NpgsqlDbType.Boolean);                   // phone_number_confirmed
            await writer.WriteAsync(true, NpgsqlDbType.Boolean);                    // prefers_animated_sprites
            await writer.WriteNullAsync();                                          // profile_picture_relative_url
            await writer.WriteAsync(Guid.NewGuid().ToString("N").ToUpperInvariant(), NpgsqlDbType.Text); // security_stamp
            await writer.WriteAsync(user.ShowMatureContent, NpgsqlDbType.Boolean);
            await writer.WriteNullAsync();                                          // suspended_until_utc
            await writer.WriteNullAsync();                                          // tagline
            await writer.WriteAsync(1, NpgsqlDbType.Integer);                       // theme_id (HasData default theme)
            await writer.WriteAsync(false, NpgsqlDbType.Boolean);                   // two_factor_enabled
            await writer.WriteAsync(user.UserName, NpgsqlDbType.Varchar);
            await writer.WriteAsync(authorJson, NpgsqlDbType.Jsonb);
            await writer.WriteAsync(privacyJson, NpgsqlDbType.Jsonb);
            await writer.WriteAsync(readerJson, NpgsqlDbType.Jsonb);
        }
        await writer.CompleteAsync();
    }

    private async Task CopyUserProfilesAsync(List<SeedUserRow> users)
    {
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(
            "COPY user_profiles (user_id, text) FROM STDIN (FORMAT BINARY)");
        foreach (SeedUserRow user in users)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(user.Id, NpgsqlDbType.Integer);
            await writer.WriteAsync($"<p>Seed profile text for {user.UserName}.</p>", NpgsqlDbType.Text);
        }
        await writer.CompleteAsync();
    }

    private async Task CopyUserStatsAsync(SeedGraph graph)
    {
        // Denormalized counters kept by construction (the DataSeeder service-bypass contract).
        Dictionary<int, (int Written, long Words)> authored = graph.Stories
            .GroupBy(s => s.AuthorId)
            .ToDictionary(g => g.Key, g => (g.Count(), (long)g.Sum(s => s.WordCount)));
        Dictionary<int, int> recsWritten = graph.Recommendations.Where(r => r.RecommenderId is not null)
            .GroupBy(r => r.RecommenderId!.Value).ToDictionary(g => g.Key, g => g.Count());
        Dictionary<int, int> storyAuthor = graph.Stories.ToDictionary(s => s.Id, s => s.AuthorId);
        Dictionary<int, int> recsReceived = graph.Recommendations
            .GroupBy(r => storyAuthor[r.StoryId]).ToDictionary(g => g.Key, g => g.Count());
        Dictionary<int, int> favsReceived = graph.Interactions.Where(i => i.IsFavorite)
            .GroupBy(i => storyAuthor[i.StoryId]).ToDictionary(g => g.Key, g => g.Count());
        Dictionary<int, (int Read, int InProgress, int Ignored)> reading = graph.Interactions
            .GroupBy(i => i.UserId)
            .ToDictionary(g => g.Key, g => (
                g.Count(i => i.IsCompleted),
                g.Count(i => i.HasStarted && !i.IsCompleted && !i.IsIgnored),
                g.Count(i => i.IsIgnored)));
        Dictionary<int, int> commentsWritten = graph.ChapterComments
            .GroupBy(c => c.UserId).ToDictionary(g => g.Key, g => g.Count());
        // WU-StatBadgeProducers: mirror the real producers exactly — Accepted + role 1 (Beta
        // Reader) only for the acknowledgment counter; Approved only for the lineage counter
        // (cross-author is already guaranteed by construction, so no extra guard needed here).
        Dictionary<int, int> ackBetaReader = graph.Acknowledgments
            .Where(a => a.StatusId == 1 && a.RoleId == 1)
            .GroupBy(a => a.AcknowledgedUserId).ToDictionary(g => g.Key, g => g.Count());
        Dictionary<int, int> inspirationCount = graph.Lineages
            .Where(l => l.StatusId == 1)
            .GroupBy(l => storyAuthor[l.TargetStoryId]).ToDictionary(g => g.Key, g => g.Count());

        const string copy = """
            COPY user_stats (user_id, acknowledged_as_beta_reader_count, acknowledged_as_inspiration_count,
                authors_followed, blog_posts_written, chapters_read, comments_written,
                favorites_on_stories, follower_count, groups_joined,
                recommendation_successes_earned, recommendations_found_useful, recommendations_received,
                recommendations_written, spotlight_count, stories_ignored, stories_in_progress,
                stories_read, stories_written, views_on_stories, words_read, words_written)
            FROM STDIN (FORMAT BINARY)
            """;
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(copy);
        foreach (SeedUserRow user in graph.Users)
        {
            (int written, long words) = authored.GetValueOrDefault(user.Id);
            (int read, int inProgress, int ignored) = reading.GetValueOrDefault(user.Id);
            await writer.StartRowAsync();
            await writer.WriteAsync(user.Id, NpgsqlDbType.Integer);
            await writer.WriteAsync(ackBetaReader.GetValueOrDefault(user.Id), NpgsqlDbType.Integer);
            await writer.WriteAsync(inspirationCount.GetValueOrDefault(user.Id), NpgsqlDbType.Integer);
            await writer.WriteAsync(0, NpgsqlDbType.Integer); // authors_followed
            await writer.WriteAsync(0, NpgsqlDbType.Integer); // blog_posts_written
            await writer.WriteAsync(0, NpgsqlDbType.Integer); // chapters_read
            await writer.WriteAsync(commentsWritten.GetValueOrDefault(user.Id), NpgsqlDbType.Integer);
            await writer.WriteAsync(favsReceived.GetValueOrDefault(user.Id), NpgsqlDbType.Integer);
            await writer.WriteAsync(0, NpgsqlDbType.Integer); // follower_count
            await writer.WriteAsync(0, NpgsqlDbType.Integer); // groups_joined
            await writer.WriteAsync(0, NpgsqlDbType.Integer); // recommendation_successes_earned
            await writer.WriteAsync(0, NpgsqlDbType.Integer); // recommendations_found_useful
            await writer.WriteAsync(recsReceived.GetValueOrDefault(user.Id), NpgsqlDbType.Integer);
            await writer.WriteAsync(recsWritten.GetValueOrDefault(user.Id), NpgsqlDbType.Integer);
            await writer.WriteAsync(0, NpgsqlDbType.Integer); // spotlight_count
            await writer.WriteAsync(ignored, NpgsqlDbType.Integer);
            await writer.WriteAsync(inProgress, NpgsqlDbType.Integer);
            await writer.WriteAsync(read, NpgsqlDbType.Integer);
            await writer.WriteAsync(written, NpgsqlDbType.Integer);
            await writer.WriteAsync(0L, NpgsqlDbType.Bigint); // views_on_stories
            await writer.WriteAsync(0, NpgsqlDbType.Integer); // words_read
            await writer.WriteAsync(words, NpgsqlDbType.Bigint);
        }
        await writer.CompleteAsync();
    }

    private async Task CopyStoriesAsync(List<SeedStoryRow> stories)
    {
        // Owner ruling (WU-StoryLifecycle): published_date is NULL = never published, so only statuses in the
        // published set (2..7) carry it; PendingApproval rows carry submitted_date (the queue's sort
        // key) instead. SeedGraph keeps PublishedUtc non-null as its date anchor — only the writer
        // nulls it.
        const string copy = """
            COPY stories (story_id, active_report_count, author_id, is_taken_down, last_updated_date,
                original_last_updated_date, original_published_date, published_date, rating,
                story_status_id, submitted_date, takedown_date, takedown_reason, word_count)
            FROM STDIN (FORMAT BINARY)
            """;
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(copy);
        foreach (SeedStoryRow story in stories)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(story.Id, NpgsqlDbType.Integer);
            await writer.WriteAsync(0, NpgsqlDbType.Integer);
            await writer.WriteAsync(story.AuthorId, NpgsqlDbType.Integer);
            await writer.WriteAsync(false, NpgsqlDbType.Boolean);
            await writer.WriteAsync(story.LastUpdatedUtc, NpgsqlDbType.TimestampTz);
            await writer.WriteNullAsync();
            await writer.WriteNullAsync();
            await WriteNullableAsync(writer, StoryLifecycle.IsPublished(story.Status) ? story.PublishedUtc : null);
            await writer.WriteAsync((short)story.Rating, NpgsqlDbType.Smallint);
            await writer.WriteAsync((short)story.Status, NpgsqlDbType.Smallint);
            await WriteNullableAsync(writer,
                story.Status == StoryStatusEnum.PendingApproval ? story.PublishedUtc : null); // submitted_date
            await writer.WriteNullAsync();
            await writer.WriteNullAsync();
            await writer.WriteAsync(story.WordCount, NpgsqlDbType.Integer);
        }
        await writer.CompleteAsync();
    }

    private async Task CopyStoryListingsAsync(List<SeedStoryRow> stories)
    {
        // search_vector is a stored generated column — deliberately absent from the COPY list.
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(
            "COPY story_listings (story_id, cover_art_relative_url, short_description, story_title) FROM STDIN (FORMAT BINARY)");
        foreach (SeedStoryRow story in stories)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(story.Id, NpgsqlDbType.Integer);
            await writer.WriteNullAsync();
            await writer.WriteAsync(story.ShortDescription, NpgsqlDbType.Varchar);
            await writer.WriteAsync(story.Title, NpgsqlDbType.Varchar);
        }
        await writer.CompleteAsync();
    }

    private async Task CopyStoryDetailsAsync(List<SeedStoryRow> stories)
    {
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(
            "COPY story_details (story_id, long_description, post_approval_status, slug) FROM STDIN (FORMAT BINARY)");
        foreach (SeedStoryRow story in stories)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(story.Id, NpgsqlDbType.Integer);
            await writer.WriteAsync($"<p>Seed long description — {story.Title}.</p>", NpgsqlDbType.Text);
            // post_approval_status must be an ENTRY status (InProgress/Completed/OpenBeta) — submit
            // and moderator approve both refuse anything else since WU-StoryLifecycle.
            await writer.WriteAsync(
                (short)(StoryLifecycle.IsEntryStatus(story.Status) ? story.Status : StoryStatusEnum.InProgress),
                NpgsqlDbType.Smallint);
            await writer.WriteAsync(story.Slug, NpgsqlDbType.Varchar);
        }
        await writer.CompleteAsync();
    }

    private async Task CopyChaptersAsync(List<SeedChapterRow> chapters, List<SeedChapterContentRow> contents)
    {
        // primary_content_id stays NULL here — the circular FK is closed by the UPDATE after
        // chapter_contents lands (same two-step as DataSeeder / the write services).
        // first_published_date (chapter anchor, owner ruling): the single version's publish date for a published
        // chapter, NULL for an unpublished one — keeps IsPublished ⇒ FirstPublishedDate != null.
        Dictionary<long, DateTime> publishUtcByContentId = contents.ToDictionary(c => c.Id, c => c.PublishUtc);
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(
            "COPY chapters (chapter_id, chapter_number, first_published_date, is_published, primary_content_id, story_id, title, version_count) FROM STDIN (FORMAT BINARY)");
        foreach (SeedChapterRow chapter in chapters)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(chapter.Id, NpgsqlDbType.Integer);
            await writer.WriteAsync(chapter.Number, NpgsqlDbType.Integer);
            await WriteNullableAsync(writer,
                chapter.IsPublished ? publishUtcByContentId[chapter.ContentId] : null);
            await writer.WriteAsync(chapter.IsPublished, NpgsqlDbType.Boolean);
            await writer.WriteNullAsync();
            await writer.WriteAsync(chapter.StoryId, NpgsqlDbType.Integer);
            await writer.WriteAsync(chapter.Title, NpgsqlDbType.Varchar);
            await writer.WriteAsync(1, NpgsqlDbType.Integer);
        }
        await writer.CompleteAsync();
    }

    private async Task CopyChapterContentsAsync(List<SeedChapterContentRow> contents, List<SeedChapterRow> chapters)
    {
        // publish_date is per-version provenance (owner ruling): NULL while the version's chapter has never
        // been published.
        HashSet<int> unpublishedChapterIds = chapters.Where(c => !c.IsPublished).Select(c => c.Id).ToHashSet();
        const string copy = """
            COPY chapter_contents (chapter_content_id, author_id, bottom_authors_note, chapter_id,
                chapter_text, original_publish_date, publish_date, rating, sort_order,
                top_authors_note, version_name, word_count)
            FROM STDIN (FORMAT BINARY)
            """;
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(copy);
        foreach (SeedChapterContentRow content in contents)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(content.Id, NpgsqlDbType.Bigint);
            await writer.WriteAsync(content.AuthorId, NpgsqlDbType.Integer);
            await writer.WriteNullAsync();
            await writer.WriteAsync(content.ChapterId, NpgsqlDbType.Integer);
            await writer.WriteAsync(content.Html, NpgsqlDbType.Text);
            await writer.WriteNullAsync();
            await WriteNullableAsync(writer,
                unpublishedChapterIds.Contains(content.ChapterId) ? null : content.PublishUtc);
            await writer.WriteNullAsync();                    // rating: inherit the story's
            await writer.WriteAsync(1, NpgsqlDbType.Integer); // sort_order
            await writer.WriteNullAsync();
            await writer.WriteNullAsync();
            await writer.WriteAsync(content.WordCount, NpgsqlDbType.Integer);
        }
        await writer.CompleteAsync();
    }

    private async Task CopyInteractionsAsync(List<SeedInteractionRow> interactions)
    {
        const string copy = """
            COPY user_story_interactions (user_id, story_id, has_started, is_completed, is_favorite,
                is_followed, is_hidden_favorite, is_ignored, is_read_it_later)
            FROM STDIN (FORMAT BINARY)
            """;
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(copy);
        foreach (SeedInteractionRow row in interactions)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(row.UserId, NpgsqlDbType.Integer);
            await writer.WriteAsync(row.StoryId, NpgsqlDbType.Integer);
            await writer.WriteAsync(row.HasStarted, NpgsqlDbType.Boolean);
            await writer.WriteAsync(row.IsCompleted, NpgsqlDbType.Boolean);
            await writer.WriteAsync(row.IsFavorite, NpgsqlDbType.Boolean);
            await writer.WriteAsync(row.IsFollowed, NpgsqlDbType.Boolean);
            await writer.WriteAsync(row.IsHiddenFavorite, NpgsqlDbType.Boolean);
            await writer.WriteAsync(row.IsIgnored, NpgsqlDbType.Boolean);
            await writer.WriteAsync(row.IsReadItLater, NpgsqlDbType.Boolean);
        }
        await writer.CompleteAsync();
    }

    private async Task CopyInteractionDatesAsync(List<SeedInteractionRow> interactions)
    {
        const string copy = """
            COPY user_story_interaction_dates (user_id, story_id, completed_date, favorite_date,
                followed_date, hidden_favorite_date, ignored_date, read_it_later_date)
            FROM STDIN (FORMAT BINARY)
            """;
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(copy);
        foreach (SeedInteractionRow row in interactions)
        {
            if (row.FavoriteDateUtc is null && row.HiddenFavoriteDateUtc is null) continue;
            await writer.StartRowAsync();
            await writer.WriteAsync(row.UserId, NpgsqlDbType.Integer);
            await writer.WriteAsync(row.StoryId, NpgsqlDbType.Integer);
            await writer.WriteNullAsync();
            await WriteNullableAsync(writer, row.FavoriteDateUtc);
            await writer.WriteNullAsync();
            await WriteNullableAsync(writer, row.HiddenFavoriteDateUtc);
            await writer.WriteNullAsync();
            await writer.WriteNullAsync();
        }
        await writer.CompleteAsync();
    }

    private async Task CopyRecommendationsAsync(List<SeedRecommendationRow> recommendations)
    {
        const string copy = """
            COPY recommendations (recommendation_id, active_report_count, date_posted, is_hidden_gem,
                is_highlighted_by_author, is_taken_down, like_count, recommender_id, status_id,
                story_id, successful_rec_count, takedown_date, takedown_reason)
            FROM STDIN (FORMAT BINARY)
            """;
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(copy);
        foreach (SeedRecommendationRow rec in recommendations)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(rec.Id, NpgsqlDbType.Integer);
            await writer.WriteAsync(0, NpgsqlDbType.Integer);
            await writer.WriteAsync(rec.DatePostedUtc, NpgsqlDbType.TimestampTz);
            await writer.WriteAsync(rec.IsHiddenGem, NpgsqlDbType.Boolean);
            await writer.WriteAsync(rec.IsHighlightedByAuthor, NpgsqlDbType.Boolean);
            await writer.WriteAsync(false, NpgsqlDbType.Boolean);
            await writer.WriteAsync(0, NpgsqlDbType.Integer);
            if (rec.RecommenderId is int recommender) await writer.WriteAsync(recommender, NpgsqlDbType.Integer);
            else await writer.WriteNullAsync();
            await writer.WriteAsync((short)RecommendationStatusEnum.Approved, NpgsqlDbType.Smallint);
            await writer.WriteAsync(rec.StoryId, NpgsqlDbType.Integer);
            await writer.WriteAsync(0, NpgsqlDbType.Integer);
            await writer.WriteNullAsync();
            await writer.WriteNullAsync();
        }
        await writer.CompleteAsync();
    }

    private async Task CopyRecommendationDetailsAsync(List<SeedRecommendationRow> recommendations)
    {
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(
            "COPY recommendation_details (recommendation_id, text) FROM STDIN (FORMAT BINARY)");
        foreach (SeedRecommendationRow rec in recommendations)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(rec.Id, NpgsqlDbType.Integer);
            await writer.WriteAsync(rec.Text, NpgsqlDbType.Text);
        }
        await writer.CompleteAsync();
    }

    private async Task CopyVouchesAsync(List<SeedVouchRow> vouches)
    {
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(
            "COPY vouches (vouching_user_id, vouched_user_id, vouch_text, date_vouched) FROM STDIN (FORMAT BINARY)");
        foreach (SeedVouchRow vouch in vouches)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(vouch.VouchingUserId, NpgsqlDbType.Integer);
            await writer.WriteAsync(vouch.VouchedUserId, NpgsqlDbType.Integer);
            await writer.WriteNullAsync();
            await writer.WriteAsync(vouch.DateUtc, NpgsqlDbType.TimestampTz);
        }
        await writer.CompleteAsync();
    }

    // WU-StatBadgeProducers: acknowledged_user_id/acknowledgment_role_id FK the seeded
    // acknowledgment_roles lookup (1-4); status_id mirrors StoryAcknowledgmentStatus (0/1/2).
    private async Task CopyAcknowledgmentsAsync(List<SeedAcknowledgmentRow> acknowledgments)
    {
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync("""
            COPY story_acknowledgments (story_id, acknowledged_user_id, acknowledgment_role_id,
                status_id, date_acknowledged, date_responded)
            FROM STDIN (FORMAT BINARY)
            """);
        foreach (SeedAcknowledgmentRow ack in acknowledgments)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(ack.StoryId, NpgsqlDbType.Integer);
            await writer.WriteAsync(ack.AcknowledgedUserId, NpgsqlDbType.Integer);
            await writer.WriteAsync(ack.RoleId, NpgsqlDbType.Smallint);
            await writer.WriteAsync(ack.StatusId, NpgsqlDbType.Smallint);
            await writer.WriteAsync(ack.DateAcknowledgedUtc, NpgsqlDbType.TimestampTz);
            if (ack.DateRespondedUtc is DateTime responded) await writer.WriteAsync(responded, NpgsqlDbType.TimestampTz);
            else await writer.WriteNullAsync();
        }
        await writer.CompleteAsync();
    }

    // WU-StatBadgeProducers: relationship_type_id is always 1 ("Inspired By") — the only lineage
    // type generated here, since it's the only one a UserStat counter reads. status_id mirrors
    // StoryLineageStatus (0=Pending/1=Approved/2=Rejected).
    private async Task CopyLineagesAsync(List<SeedLineageRow> lineages)
    {
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync("""
            COPY story_lineages (source_story_id, target_story_id, relationship_type_id, status_id,
                date_created)
            FROM STDIN (FORMAT BINARY)
            """);
        foreach (SeedLineageRow link in lineages)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(link.SourceStoryId, NpgsqlDbType.Integer);
            await writer.WriteAsync(link.TargetStoryId, NpgsqlDbType.Integer);
            await writer.WriteAsync((short)1, NpgsqlDbType.Smallint); // Inspired By
            await writer.WriteAsync(link.StatusId, NpgsqlDbType.Smallint);
            await writer.WriteAsync(link.DateCreatedUtc, NpgsqlDbType.TimestampTz);
        }
        await writer.CompleteAsync();
    }

    private async Task CopyChapterCommentsAsync(List<SeedChapterCommentRow> comments)
    {
        // TPT: base row first, child row second (comment_id shared PK/FK).
        await using (NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync("""
            COPY base_comments (comment_id, active_report_count, comment_text, is_taken_down,
                like_count, parent_comment_id, takedown_date, takedown_reason, user_id)
            FROM STDIN (FORMAT BINARY)
            """))
        {
            foreach (SeedChapterCommentRow comment in comments)
            {
                await writer.StartRowAsync();
                await writer.WriteAsync(comment.Id, NpgsqlDbType.Bigint);
                await writer.WriteAsync(0, NpgsqlDbType.Integer);
                await writer.WriteAsync(comment.Text, NpgsqlDbType.Text);
                await writer.WriteAsync(false, NpgsqlDbType.Boolean);
                await writer.WriteAsync(0, NpgsqlDbType.Integer); // like_count matches: no like rows generated
                if (comment.ParentCommentId is long parent) await writer.WriteAsync(parent, NpgsqlDbType.Bigint);
                else await writer.WriteNullAsync();
                await writer.WriteNullAsync();
                await writer.WriteNullAsync();
                await writer.WriteAsync(comment.UserId, NpgsqlDbType.Integer);
            }
            await writer.CompleteAsync();
        }

        await using (NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(
            "COPY chapter_comments (comment_id, chapter_id, date_posted, is_spoiler) FROM STDIN (FORMAT BINARY)"))
        {
            foreach (SeedChapterCommentRow comment in comments)
            {
                await writer.StartRowAsync();
                await writer.WriteAsync(comment.Id, NpgsqlDbType.Bigint);
                await writer.WriteAsync(comment.ChapterId, NpgsqlDbType.Integer);
                await writer.WriteAsync(comment.DatePostedUtc, NpgsqlDbType.TimestampTz);
                await writer.WriteAsync(comment.IsSpoiler, NpgsqlDbType.Boolean);
            }
            await writer.CompleteAsync();
        }
    }

    private async Task CopyNotificationsAsync(List<SeedNotificationRow> notifications)
    {
        const string copy = """
            COPY notifications (notification_id, date_created, is_read, notification_type_id,
                recipient_user_id, related_entity_id, source_user_id)
            FROM STDIN (FORMAT BINARY)
            """;
        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(copy);
        foreach (SeedNotificationRow notification in notifications)
        {
            await writer.StartRowAsync();
            await writer.WriteAsync(notification.Id, NpgsqlDbType.Bigint);
            await writer.WriteAsync(notification.DateCreatedUtc, NpgsqlDbType.TimestampTz);
            await writer.WriteAsync(notification.IsRead, NpgsqlDbType.Boolean);
            await writer.WriteAsync(notification.TypeId, NpgsqlDbType.Smallint);
            await writer.WriteAsync(notification.RecipientUserId, NpgsqlDbType.Integer);
            // related_entity_id is bigint since WU_InertFeatures — binary COPY rejects an int4 value
            // for an int8 column, so the row carries a long and is written as Bigint.
            await writer.WriteAsync(notification.RelatedEntityId, NpgsqlDbType.Bigint);
            if (notification.SourceUserId is int source) await writer.WriteAsync(source, NpgsqlDbType.Integer);
            else await writer.WriteNullAsync();
        }
        await writer.CompleteAsync();
    }

    private async Task ResyncSequencesAsync()
    {
        // COPY with explicit IDs bypasses the identity sequences — re-sync them so later
        // app-side inserts don't collide.
        await ExecuteAsync("""
            SELECT setval(pg_get_serial_sequence('"AspNetUsers"', 'id'), (SELECT MAX(id) FROM "AspNetUsers"));
            SELECT setval(pg_get_serial_sequence('stories', 'story_id'), (SELECT MAX(story_id) FROM stories));
            SELECT setval(pg_get_serial_sequence('chapters', 'chapter_id'), (SELECT MAX(chapter_id) FROM chapters));
            SELECT setval(pg_get_serial_sequence('chapter_contents', 'chapter_content_id'), (SELECT MAX(chapter_content_id) FROM chapter_contents));
            SELECT setval(pg_get_serial_sequence('recommendations', 'recommendation_id'), (SELECT MAX(recommendation_id) FROM recommendations));
            SELECT setval(pg_get_serial_sequence('base_comments', 'comment_id'), (SELECT MAX(comment_id) FROM base_comments));
            SELECT setval(pg_get_serial_sequence('notifications', 'notification_id'), (SELECT MAX(notification_id) FROM notifications));
            SELECT setval(pg_get_serial_sequence('tags', 'tag_id'), (SELECT MAX(tag_id) FROM tags));
            SELECT setval(pg_get_serial_sequence('story_characters', 'story_character_id'), (SELECT MAX(story_character_id) FROM story_characters));
            SELECT setval(pg_get_serial_sequence('story_character_pairings', 'story_character_pairing_id'), (SELECT COALESCE(MAX(story_character_pairing_id), 1) FROM story_character_pairings));
            SELECT setval(pg_get_serial_sequence('saved_tag_selections', 'saved_tag_selection_id'), (SELECT COALESCE(MAX(saved_tag_selection_id), 1) FROM saved_tag_selections));
            SELECT setval(pg_get_serial_sequence('saved_tag_selection_entries', 'saved_tag_selection_entry_id'), (SELECT COALESCE(MAX(saved_tag_selection_entry_id), 1) FROM saved_tag_selection_entries));
            SELECT setval(pg_get_serial_sequence('fanon_links', 'fanon_link_id'), (SELECT COALESCE(MAX(fanon_link_id), 1) FROM fanon_links));
            """);
    }

    private async Task ExecuteAsync(string sql)
    {
        await using NpgsqlCommand command = new(sql, connection) { CommandTimeout = 300 };
        await command.ExecuteNonQueryAsync();
    }

    private static async Task WriteNullableAsync(NpgsqlBinaryImporter writer, DateTime? value)
    {
        if (value is DateTime dt) await writer.WriteAsync(dt, NpgsqlDbType.TimestampTz);
        else await writer.WriteNullAsync();
    }
}
