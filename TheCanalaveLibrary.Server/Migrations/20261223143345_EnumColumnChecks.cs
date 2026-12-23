using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TheCanalaveLibrary.Server.Migrations
{
    /// <inheritdoc />
    public partial class EnumColumnChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "ck_user_content_reveals_entity_type",
                table: "user_content_reveals",
                sql: "entity_type IN (0, 1, 2)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_story_details_post_approval_status",
                table: "story_details",
                sql: "post_approval_status IN (0, 1, 2, 3, 4, 5, 6, 7, 8)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stories_rating",
                table: "stories",
                sql: "rating IN (0, 1, 2)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_spotlight_slots_max_story_rating",
                table: "spotlight_slots",
                sql: "max_story_rating IN (0, 1, 2)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_spotlight_slots_source",
                table: "spotlight_slots",
                sql: "source IN (0, 1)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_reports_reported_entity_type",
                table: "reports",
                sql: "reported_entity_type IN (0, 1, 2, 3, 4, 5, 6)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_profile_blog_posts_rating",
                table: "profile_blog_posts",
                sql: "rating IN (0, 1, 2)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_groups_audience_rating",
                table: "groups",
                sql: "audience_rating IN (0, 1, 2)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_groups_max_content_rating",
                table: "groups",
                sql: "max_content_rating IN (0, 1, 2)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_group_folders_max_rating",
                table: "group_folders",
                sql: "max_rating IN (0, 1, 2)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_group_blog_posts_rating",
                table: "group_blog_posts",
                sql: "rating IN (0, 1, 2)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_chapter_contents_rating",
                table: "chapter_contents",
                sql: "rating IN (0, 1, 2)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_base_polls_anonymity_mode",
                table: "base_polls",
                sql: "anonymity_mode IN (0, 1, 2)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_base_polls_results_visibility",
                table: "base_polls",
                sql: "results_visibility IN (0, 1, 2)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_user_content_reveals_entity_type",
                table: "user_content_reveals");

            migrationBuilder.DropCheckConstraint(
                name: "ck_story_details_post_approval_status",
                table: "story_details");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stories_rating",
                table: "stories");

            migrationBuilder.DropCheckConstraint(
                name: "ck_spotlight_slots_max_story_rating",
                table: "spotlight_slots");

            migrationBuilder.DropCheckConstraint(
                name: "ck_spotlight_slots_source",
                table: "spotlight_slots");

            migrationBuilder.DropCheckConstraint(
                name: "ck_reports_reported_entity_type",
                table: "reports");

            migrationBuilder.DropCheckConstraint(
                name: "ck_profile_blog_posts_rating",
                table: "profile_blog_posts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_groups_audience_rating",
                table: "groups");

            migrationBuilder.DropCheckConstraint(
                name: "ck_groups_max_content_rating",
                table: "groups");

            migrationBuilder.DropCheckConstraint(
                name: "ck_group_folders_max_rating",
                table: "group_folders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_group_blog_posts_rating",
                table: "group_blog_posts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_chapter_contents_rating",
                table: "chapter_contents");

            migrationBuilder.DropCheckConstraint(
                name: "ck_base_polls_anonymity_mode",
                table: "base_polls");

            migrationBuilder.DropCheckConstraint(
                name: "ck_base_polls_results_visibility",
                table: "base_polls");
        }
    }
}
