using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TheCanalaveLibrary.Server.Migrations
{
    /// <inheritdoc />
    public partial class DropSettingsNothingReads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Nothing read these two settings; no stored row keeps them.
            migrationBuilder.Sql("""UPDATE "AspNetUsers" SET reader_settings = reader_settings - 'CollapseCommentThreads';""");
            migrationBuilder.Sql("DELETE FROM user_story_interaction_filter_settings WHERE search_mode_key = 'AlsoRecommended';");

            migrationBuilder.UpdateData(
                table: "search_modes",
                keyColumn: "search_mode_key",
                keyValue: "AlsoFavorited",
                column: "name",
                value: "Also Favorited and Also Recommended");

            migrationBuilder.UpdateData(
                table: "search_modes",
                keyColumn: "search_mode_key",
                keyValue: "TreeSearch",
                column: "name",
                value: "Tree Search: Explore");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "search_modes",
                keyColumn: "search_mode_key",
                keyValue: "AlsoFavorited",
                column: "name",
                value: "Also Favorited");

            migrationBuilder.UpdateData(
                table: "search_modes",
                keyColumn: "search_mode_key",
                keyValue: "TreeSearch",
                column: "name",
                value: "Tree Search");

            migrationBuilder.Sql("""UPDATE "AspNetUsers" SET reader_settings = reader_settings || '{"CollapseCommentThreads": true}'::jsonb;""");
        }
    }
}
