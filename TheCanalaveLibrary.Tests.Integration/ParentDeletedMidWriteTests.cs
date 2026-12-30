using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A write whose parent is deleted between its check and its insert fails the insert's foreign key (23503).
/// Each answers as it does after the delete, never with a 500. That was fixed for a few writes while the
/// others still held the mistake, so every foreign key the model maps to a row the site deletes is in one of
/// two tables here: <see cref="Writes"/> drives the writes that can lose their parent, the delete interleaved
/// on its own connection just before the insert, or still uncommitted when the write starts, and
/// <see cref="NotDriven"/> holds the keys no case drives, each group with its reason. A new foreign key fails the
/// inventory until it is placed; a new write through a key already here does not, and the flush of views is in
/// <see cref="ViewCountFlushTests"/>, its table having no model.
/// A row the write itself changes can go the same way, and its save then finds nothing to change. The context
/// answers that as not found (<see cref="RowDeletedException"/>), which <see cref="RowWrites"/> drives with one edit
/// and one delete, beside the writes that give an answer of their own.
/// Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class ParentDeletedMidWriteTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _actorId;  // the active user: a moderator, and the admin of the group
    private int _targetId; // the other account
    private int _storyId;  // the other account's, with the chapter and the recommendation
    private int _chapterId;
    private int _recommendationId;
    private int _postId;
    private int _ownStoryId; // the actor's, filed in the group
    private int _ownPostId;  // the actor's, with the comment
    private long _commentId;
    private int _groupId;
    private int _folderId;
    private int _groupStoryId;
    private int _listId;
    private int _seriesId;

    private string DeleteTarget => $"DELETE FROM \"AspNetUsers\" WHERE id = {_targetId};";
    private string DeleteStory => $"DELETE FROM stories WHERE story_id = {_storyId};";
    private string DeleteOwnStory => $"DELETE FROM stories WHERE story_id = {_ownStoryId};";
    private string DeleteChapter => $"DELETE FROM chapters WHERE chapter_id = {_chapterId};";
    private string DeletePost => $"DELETE FROM base_blog_posts WHERE blog_post_id = {_postId};";
    private string DeleteComment => $"DELETE FROM base_comments WHERE comment_id = {_commentId};";
    private string DeleteRecommendation => $"DELETE FROM recommendations WHERE recommendation_id = {_recommendationId};";
    private string DeleteFolder => $"DELETE FROM group_folders WHERE group_folder_id = {_folderId};";

    /// <summary>Keyed "table.column · write", the column being the foreign key the delete breaks.</summary>
    private static readonly Dictionary<string, Func<ParentDeletedMidWriteTests, Task>> Writes = new()
    {
        ["chapter_comments.chapter_id · PostChapterComment"] = async t =>
        {
            await t.RefusesAsync<ServerCommentWriteService, KeyNotFoundException>("INSERT INTO base_comments", t.DeleteChapter,
                s => s.PostChapterCommentAsync(new() { ChapterId = t._chapterId, CommentText = "<p>hi</p>" }),
                $"Chapter {t._chapterId} not found.");
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM base_comments WHERE comment_id <> {t._commentId}")).Should().Be(0);
        },
        ["base_comments.parent_comment_id · PostChapterComment"] = async t =>
        {
            long parentId;
            using (IServiceScope scope = t.Factory.Services.CreateScope())
                parentId = await scope.ServiceProvider.GetRequiredService<ICommentWriteService>()
                    .PostChapterCommentAsync(new() { ChapterId = t._chapterId, CommentText = "<p>root</p>" });
            await t.RefusesAsync<ServerCommentWriteService, KeyNotFoundException>("INSERT INTO base_comments",
                $"DELETE FROM base_comments WHERE comment_id = {parentId};",
                s => s.PostChapterCommentAsync(new() { ChapterId = t._chapterId, ParentCommentId = parentId, CommentText = "<p>reply</p>" }),
                $"Parent comment {parentId} not found on chapter {t._chapterId}.");
        },
        ["blog_post_comments.blog_post_id · PostBlogPostComment"] = t => t.RefusesAsync<ServerCommentWriteService, KeyNotFoundException>(
            "INSERT INTO base_comments", t.DeletePost,
            s => s.PostBlogPostCommentAsync(new() { BlogPostId = t._postId, CommentText = "<p>hi</p>" }),
            $"Blog post {t._postId} not found."),
        ["user_profile_comments.profile_user_id · PostUserProfileComment"] = t => t.RefusesAsync<ServerCommentWriteService, KeyNotFoundException>(
            "INSERT INTO base_comments", t.DeleteTarget,
            s => s.PostUserProfileCommentAsync(new(t._targetId, null, "<p>hi</p>")),
            $"Profile user {t._targetId} not found."),
        ["comment_likes.comment_id · SetLike"] = t => t.RefusesAsync<ServerCommentWriteService, KeyNotFoundException>(
            "INSERT INTO comment_likes", t.DeleteComment, s => s.SetLikeAsync(t._commentId, true), $"Comment {t._commentId} not found."),

        ["followed_users.followed_user_id · Follow"] = t => t.RefusesAsync<ServerFollowingWriteService, KeyNotFoundException>(
            "INSERT INTO followed_users", t.DeleteTarget, s => s.FollowAsync(t._targetId), $"User {t._targetId} not found."),
        ["vouches.vouched_user_id · Vouch"] = t => t.RefusesAsync<ServerFollowingWriteService, KeyNotFoundException>(
            "INSERT INTO vouches", t.DeleteTarget, s => s.VouchAsync(t._targetId, null), $"User {t._targetId} not found."),

        ["blog_post_polls.blog_post_id · CreateBlogPostPoll"] = async t =>
        {
            PollEditDto dto = new()
            {
                PollName = "Starter?", ResultsVisibility = PollResultsVisibility.Always, AnonymityMode = PollAnonymityMode.Anonymous,
                Options = [new PollOptionEditDto(null, "Turtwig"), new PollOptionEditDto(null, "Piplup")],
            };
            int postId = await t.SeedProfileBlogPostAsync(t._actorId);
            await t.RefusesAsync<ServerPollWriteService, KeyNotFoundException>("INSERT INTO base_polls",
                $"DELETE FROM base_blog_posts WHERE blog_post_id = {postId};",
                s => s.CreateBlogPostPollAsync(postId, dto), $"Blog post {postId} not found.");
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM base_polls")).Should().Be(0);
        },
        ["blog_post_likes.blog_post_id · SetLike"] = t => t.RefusesAsync<ServerBlogPostWriteService, KeyNotFoundException>(
            "INSERT INTO blog_post_likes", t.DeletePost, s => s.SetLikeAsync(t._postId, true), $"Blog post {t._postId} not found."),
        ["profile_blog_posts.story_id · CreateProfileBlogPost"] = t => t.RefusesAsync<ServerBlogPostWriteService, BlogPostValidationException>(
            "INSERT INTO base_blog_posts", t.DeleteOwnStory,
            s => s.CreateProfileBlogPostAsync(new() { Title = "Post", Content = "<p>text</p>", StoryId = t._ownStoryId }),
            BlogPostValidations.LinkedStoryRefusal),
        ["profile_blog_posts.story_id · UpdateBlogPost"] = async t =>
        {
            await t.RefusesAsync<ServerBlogPostWriteService, BlogPostValidationException>("UPDATE base_blog_posts", t.DeleteOwnStory,
                s => s.UpdateBlogPostAsync(new() { BlogPostId = t._ownPostId, Title = "Edited", Content = "<p>text</p>", StoryId = t._ownStoryId }),
                BlogPostValidations.LinkedStoryRefusal);
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM base_blog_posts WHERE title = 'Edited'")).Should().Be(0);
        },

        ["group_stories.story_id · AddStory"] = t => t.RefusesAsync<ServerGroupWriteService, KeyNotFoundException>(
            "INSERT INTO group_stories", t.DeleteStory,
            s => s.AddStoryAsync(new() { GroupId = t._groupId, StoryId = t._storyId }), $"Story {t._storyId} not found."),
        ["group_folder_group_story.group_folders_group_folder_id · AddStory"] = async t =>
        {
            await t.RefusesAsync<ServerGroupWriteService, KeyNotFoundException>("INSERT INTO group_stories", t.DeleteFolder,
                s => s.AddStoryAsync(new() { GroupId = t._groupId, StoryId = t._storyId, GroupFolderId = t._folderId }),
                $"Folder {t._folderId} not found.");
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM group_stories WHERE story_id = {t._storyId}")).Should().Be(0);
        },
        ["group_folder_group_story.group_folders_group_folder_id · AssignStoryToFolder"] = t => t.RefusesAsync<ServerGroupWriteService, KeyNotFoundException>(
            "INSERT INTO group_folder_group_story", t.DeleteFolder,
            s => s.AssignStoryToFolderAsync(t._groupStoryId, t._folderId), $"Folder {t._folderId} not found."),
        ["group_folder_group_story.group_stories_group_story_id · AssignStoryToFolder"] = t => t.RefusesAsync<ServerGroupWriteService, KeyNotFoundException>(
            "INSERT INTO group_folder_group_story", $"DELETE FROM group_stories WHERE group_story_id = {t._groupStoryId};",
            s => s.AssignStoryToFolderAsync(t._groupStoryId, t._folderId), $"GroupStory {t._groupStoryId} not found."),
        ["group_folders.parent_folder_id · CreateFolder"] = t => t.RefusesAsync<ServerGroupWriteService, KeyNotFoundException>(
            "INSERT INTO group_folders", t.DeleteFolder,
            s => s.CreateFolderAsync(new() { GroupId = t._groupId, ParentFolderId = t._folderId, Name = "Sub" }),
            $"Folder {t._folderId} not found."),

        ["custom_list_entries.story_id · AddStory"] = t => t.RefusesAsync<ServerCustomListWriteService, KeyNotFoundException>(
            "INSERT INTO custom_list_entries", t.DeleteStory, s => s.AddStoryAsync(t._listId, t._storyId), $"Story {t._storyId} not found."),
        ["custom_list_entries.story_id · CloneList"] = async t =>
        {
            await t.ExecuteAsync($"""
                INSERT INTO custom_list_entries (list_id, story_id, date_added)
                VALUES ({t._listId}, {t._storyId}, now()), ({t._listId}, {t._ownStoryId}, now());
                """);
            int cloneId = 0;
            await t.InterleaveAsync<ServerCustomListWriteService>("FOR KEY SHARE", t.DeleteStory,
                async s => cloneId = await s.CloneListAsync(t._listId));
            (await t.CountAsync($"SELECT story_id AS \"Value\" FROM custom_list_entries WHERE list_id = {cloneId}"))
                .Should().Be(t._ownStoryId, "the deleted story is left out and the rest is copied");
        },
        ["custom_list_entries.list_id · AddStory"] = t => t.RefusesAsync<ServerCustomListWriteService, KeyNotFoundException>(
            "INSERT INTO custom_list_entries", $"DELETE FROM custom_lists WHERE custom_list_id = {t._listId};",
            s => s.AddStoryAsync(t._listId, t._storyId), $"Custom list {t._listId} not found."),

        ["series_entries.story_id · AddStory"] = t => t.RefusesAsync<ServerSeriesWriteService, KeyNotFoundException>(
            "INSERT INTO series_entries", t.DeleteOwnStory, s => s.AddStoryAsync(t._seriesId, t._ownStoryId), $"Story {t._ownStoryId} not found."),
        ["series_entries.series_id · AddStory"] = t => t.RefusesAsync<ServerSeriesWriteService, KeyNotFoundException>(
            "INSERT INTO series_entries", $"DELETE FROM series WHERE series_id = {t._seriesId};",
            s => s.AddStoryAsync(t._seriesId, t._ownStoryId), $"Series {t._seriesId} not found."),

        ["recommendations.story_id · Submit"] = t => t.RefusesAsync<ServerRecommendationWriteService, KeyNotFoundException>(
            "INSERT INTO recommendations", t.DeleteStory,
            s => s.SubmitAsync(new(t._storyId, $"<p>{string.Join(' ', Enumerable.Repeat("word", 200))}</p>")), $"Story {t._storyId} not found."),
        ["recommendation_likes.recommendation_id · SetLike"] = t => t.RefusesAsync<ServerRecommendationWriteService, KeyNotFoundException>(
            "INSERT INTO recommendation_likes", t.DeleteRecommendation,
            s => s.SetLikeAsync(t._recommendationId, true), $"Recommendation {t._recommendationId} not found."),

        ["story_lineages.source_story_id · RequestLineage"] = t => t.RefusesAsync<ServerStoryLineageWriteService, StoryLineageValidationException>(
            "INSERT INTO story_lineages", t.DeleteOwnStory,
            s => s.RequestLineageAsync(new() { SourceStoryId = t._ownStoryId, TargetStoryId = t._storyId, TypeId = 1 }),
            "The source story could not be found."),
        ["story_lineages.target_story_id · RequestLineage"] = t => t.RefusesAsync<ServerStoryLineageWriteService, StoryLineageValidationException>(
            "INSERT INTO story_lineages", t.DeleteStory,
            s => s.RequestLineageAsync(new() { SourceStoryId = t._ownStoryId, TargetStoryId = t._storyId, TypeId = 1 }),
            "The target story could not be found."),
        ["story_acknowledgments.story_id · RequestAcknowledgment"] = t => t.RefusesAsync<ServerStoryAcknowledgmentWriteService, StoryAcknowledgmentValidationException>(
            "INSERT INTO story_acknowledgments", t.DeleteOwnStory,
            s => s.RequestAcknowledgmentAsync(new() { StoryId = t._ownStoryId, AcknowledgedUserId = t._targetId, AcknowledgmentRoleId = 1 }),
            "The story could not be found."),
        ["story_acknowledgments.acknowledged_user_id · RequestAcknowledgment"] = t => t.RefusesAsync<ServerStoryAcknowledgmentWriteService, StoryAcknowledgmentValidationException>(
            "INSERT INTO story_acknowledgments", t.DeleteTarget,
            s => s.RequestAcknowledgmentAsync(new() { StoryId = t._ownStoryId, AcknowledgedUserId = t._targetId, AcknowledgmentRoleId = 1 }),
            "The selected user could not be found."),
        ["story_tags.story_id · AdoptAll"] = async t =>
        {
            int targetTagId;
            using (IServiceScope scope = t.Factory.Services.CreateScope())
            {
                ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                Tag baseTag = new() { TagName = "Region", TagTypeId = TagTypeEnum.Setting, AllowCustomName = true };
                FanonLink link = new()
                {
                    NormalizedName = "orre", BaseTag = baseTag, TargetTag = new() { TagName = "Orre", TagTypeId = TagTypeEnum.Setting },
                    DateLinked = DateTime.UtcNow,
                };
                db.AddRange(link, new StoryTag { StoryId = t._ownStoryId, Tag = baseTag, CustomName = "Orre" });
                await db.SaveChangesAsync();
                targetTagId = link.TargetTagId;
            }
            await t.InterleaveAsync<ServerFanonWriteService>("INSERT INTO story_tags", $"""
                DO $$
                BEGIN
                    PERFORM set_config('lock_timeout', '1s', true);
                    {t.DeleteOwnStory}
                EXCEPTION WHEN lock_not_available THEN
                    NULL; -- the adoption holds the story, so the delete waited
                END $$;
                """, async s => (await s.AdoptAllAsync(targetTagId)).Should().Be(new AdoptResultDto(1, 0)));
        },
        ["story_characters.character_tag_id · CreateStory"] = async t =>
        {
            (int tagId, _) = await t.SeedTagsAsync();
            CreateStoryDTO story = await t.FilledAsync(new CreateStoryDTO());
            story.StoryCharacters.Add(new() { CharacterTagId = tagId });
            await t.RefusesAStoryAsync(tagId, s => s.CreateStoryAsync(story));
        },
        ["story_tags.tag_id · UpdateStory"] = async t =>
        {
            StoryUpdateDTO story = await t.FilledAsync(new StoryUpdateDTO { StoryId = t._ownStoryId });
            await t.RefusesAStoryAsync(story.StoryTags[0].TagId, s => s.UpdateStoryAsync(story));
        },
        ["fanon_links.base_tag_id+tag_type_id · LinkGroup"] = async t =>
        {
            (int tagId, int otherId) = await t.SeedTagsAsync();
            await t.WaitsAndRefusesAsync<IFanonWriteService, KeyNotFoundException>($"DELETE FROM tags WHERE tag_id = {tagId}",
                s => s.LinkGroupAsync(new("Riley", tagId, otherId)), $"Base tag {tagId} not found.");
        },
        ["fanon_links.target_tag_id+tag_type_id · LinkGroup"] = async t =>
        {
            (int tagId, int otherId) = await t.SeedTagsAsync();
            await t.WaitsAndRefusesAsync<IFanonWriteService, KeyNotFoundException>($"DELETE FROM tags WHERE tag_id = {tagId}",
                s => s.LinkGroupAsync(new("Riley", otherId, tagId)), $"Target tag {tagId} not found.");
        },
        ["tags.parent_tag_id · CreateTag"] = async t =>
        {
            (int tagId, _) = await t.SeedTagsAsync();
            await t.WaitsAndRefusesAsync<ITagWriteService, TagValidationException>($"DELETE FROM tags WHERE tag_id = {tagId}",
                s => s.CreateTagAsync(new() { TagName = "Child", TagTypeId = TagTypeEnum.Character, ParentTagId = tagId }),
                "The selected parent tag does not exist.");
        },
        ["tags.parent_tag_id · UpdateTag"] = async t =>
        {
            (int tagId, int otherId) = await t.SeedTagsAsync();
            await t.WaitsAndRefusesAsync<ITagWriteService, TagValidationException>($"DELETE FROM tags WHERE tag_id = {tagId}",
                s => s.UpdateTagAsync(new() { TagId = otherId, TagName = "Child", TagTypeId = TagTypeEnum.Character, ParentTagId = tagId }),
                "The selected parent tag does not exist.");
        },
        ["saved_tag_selection_entries.tag_id · Create"] = async t =>
        {
            (int tagId, int otherId) = await t.SeedTagsAsync();
            await t.WaitsAndRefusesAsync<ISavedTagSelectionWriteService, SavedTagSelectionValidationException>($"DELETE FROM tags WHERE tag_id = {tagId}",
                s => s.CreateAsync(new("Mine", null, false, [otherId], [tagId])), $"Tag(s) {tagId} don't exist.");
        },
        ["saved_tag_selection_entries.tag_id · Update"] = async t =>
        {
            (int tagId, int otherId) = await t.SeedTagsAsync();
            int id = await t.WithAsync<ISavedTagSelectionWriteService, int>(s => s.CreateAsync(new("Mine", null, false, [otherId], [])));
            await t.WaitsAndRefusesAsync<ISavedTagSelectionWriteService, SavedTagSelectionValidationException>($"DELETE FROM tags WHERE tag_id = {tagId}",
                s => s.UpdateAsync(id, new(IncludedTagIds: [tagId])), $"Tag(s) {tagId} don't exist.");
        },
        ["saved_tag_selection_entries.tag_id · CopyPublicSelection"] = async t =>
        {
            (int tagId, int otherId) = await t.SeedTagsAsync();
            SavedTagSelection source = new()
            {
                UserId = t._targetId, Nickname = "Theirs", IsPublic = true, DateCreated = DateTime.UtcNow,
                Entries = [new() { TagId = tagId }, new() { TagId = otherId }],
            };
            await t.SeedAsync(source);
            int copyId = 0;
            await t.LeavesOutAsync<ISavedTagSelectionWriteService>($"""
                UPDATE saved_tag_selections SET nickname = 'Fewer' WHERE saved_tag_selection_id = {source.SavedTagSelectionId};
                DELETE FROM saved_tag_selection_entries WHERE tag_id = {tagId};
                DELETE FROM tags WHERE tag_id = {tagId};
                """, async s => copyId = await s.CopyPublicSelectionAsync(source.SavedTagSelectionId));
            (await t.CountAsync($"SELECT tag_id AS \"Value\" FROM saved_tag_selection_entries WHERE saved_tag_selection_id = {copyId}"))
                .Should().Be(otherId, "a tag its owner took out meanwhile is not copied");
        },
        ["tag_adoption_states.target_tag_id · SetDismissed"] = async t =>
        {
            (int tagId, _) = await t.SeedTagsAsync();
            await t.RefusesAsync<ServerFanonWriteService, KeyNotFoundException>("INSERT INTO tag_adoption_states",
                $"DELETE FROM tags WHERE tag_id = {tagId};", s => s.SetDismissedAsync(tagId, true), $"Tag {tagId} not found.");
        },
        ["story_characters.story_id · UpdateStory"] = async t =>
        {
            (int tagId, _) = await t.SeedTagsAsync();
            StoryUpdateDTO story = await t.FilledAsync(new StoryUpdateDTO { StoryId = t._ownStoryId });
            story.StoryCharacters.Add(new() { CharacterTagId = tagId });
            await t.WaitsAndRefusesAsync<IStoryWriteService, KeyNotFoundException>(t.DeleteOwnStory,
                s => s.UpdateStoryAsync(story), $"Story with ID {t._ownStoryId} not found.");
        },
        ["poll_options.poll_id · UpdatePoll"] = async t =>
        {
            (int pollId, PollEditDto poll) = await t.SeedPollAsync();
            poll.Options.Add(new(null, "Chimchar"));
            await t.WaitsAndRefusesAsync<IPollWriteService, KeyNotFoundException>($"DELETE FROM base_polls WHERE poll_id = {pollId};",
                s => s.UpdatePollAsync(pollId, poll), $"Poll {pollId} not found.");
        },
        ["story_arcs.story_id · CreateArc"] = t => t.RefusesAsync<ServerStoryArcWriteService, KeyNotFoundException>(
            "SELECT 1 FROM stories", t.DeleteOwnStory, s => s.CreateArcAsync(new(t._ownStoryId, "Arc", 1, 1, [])), $"Story {t._ownStoryId} not found."),
        ["chapters.story_id · CreateChapter"] = t => t.RefusesAsync<ServerChapterWriteService, KeyNotFoundException>(
            "SELECT 1 FROM stories", t.DeleteOwnStory,
            s => s.CreateChapterAsync(new() { StoryId = t._ownStoryId, ChapterText = "<p>text</p>" }), $"Story {t._ownStoryId} not found."),
        ["AspNetUsers.pinned_story_id · UpdateAuthorSettings"] = t => t.RefusesAsync<ServerUserSettingsService, UserSettingsValidationException>(
            "UPDATE \"AspNetUsers\"", t.DeleteOwnStory, s => s.UpdateAuthorSettingsAsync(new(Rating.E, t._ownStoryId)),
            $"Story {t._ownStoryId} cannot be pinned*"),

        ["user_chapter_interactions.chapter_id · SetChapterRead"] = t => t.RefusesAsync<ServerChapterReadMarkWriteService, KeyNotFoundException>(
            "INSERT INTO user_chapter_interactions", t.DeleteChapter,
            s => s.SetChapterReadAsync(t._chapterId, isRead: true), $"Chapter {t._chapterId} not found."),
        ["user_chapter_interactions.chapter_id · SetAllChaptersRead"] = async t =>
        {
            int secondId = await t.SeedChapterAsync(t._storyId, chapterNumber: 2);
            await t.InterleaveAsync<ServerChapterReadMarkWriteService>("INSERT INTO user_chapter_interactions", t.DeleteChapter,
                s => s.SetAllChaptersReadAsync(t._storyId, [t._chapterId, secondId], isRead: true));
            (await t.CountAsync($"SELECT chapter_id AS \"Value\" FROM user_chapter_interactions WHERE is_read"))
                .Should().Be(secondId, "the deleted chapter is left out and the rest is marked");
        },
        ["user_chapter_interactions.chapter_id · SetAllChaptersRead, no chapter left"] = async t =>
        {
            await t.ExecuteAsync($"UPDATE stories SET story_status_id = {(short)StoryStatusEnum.Completed} WHERE story_id = {t._storyId};");
            await t.InterleaveAsync<ServerChapterReadMarkWriteService>("INSERT INTO user_chapter_interactions", t.DeleteChapter,
                s => s.SetAllChaptersReadAsync(t._storyId, [t._chapterId], isRead: true));
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM user_story_interactions"))
                .Should().Be(0, "a story none of whose chapters was marked is neither started nor completed");
        },
        ["user_chapter_interactions.chapter_id · SetAllChaptersRead, the story deleted"] = t => t.RefusesAsync<ServerChapterReadMarkWriteService, KeyNotFoundException>(
            "INSERT INTO user_chapter_interactions", t.DeleteStory,
            s => s.SetAllChaptersReadAsync(t._storyId, [t._chapterId], isRead: true), $"Story {t._storyId} not found."),

        ["user_story_interactions.story_id · SetState"] = t => t.RefusesAsync<ServerUserStoryInteractionWriteService, KeyNotFoundException>(
            "INSERT INTO user_story_interactions", t.DeleteStory,
            s => s.SetUserStoryInteractionStateAsync(t._storyId, new(IsFavorite: true)), $"Story {t._storyId} not found."),
        ["user_story_recommendation_sources.source_recommendation_id · SetReadItLaterFromRecommendation"] = async t =>
        {
            await t.InterleaveAsync<ServerUserStoryInteractionWriteService>("SELECT 1 FROM recommendations",
                t.DeleteRecommendation, s => s.SetReadItLaterFromRecommendationAsync(t._recommendationId));
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM user_story_interactions WHERE is_read_it_later"))
                .Should().Be(1, "the reader's save lands, without the attribution");
        },

        ["conversation_participants.user_id · StartConversation"] = t => t.RefusesAsync<ServerMessagingWriteService, KeyNotFoundException>(
            "INSERT INTO conversations", t.DeleteTarget,
            s => s.StartConversationAsync(new(t._targetId, "Hello", "<p>hi</p>")), $"Recipient user {t._targetId} not found."),

        ["spotlight_slots.granted_to_user_id · GrantSlot"] = t => t.RefusesAsync<ServerSpotlightSlotAllocator, SpotlightValidationException>(
            "INSERT INTO spotlight_slots", t.DeleteTarget,
            s => s.GrantSlotAsync(t._targetId, SpotlightSlotSource.ModAward), "That user does not exist."),
        ["community_spotlights.story_id · RedeemSlot"] = t => t.RefusesABookingAsync(null, t.DeleteStory, "Story not found."),
        ["community_spotlights.recommendation_id · RedeemSlot"] = t => t.RefusesABookingAsync(
            t._recommendationId, t.DeleteRecommendation, "That recommendation doesn't belong to the chosen story."),

        ["reports.reported_user_id · SubmitReport on the account"] = t => t.RefusesAsync<ServerModerationWriteService, KeyNotFoundException>(
            "INSERT INTO reports", t.DeleteTarget,
            s => s.SubmitReportAsync(new(ReportedEntityType.User, t._targetId, 1, null)), "The reported User could not be found."),
        ["reports.reported_user_id · SubmitReport on its story"] = async t =>
        {
            await t.InterleaveAsync<ServerModerationWriteService>("INSERT INTO reports", t.DeleteTarget,
                s => s.SubmitReportAsync(new(ReportedEntityType.Story, t._storyId, 1, null)));
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM reports WHERE reported_entity_id = {t._storyId} AND reported_user_id IS NULL"))
                .Should().Be(1, "content whose author is gone stays reportable");
        },
        ["reports.reported_user_id · AssignGroupAdmin"] = async t =>
        {
            await t.ExecuteAsync($"""
                UPDATE groups SET creator_id = {t._targetId} WHERE group_id = {t._groupId};
                UPDATE group_members SET role = {(short)GroupRole.Member} WHERE group_id = {t._groupId};
                """);
            await t.InterleaveAsync<ServerModerationWriteService>("INSERT INTO reports", t.DeleteTarget,
                s => s.AssignGroupAdminAsync(t._groupId, t._actorId, "no admin left"));
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM group_members WHERE group_id = {t._groupId} AND role = {(short)GroupRole.Admin}"))
                .Should().Be(1, "the founder's deletion does not stop the assignment");
        },
        ["reports.reported_user_id · ApplyAccountActionToUser"] = t => t.RefusesAsync<ServerModerationWriteService, KeyNotFoundException>(
            "FOR NO KEY UPDATE", t.DeleteTarget,
            s => s.ApplyAccountActionToUserAsync(t._targetId, 1, ModeratorActionType.WarnUser, "spam"), $"User {t._targetId} was not found."),
        ["reports.reported_user_id · ReinstateUser"] = async t =>
        {
            await t.ExecuteAsync($"UPDATE \"AspNetUsers\" SET account_status = {(short)AccountStatusEnum.Banned} WHERE id = {t._targetId};");
            await t.RefusesAsync<ServerModerationWriteService, KeyNotFoundException>("FOR NO KEY UPDATE", t.DeleteTarget,
                s => s.ReinstateUserAsync(t._targetId, "appealed"), $"User {t._targetId} was not found.");
        },
        ["reports.reported_user_id · SetCanAutoApprove"] = t => t.RefusesAsync<ServerModerationWriteService, KeyNotFoundException>(
            "FOR NO KEY UPDATE", t.DeleteTarget,
            s => s.SetCanAutoApproveAsync(t._targetId, false, 1, "spam"), $"User {t._targetId} was not found."),

        ["notifications.recipient_user_id · NotifyNewSiteAnnouncement"] = async t =>
        {
            int memberId = await t.SeedUserAsync();
            await t.LeavesOutAsync<INotificationProducer>(t.DeleteTarget, s => s.NotifyNewSiteAnnouncementAsync(t._ownPostId, t._actorId));
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM notifications WHERE recipient_user_id = {memberId}"))
                .Should().Be(1, "one deleted member does not cost the others the announcement");
        },
        ["notifications.source_user_id · NotifyPollUpdated"] = async t =>
        {
            await t.LeavesOutAsync<INotificationProducer>(t.DeleteTarget, s => s.NotifyPollUpdatedAsync(t._targetId, [t._actorId], t._postId));
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM notifications WHERE recipient_user_id = {t._actorId} AND source_user_id IS NULL"))
                .Should().Be(1, "a deleted poll owner leaves the voters' notifications without a source");
        },
        ["tag_adoption_states.user_id · NotifyNewAuthors"] = async t =>
        {
            int baseTagId;
            using (IServiceScope scope = t.Factory.Services.CreateScope())
            {
                ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                Tag baseTag = new() { TagName = "Region", TagTypeId = TagTypeEnum.Setting, AllowCustomName = true };
                db.AddRange(
                    new FanonLink
                    {
                        NormalizedName = "orre", BaseTag = baseTag, TargetTag = new() { TagName = "Orre", TagTypeId = TagTypeEnum.Setting },
                        DateLinked = DateTime.UtcNow,
                    },
                    new StoryTag { StoryId = t._ownStoryId, Tag = baseTag, CustomName = "Orre" },
                    new StoryTag { StoryId = t._storyId, Tag = baseTag, CustomName = "Orre" });
                await db.SaveChangesAsync();
                baseTagId = baseTag.TagId;
            }
            await t.LeavesOutAsync<IFanonWriteService>(t.DeleteTarget,
                async s => (await s.NotifyNewAuthorsAsync("Orre", baseTagId)).Should().Be(1, "the other author is invited"));
            (await t.CountAsync($"SELECT user_id AS \"Value\" FROM tag_adoption_states")).Should().Be(t._actorId);
        },
        ["user_notification_settings.user_id · Unsubscribe"] = async t =>
        {
            using IServiceScope scope = t.Factory.Services.CreateScope();
            await using ReadOnlyApplicationDbContext readDb = await scope.ServiceProvider
                .GetRequiredService<IDbContextFactory<ReadOnlyApplicationDbContext>>().CreateDbContextAsync();
            await t.LeavesOutAsync<ApplicationDbContext>(t.DeleteTarget, async writeDb =>
                (await NotificationSettingUpsert.UnsubscribeAsync(writeDb, readDb, t._targetId, NotificationTypeEnum.NewStoryComment))
                    .Should().Be(NotificationSettingUpsert.UnsubscribeResult.UserGone, "the link of a deleted account is no longer valid"));
        },
        ["user_stats.user_id · RecalculateAll"] = async t =>
        {
            await t.ExecuteAsync("DELETE FROM user_stats;");
            await t.LeavesOutAsync<UserStatRecalculator>(t.DeleteTarget, s => s.RecalculateAllAsync());
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM user_stats WHERE user_id = {t._actorId}")).Should().Be(1);
        },
        ["user_chapter_interactions.chapter_id · ReadingProgressFlush"] = async t =>
        {
            int secondId = await t.SeedChapterAsync(t._storyId, chapterNumber: 2);
            ReadingProgressBuffer buffer = t.Factory.Services.GetRequiredService<ReadingProgressBuffer>();
            buffer.Record(t._actorId, t._chapterId, 0.5f);
            buffer.Record(t._actorId, secondId, 0.5f);
            await t.LeavesOutAsync<ReadingProgressFlusher>(t.DeleteChapter, s => s.FlushAsync());
            (await t.CountAsync($"SELECT chapter_id AS \"Value\" FROM user_chapter_interactions")).Should().Be(secondId);
        },
        ["user_chapter_interactions.user_id · ReadingProgressFlush"] = async t =>
        {
            ReadingProgressBuffer buffer = t.Factory.Services.GetRequiredService<ReadingProgressBuffer>();
            buffer.Record(t._actorId, t._chapterId, 0.5f);
            buffer.Record(t._targetId, t._chapterId, 0.5f);
            await t.LeavesOutAsync<ReadingProgressFlusher>(t.DeleteTarget, s => s.FlushAsync());
            (await t.CountAsync($"SELECT user_id AS \"Value\" FROM user_chapter_interactions")).Should().Be(t._actorId);
        },
    };

    /// <summary>The writes that lose a row they change, keyed "the row · write": each answers as the same call does once
    /// that row is gone, refused where it was the record itself, done with the rest where it was a part of the work.</summary>
    private static readonly Dictionary<string, Func<ParentDeletedMidWriteTests, Task>> RowWrites = new()
    {
        ["the list · RenameList"] = t => t.RefusesAsync<ServerCustomListWriteService, KeyNotFoundException>("UPDATE custom_lists",
            $"DELETE FROM custom_lists WHERE custom_list_id = {t._listId};", s => s.RenameListAsync(t._listId, "Renamed"), "*"),
        ["the series · UpdateSeries"] = t => t.WaitsAndRefusesAsync<ISeriesWriteService, KeyNotFoundException>(
            $"DELETE FROM series WHERE series_id = {t._seriesId};", s => s.UpdateSeriesAsync(new() { SeriesId = t._seriesId, Name = "Renamed" }), "*"),
        ["the series · DeleteSeries"] = t => t.RefusesAsync<ServerSeriesWriteService, KeyNotFoundException>("DELETE FROM series",
            $"DELETE FROM series WHERE series_id = {t._seriesId};", s => s.DeleteSeriesAsync(t._seriesId), "*"),
        ["a story of the series · SwapStories"] = async t =>
        {
            int otherStoryId = await t.SeedStoryAsync(t._actorId);
            foreach (int storyId in new[] { t._ownStoryId, otherStoryId })
                await t.WithAsync<ISeriesWriteService>(s => s.AddStoryAsync(t._seriesId, storyId));
            await t.RefusesAsync<ServerSeriesWriteService, SeriesValidationException>("UPDATE series_entries", $"DELETE FROM series_entries WHERE story_id = {otherStoryId};",
                s => s.SwapStoriesAsync(t._seriesId, t._ownStoryId, otherStoryId), "The stories were reordered after this list loaded*");
        },

        ["the declined credit · RequestAcknowledgment"] = async t =>
        {
            await t.SeedAsync(new StoryAcknowledgment
            {
                StoryId = t._ownStoryId, AcknowledgedUserId = t._targetId, AcknowledgmentRoleId = 1, StatusId = StoryAcknowledgmentStatus.Declined,
                DateAcknowledged = DateTime.UnixEpoch,
            });
            await t.InterleaveAsync<ServerStoryAcknowledgmentWriteService>("INSERT INTO story_acknowledgments", "DELETE FROM story_acknowledgments;",
                s => s.RequestAcknowledgmentAsync(new()
                {
                    StoryId = t._ownStoryId, AcknowledgedUserId = t._targetId, AcknowledgmentRoleId = 1, RefusedRequestDate = DateTime.UnixEpoch,
                }));
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM story_acknowledgments WHERE status_id = {(short)StoryAcknowledgmentStatus.Pending}"))
                .Should().Be(1, "a revoked credit can be asked for again");
        },
        ["the rejected link · RequestLineage"] = async t =>
        {
            await t.SeedAsync(new StoryLineage
            {
                SourceStoryId = t._ownStoryId, TargetStoryId = t._storyId, RelationshipTypeId = 1, StatusId = StoryLineageStatus.Rejected,
                DateCreated = DateTime.UnixEpoch,
            });
            await t.InterleaveAsync<ServerStoryLineageWriteService>("INSERT INTO story_lineages", "DELETE FROM story_lineages;",
                s => s.RequestLineageAsync(new()
                {
                    SourceStoryId = t._ownStoryId, TargetStoryId = t._storyId, TypeId = 1, RefusedRequestDate = DateTime.UnixEpoch,
                }));
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM story_lineages WHERE status_id = {(short)StoryLineageStatus.Pending}"))
                .Should().Be(1, "a removed link can be asked for again");
        },
        // Asked for in another tab, and refused there, between this request's look and its write.
        ["the credit declined since · RequestAcknowledgment"] = async t =>
        {
            await t.InterleaveAsync<ServerStoryAcknowledgmentWriteService>("INSERT INTO story_acknowledgments", $"""
                INSERT INTO story_acknowledgments (story_id, acknowledged_user_id, acknowledgment_role_id, status_id, date_acknowledged)
                VALUES ({t._ownStoryId}, {t._targetId}, 1, {(short)StoryAcknowledgmentStatus.Declined}, now());
                """, async s => await FluentActions.Awaiting(() => s.RequestAcknowledgmentAsync(
                    new() { StoryId = t._ownStoryId, AcknowledgedUserId = t._targetId, AcknowledgmentRoleId = 1 }))
                .Should().ThrowAsync<StoryAcknowledgmentValidationException>().WithMessage("*has been declined since*"));
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM story_acknowledgments WHERE status_id = {(short)StoryAcknowledgmentStatus.Declined}"))
                .Should().Be(1);
        },
        ["the link rejected since · RequestLineage"] = async t =>
        {
            await t.InterleaveAsync<ServerStoryLineageWriteService>("INSERT INTO story_lineages", $"""
                INSERT INTO story_lineages (source_story_id, target_story_id, relationship_type_id, status_id, date_created)
                VALUES ({t._ownStoryId}, {t._storyId}, 1, {(short)StoryLineageStatus.Rejected}, now());
                """, async s => await FluentActions.Awaiting(() => s.RequestLineageAsync(
                    new() { SourceStoryId = t._ownStoryId, TargetStoryId = t._storyId, TypeId = 1 }))
                .Should().ThrowAsync<StoryLineageValidationException>().WithMessage("*has been rejected since*"));
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM story_lineages WHERE status_id = {(short)StoryLineageStatus.Rejected}"))
                .Should().Be(1);
        },
        ["the version, with its chapter · UpdateChapterContent"] = async t =>
        {
            int chapterId = await t.WithAsync<IChapterWriteService, int>(s => s.CreateChapterAsync(new() { StoryId = t._ownStoryId, ChapterText = "<p>one</p>" }));
            int contentId = await t.CountAsync($"SELECT primary_content_id::int AS \"Value\" FROM chapters WHERE chapter_id = {chapterId}");
            // The delete's locks in its order: a save that held the version by then would deadlock with it.
            await t.WhileUncommittedAsync($"SELECT 1 FROM stories FOR NO KEY UPDATE; SELECT 1 FROM chapters WHERE chapter_id = {chapterId} FOR UPDATE",
                () => t.WithAsync<IChapterWriteService>(s => FluentActions.Awaiting(() => s.UpdateChapterContentAsync(
                    new() { ChapterContentId = contentId, Title = "Edited", ChapterText = "<p>two</p>" })).Should().ThrowAsync<KeyNotFoundException>()),
                then: $"""
                    SELECT 1 FROM chapter_contents WHERE chapter_content_id = {contentId} FOR UPDATE NOWAIT;
                    UPDATE chapters SET primary_content_id = NULL WHERE chapter_id = {chapterId};
                    DELETE FROM chapters WHERE chapter_id = {chapterId};
                    """);
        },
        ["the story · the word count after UpdateChapterContent"] = async t =>
        {
            int chapterId = await t.WithAsync<IChapterWriteService, int>(s => s.CreateChapterAsync(new() { StoryId = t._ownStoryId, ChapterText = "<p>one</p>" }));
            await t.WithAsync<IChapterWriteService>(s => s.SetPublishedAsync(chapterId, true));
            int contentId = await t.CountAsync($"SELECT primary_content_id::int AS \"Value\" FROM chapters WHERE chapter_id = {chapterId}");
            await t.InterleaveAsync<ServerChapterWriteService>("UPDATE stories", t.DeleteOwnStory,
                s => s.UpdateChapterContentAsync(new() { ChapterContentId = contentId, ChapterText = "<p>one two</p>" }));
            (await t.CountAsync($"SELECT words_written::int AS \"Value\" FROM user_stats WHERE user_id = {t._actorId}")).Should().Be(1, "a deleted story's edit adds no words");
        },
        ["a chapter's mark · SetAllChaptersRead, unread"] = async t =>
        {
            int[] listed = [t._chapterId, await t.SeedChapterAsync(t._storyId, chapterNumber: 2)];
            await t.WithAsync<IChapterReadMarkWriteService>(s => s.SetAllChaptersReadAsync(t._storyId, listed, isRead: true));
            await t.InterleaveAsync<ServerChapterReadMarkWriteService>("SELECT 1 FROM user_chapter_interactions", t.DeleteChapter,
                s => s.SetAllChaptersReadAsync(t._storyId, listed, isRead: false));
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM user_chapter_interactions WHERE is_read")).Should().Be(0);
        },

        ["the post · UpdateBlogPost"] = async t =>
        {
            int postId = await t.SeedProfileBlogPostAsync(t._actorId);
            await t.RefusesAsync<ServerBlogPostWriteService, KeyNotFoundException>("UPDATE base_blog_posts",
                $"DELETE FROM base_blog_posts WHERE blog_post_id = {postId};",
                s => s.UpdateBlogPostAsync(new() { BlogPostId = postId, Title = "Edited", Content = "<p>text</p>" }), $"Blog post {postId} not found.");
        },
        ["the announcement · UpdateSiteBlogPost"] = async t =>
        {
            int postId = await t.SeedSiteBlogPostAsync(t._actorId);
            await t.ExecuteAsync("UPDATE site_blog_posts SET is_published = false;");
            await t.RefusesAsync<ServerBlogPostWriteService, KeyNotFoundException>("UPDATE base_blog_posts",
                $"DELETE FROM base_blog_posts WHERE blog_post_id = {postId};",
                s => s.UpdateSiteBlogPostAsync(new() { BlogPostId = postId, Title = "News", Content = "<p>text</p>", IsPublished = true, NotifyAllUsers = true }),
                $"Site announcement {postId} not found.");
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM notifications WHERE related_entity_id = {postId}")).Should().Be(0);
        },

        ["a reader's attribution · RemoveRecommendation"] = async t =>
        {
            int recommendationId = await t.SeedRecommendationAsync(t._targetId, t._ownStoryId);
            await t.SeedAttributionAsync(t._targetId, t._ownStoryId, recommendationId);
            await t.InterleaveAsync<ServerRecommendationWriteService>("DELETE FROM user_story_recommendation_sources",
                "DELETE FROM user_story_recommendation_sources;", s => s.RemoveAsync(recommendationId, SeededRecommendation));
            (await t.CountAsync($"SELECT status_id::int AS \"Value\" FROM recommendations WHERE recommendation_id = {recommendationId}"))
                .Should().Be((int)RecommendationStatusEnum.Rejected);
        },

        ["the story's place in a folder · RemoveStory"] = async t =>
        {
            await t.WithAsync<IGroupWriteService>(s => s.AssignStoryToFolderAsync(t._groupStoryId, t._folderId));
            await t.InterleaveAsync<ServerGroupWriteService>("DELETE FROM group_", t.DeleteFolder, s => s.RemoveStoryAsync(t._groupStoryId));
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM group_stories")).Should().Be(0);
        },
        ["the story's place in a folder · UnassignStoryFromFolder"] = async t =>
        {
            await t.WithAsync<IGroupWriteService>(s => s.AssignStoryToFolderAsync(t._groupStoryId, t._folderId));
            await t.InterleaveAsync<ServerGroupWriteService>("DELETE FROM group_folder_group_story", "DELETE FROM group_folder_group_story;",
                s => s.UnassignStoryFromFolderAsync(t._groupStoryId, t._folderId));
        },
        ["the story's place in the old folder · AssignStoryToFolder"] = async t =>
        {
            int secondId = await t.WithAsync<IGroupWriteService, int>(s => s.CreateFolderAsync(new() { GroupId = t._groupId, Name = "Second" }));
            await t.WithAsync<IGroupWriteService>(s => s.AssignStoryToFolderAsync(t._groupStoryId, t._folderId));
            await t.InterleaveAsync<ServerGroupWriteService>("DELETE FROM group_folder_group_story", "DELETE FROM group_folder_group_story;",
                s => s.AssignStoryToFolderAsync(t._groupStoryId, secondId, fromFolderId: t._folderId));
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM group_folder_group_story")).Should().Be(1, "it is filed in the new one");
        },
        ["the folder · SwapFolders"] = async t =>
        {
            int secondId = await t.WithAsync<IGroupWriteService, int>(s => s.CreateFolderAsync(new() { GroupId = t._groupId, Name = "Second" }));
            await t.RefusesAsync<ServerGroupWriteService, GroupValidationException>("UPDATE group_folders", $"DELETE FROM group_folders WHERE group_folder_id = {secondId};",
                s => s.SwapFoldersAsync(t._folderId, secondId), "The folders were changed after this list loaded*");
        },

        ["the recommendation · ResolveWithRemoval"] = async t => // a hard delete: Hide content locks its row before reading it
        {
            long reportId = await t.SeedReportAsync(ReportedEntityType.Recommendation, t._recommendationId, t._actorId, t._targetId);
            await t.InterleaveAsync<ServerModerationWriteService>("UPDATE recommendations", t.DeleteRecommendation,
                s => s.ResolveWithRemovalAsync(reportId, "stolen", hardDelete: true));
            (await t.CountAsync($"SELECT report_status_id::int AS \"Value\" FROM reports WHERE report_id = {reportId}"))
                .Should().Be((int)ReportStatusEnum.ResolvedActionTaken, "the recommendation its writer deleted is as gone as a removed one");
        },
        ["the reveal · RemoveReveal"] = async t =>
        {
            await t.SeedAsync(new UserContentReveal
            {
                UserId = t._actorId, EntityType = RevealedEntityType.Story, EntityId = t._storyId, DateRevealed = DateTime.UtcNow,
            });
            await t.InterleaveAsync<ServerContentRevealService>("DELETE FROM user_content_reveals", "DELETE FROM user_content_reveals;",
                s => s.RemoveAsync(RevealedEntityType.Story, t._storyId));
        },

        ["a follow of the account · DeleteUser"] = async t =>
        {
            await t.WithAsync<IFollowingWriteService>(s => s.FollowAsync(t._targetId));
            await t.InterleaveAsync<UserDeletionService>("DELETE FROM followed_users", "DELETE FROM followed_users;",
                async s => (await s.DeleteUserAsync(t._targetId)).Should().BeTrue());
            (await t.CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM \"AspNetUsers\" WHERE id = {t._targetId}")).Should().Be(0);
        },
        ["the account · UpdateProfile"] = async t =>
        {
            int userId = await t.SeedUserAsync();
            t.SetActiveUser(userId);
            await t.WaitsAndRefusesAsync<IUserSettingsService, KeyNotFoundException>(
                $"DELETE FROM \"AspNetUsers\" WHERE id = {userId};", s => s.UpdateProfileAsync(new("Hello", null)), $"User {userId} not found.");
        },
        ["the account · UpdateProfile, its bio"] = async t =>
        {
            int userId = await t.SeedUserAsync();
            t.SetActiveUser(userId);
            await t.WaitsAndRefusesAsync<IUserSettingsService, KeyNotFoundException>(
                $"DELETE FROM \"AspNetUsers\" WHERE id = {userId};", s => s.UpdateProfileAsync(new(null, "<p>Hello</p>")), $"User {userId} not found.");
        },
        ["the account · UploadProfilePicture"] = async t =>
        {
            int userId = await t.SeedUserAsync();
            t.SetActiveUser(userId);
            await t.RefusesAsync<ServerUserSettingsService, KeyNotFoundException>("UPDATE \"AspNetUsers\"",
                $"DELETE FROM \"AspNetUsers\" WHERE id = {userId};",
                s => s.UploadProfilePictureAsync(new MemoryStream(TestImages.Png(4, 4)), "image/png"), $"User {userId} not found.");
        },
        ["the reader's place in a conversation · MarkConversationRead"] = async t =>
        {
            int conversationId = await t.WithAsync<IMessagingWriteService, int>(s => s.StartConversationAsync(new(t._targetId, "Hi", "<p>hi</p>")));
            await t.InterleaveAsync<ServerMessagingWriteService>("UPDATE conversation_participants", $"DELETE FROM conversation_participants WHERE user_id = {t._actorId};",
                s => s.MarkConversationReadAsync(conversationId, long.MaxValue));
        },
        ["a login of the account · RemoveLogin"] = async t =>
        {
            await t.SeedAsync(new IdentityUserLogin<int> { LoginProvider = "Google", ProviderKey = "key", UserId = t._actorId });
            await t.InterleaveAsync<CanalaveUserStore>("DELETE FROM \"AspNetUserLogins\"", "DELETE FROM \"AspNetUserLogins\";", async s =>
            {
                User user = (await s.FindByIdAsync(t._actorId.ToString()))!;
                await s.RemoveLoginAsync(user, "Google", "key");
                (await s.UpdateAsync(user)).Errors.Should().ContainSingle(e => e.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure));
            });
        },
    };

    /// <summary>Lookup rows, and rows nothing on the site deletes.</summary>
    private static readonly string[] PermanentParents =
    [
        "AspNetRoles", "acknowledgment_roles", "badges", "external_platforms", "groups", "notification_categories", "notification_types",
        "recommendation_statuses", "report_reasons", "report_statuses", "search_modes", "spotlight_slots", "story_lineage_types",
        "story_statuses", "tag_types", "themes", "user_story_interaction_filter_types",
    ];

    private static readonly string[] NotDriven =
    [
        // The caller's own account, which only the caller deletes.
        "AspNetUserClaims.user_id", "AspNetUserLogins.user_id", "AspNetUserPasskeys.user_id", "AspNetUserRoles.user_id",
        "AspNetUserTokens.user_id", "base_blog_posts.author_id", "base_comments.user_id", "base_polls.owner_id",
        "blog_post_likes.user_id", "chapter_contents.author_id", "comment_likes.user_id", "community_spotlights.sponsoring_user_id",
        "custom_lists.user_id", "fanon_links.linked_by_user_id", "followed_users.user_id", "group_members.user_id",
        "group_stories.added_by_user_id", "groups.creator_id", "poll_votes.user_id", "private_messages.sender_user_id",
        "recommendation_likes.user_id", "recommendation_successes.user_id", "recommendations.recommender_id",
        "reports.moderator_user_id", "reports.reporter_user_id", "saved_tag_selections.user_id", "series.author_id",
        "spotlight_slots.granted_by_user_id", "stories.author_id", "user_content_reveals.user_id",
        "user_external_identities.reviewed_by_moderator_user_id", "user_external_identities.user_id",
        "user_profiles.user_id",
        "user_story_interaction_filter_settings.user_id", "user_story_interactions.user_id", "vouches.vouching_user_id",

        // Best effort: the caller logs the failure and answers as if it had landed.
        "create_answers.user_id", "user_badges.user_id",

        // Inserted with its parent, or under a lock on it.
        "blog_post_comments.comment_id", "chapter_comments.comment_id", "group_comments.comment_id", "user_profile_comments.comment_id",
        "group_blog_posts.blog_post_id", "profile_blog_posts.blog_post_id", "site_blog_posts.blog_post_id",
        "blog_post_polls.poll_id", "site_polls.poll_id", "chapter_contents.chapter_id", "recommendation_details.recommendation_id",
        "story_details.story_id", "story_listings.story_id", "saved_tag_selection_entries.saved_tag_selection_id",
        "story_character_pairing_members.story_character_id",
        "story_character_pairing_members.story_character_pairing_id", "story_character_pairings.story_id",
        "story_external_links.story_id",

        // A version goes only with its chapter.
        "chapters.primary_content_id",

        // The insert takes the caller's attribution, which goes with the recommendation.
        "recommendation_successes.recommendation_id",

        // A conversation goes with its last participant's account.
        "conversation_participants.conversation_id", "private_messages.conversation_id",

        // Retried or refused in tests of their own: CounterSymmetryTests, PollVoteIntegrityTests.
        "user_story_interaction_dates.user_id+story_id", "user_story_recommendation_sources.user_id+story_id",
        "poll_votes.poll_id+allow_multiple", "poll_votes.poll_id+poll_option_id",

        // No write stores one yet.
        "beta_readers.beta_reader_user_id", "beta_readers.story_id", "co_authors.co_author_user_id", "co_authors.story_id",
    ];

    public static TheoryData<string> WriteNames => new(Writes.Keys);

    public static TheoryData<string> RowWriteNames => new(RowWrites.Keys);

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _actorId = await SeedUserAsync();
        _targetId = await SeedUserAsync();
        SetActiveUser(FakeActiveUserContext.Moderator(_actorId));

        _storyId = await SeedStoryAsync(_targetId);
        _chapterId = await SeedChapterAsync(_storyId);
        _recommendationId = await SeedRecommendationAsync(_targetId, _storyId);
        _postId = await SeedProfileBlogPostAsync(_targetId);
        _ownStoryId = await SeedStoryAsync(_actorId);
        _ownPostId = await SeedProfileBlogPostAsync(_actorId);

        using IServiceScope scope = Factory.Services.CreateScope();
        IServiceProvider services = scope.ServiceProvider;
        _commentId = await services.GetRequiredService<ICommentWriteService>()
            .PostBlogPostCommentAsync(new() { BlogPostId = _ownPostId, CommentText = "<p>root</p>" });
        IGroupWriteService groups = services.GetRequiredService<IGroupWriteService>();
        _groupId = await groups.CreateGroupAsync(new() { GroupName = "Group" });
        _folderId = await groups.CreateFolderAsync(new() { GroupId = _groupId, Name = "Folder" });
        await groups.AddStoryAsync(new() { GroupId = _groupId, StoryId = _ownStoryId });
        _groupStoryId = await CountAsync($"SELECT group_story_id AS \"Value\" FROM group_stories");
        _listId = await services.GetRequiredService<ICustomListWriteService>().CreateListAsync("List", isPublic: false);
        _seriesId = await services.GetRequiredService<ISeriesWriteService>().CreateSeriesAsync(new() { Name = "Series" });
    }

    [Theory]
    [MemberData(nameof(WriteNames))]
    public Task ParentDeletedBeforeTheInsert_AnswersAsAfterTheDelete(string name) => Writes[name](this);

    [Theory]
    [MemberData(nameof(RowWriteNames))]
    public Task RowDeletedBeforeItsSave_AnswersAsAfterTheDelete(string name) => RowWrites[name](this);

    [Fact]
    public void EveryForeignKeyToADeletableRow_IsInOneTable()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IEnumerable<string> keys = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Model.GetRelationalModel().Tables
            .SelectMany(t => t.ForeignKeyConstraints)
            .Where(fk => !PermanentParents.Contains(fk.PrincipalTable.Name))
            .Select(fk => $"{fk.Table.Name}.{string.Join('+', fk.Columns.Select(c => c.Name))}");

        Writes.Keys.Select(name => name.Split(" · ")[0]).Distinct().Concat(NotDriven).Should().BeEquivalentTo(keys);
    }

    /// <summary>The like has landed; the count read back finds no post.</summary>
    [Fact]
    public async Task BlogPostLike_PostDeletedBeforeTheCountIsRead_StillAnswers() =>
        await InterleaveAsync<ServerBlogPostWriteService>("UPDATE base_blog_posts", DeletePost,
            async s => (await s.SetLikeAsync(_postId, true)).Should().Be(new LikeResultDto(0, true)));

    private async Task RefusesAsync<TService, TException>(string marker, string deleteSql, Func<TService, Task> write, string message)
        where TService : notnull where TException : Exception =>
        await InterleaveAsync<TService>(marker, deleteSql, async s =>
            (await FluentActions.Awaiting(() => write(s)).Should().ThrowAsync<TException>("the refused insert is answered like a missing parent"))
                .WithMessage(message));

    /// <summary>A write that leaves a missing parent's row out, run while <paramref name="deleteSql"/> takes that parent.</summary>
    private async Task LeavesOutAsync<TService>(string deleteSql, Func<TService, Task> write) where TService : notnull
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        await WhileUncommittedAsync(deleteSql, () => write(scope.ServiceProvider.GetRequiredService<TService>()));
    }

    /// <summary>A write that locks its parent before it looks for it, run while <paramref name="deleteSql"/> takes that parent.</summary>
    private Task WaitsAndRefusesAsync<TService, TException>(string deleteSql, Func<TService, Task> write, string message)
        where TService : notnull where TException : Exception =>
        LeavesOutAsync<TService>(deleteSql, async s =>
            (await FluentActions.Awaiting(() => write(s)).Should().ThrowAsync<TException>()).WithMessage(message));

    private async Task SeedAsync(params object[] rows)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.AddRange(rows);
        await db.SaveChangesAsync();
    }

    private async Task<T> WithAsync<TService, T>(Func<TService, Task<T>> call) where TService : notnull
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await call(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private Task WithAsync<TService>(Func<TService, Task> call) where TService : notnull =>
        WithAsync<TService, bool>(async s =>
        {
            await call(s);
            return true;
        });

    /// <summary>A poll of the actor's on a new post, with the edit that changes nothing of it.</summary>
    private async Task<(int PollId, PollEditDto Poll)> SeedPollAsync()
    {
        PollEditDto poll = new()
        {
            PollName = "Starter?", ResultsVisibility = PollResultsVisibility.Always, AnonymityMode = PollAnonymityMode.Anonymous,
            Options = [new(null, "Turtwig"), new(null, "Piplup"), new(null, "Oshawott")],
        };
        int postId = await SeedProfileBlogPostAsync(_actorId);
        int pollId = await WithAsync<IPollWriteService, int>(s => s.CreateBlogPostPollAsync(postId, poll));
        using IServiceScope scope = Factory.Services.CreateScope();
        poll.Options = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().PollOptions
            .OrderBy(o => o.SortOrder).Select(o => new PollOptionEditDto(o.PollOptionId, o.Text)).ToListAsync();
        return (pollId, poll);
    }

    private async Task<(int, int)> SeedTagsAsync()
    {
        Tag tag = new() { TagName = "Species", TagTypeId = TagTypeEnum.Character }, other = new() { TagName = "Riley", TagTypeId = TagTypeEnum.Character };
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.AddRange(tag, other);
        await db.SaveChangesAsync();
        return (tag.TagId, other.TagId);
    }

    /// <summary>Gives a story's save all it needs, two new tags among it.</summary>
    private async Task<T> FilledAsync<T>(T story) where T : IEditableStoryProperties
    {
        Tag setting = new() { TagName = "Orre", TagTypeId = TagTypeEnum.Setting }, genre = new() { TagName = "Drama", TagTypeId = TagTypeEnum.Genre };
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.AddRange(setting, genre);
        await db.SaveChangesAsync();
        (story.Title, story.ShortDescription, story.LongDescription) = ("Title", "short", "<p>long</p>");
        story.StoryTags = [.. new[] { setting, genre }.Select(t => new StoryTagDTO { TagId = t.TagId, TagTypeEnum = t.TagTypeId })];
        return story;
    }

    private Task RefusesAStoryAsync(int tagId, Func<IStoryWriteService, Task> save) =>
        LeavesOutAsync<IStoryWriteService>($"DELETE FROM tags WHERE tag_id = {tagId}", async s =>
            (await FluentActions.Awaiting(() => save(s)).Should().ThrowAsync<StoryValidationException>())
                .Which.Errors.Should().Equal($"Tag(s) {tagId} don't exist."));

    private async Task RefusesABookingAsync(int? recommendationId, string deleteSql, string message)
    {
        int slotId;
        using (IServiceScope scope = Factory.Services.CreateScope())
            slotId = await scope.ServiceProvider.GetRequiredService<ISpotlightSlotAllocator>()
                .GrantSlotAsync(_actorId, SpotlightSlotSource.ModAward);
        int duration = SiteSettingKeys.SpotlightBlockDurationDaysDefault;
        DateTime nextBlock = SpotlightBlocks.FloorToBlockStart(DateTime.UtcNow, duration).AddDays(duration);

        await RefusesAsync<ServerSpotlightWriteService, SpotlightValidationException>("INSERT INTO community_spotlights", deleteSql,
            s => s.RedeemSlotAsync(new(slotId, _storyId, recommendationId, nextBlock)), message);
    }

    /// <summary>Runs the write with <paramref name="deleteSql"/> committed on another connection just before the
    /// first command that contains <paramref name="marker"/>.</summary>
    private async Task InterleaveAsync<TService>(string marker, string deleteSql, Func<TService, Task> write) where TService : notnull
    {
        InterleavingCommandInterceptor interceptor = new(ConnectionString, marker, interleavedSql: deleteSql, interceptReaders: true);
        using IServiceScope scope = Factory.Services.CreateScope();
        (TService svc, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<TService>(scope, ConnectionString, interceptor);
        await using (writeDb)
            await write(svc);
        interceptor.Fired.Should().BeTrue();
    }
}
