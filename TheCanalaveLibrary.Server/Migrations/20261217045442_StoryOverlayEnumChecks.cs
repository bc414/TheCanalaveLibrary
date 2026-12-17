using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TheCanalaveLibrary.Server.Migrations
{
    /// <inheritdoc />
    public partial class StoryOverlayEnumChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "ck_story_tags_priority",
                table: "story_tags",
                sql: "priority IN (0, 1)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_story_characters_priority",
                table: "story_characters",
                sql: "priority IN (0, 1)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_story_character_pairings_pairing_type",
                table: "story_character_pairings",
                sql: "pairing_type IN (0, 1)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_story_character_pairings_priority",
                table: "story_character_pairings",
                sql: "priority IN (0, 1)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_story_tags_priority",
                table: "story_tags");

            migrationBuilder.DropCheckConstraint(
                name: "ck_story_characters_priority",
                table: "story_characters");

            migrationBuilder.DropCheckConstraint(
                name: "ck_story_character_pairings_pairing_type",
                table: "story_character_pairings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_story_character_pairings_priority",
                table: "story_character_pairings");
        }
    }
}
