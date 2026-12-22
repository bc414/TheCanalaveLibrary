using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TheCanalaveLibrary.Server.Migrations
{
    /// <inheritdoc />
    public partial class UserSettingsWithinTheirDomains : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "ck_users_allow_private_messages",
                table: "AspNetUsers",
                sql: "(privacy_settings->>'AllowPrivateMessages')::int IN (0, 1, 2, 3)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_allow_profile_comments",
                table: "AspNetUsers",
                sql: "(privacy_settings->>'AllowProfileComments')::int IN (0, 1, 2, 3)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_default_search_sort",
                table: "AspNetUsers",
                sql: "(reader_settings->>'DefaultSearchSort')::int IN (0, 1, 2, 3, 4)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_default_story_rating",
                table: "AspNetUsers",
                sql: "(author_settings->>'DefaultStoryRating')::int IN (0, 1, 2)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_font_name",
                table: "AspNetUsers",
                sql: "length(reader_settings->>'FontName') <= 100");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_font_size",
                table: "AspNetUsers",
                sql: "(reader_settings->>'FontSize')::int BETWEEN 12 AND 32");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_line_height",
                table: "AspNetUsers",
                sql: "(reader_settings->>'LineHeight')::real BETWEEN 1 AND 3");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_profile_visibility",
                table: "AspNetUsers",
                sql: "(privacy_settings->>'ProfileVisibility')::int IN (0, 1, 2)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_reading_background",
                table: "AspNetUsers",
                sql: "(reader_settings->>'ReadingBackground')::int IN (0, 1, 2, 3)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_saved_tag_selection_sort",
                table: "AspNetUsers",
                sql: "(reader_settings->>'SavedTagSelectionSort')::int IN (0, 1, 2, 3)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_text_width",
                table: "AspNetUsers",
                sql: "(reader_settings->>'TextWidth')::int BETWEEN 400 AND 1400");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_users_allow_private_messages",
                table: "AspNetUsers");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_allow_profile_comments",
                table: "AspNetUsers");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_default_search_sort",
                table: "AspNetUsers");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_default_story_rating",
                table: "AspNetUsers");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_font_name",
                table: "AspNetUsers");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_font_size",
                table: "AspNetUsers");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_line_height",
                table: "AspNetUsers");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_profile_visibility",
                table: "AspNetUsers");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_reading_background",
                table: "AspNetUsers");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_saved_tag_selection_sort",
                table: "AspNetUsers");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_text_width",
                table: "AspNetUsers");
        }
    }
}
