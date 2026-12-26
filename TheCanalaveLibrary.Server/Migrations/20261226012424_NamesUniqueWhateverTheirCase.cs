using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TheCanalaveLibrary.Server.Migrations
{
    /// <inheritdoc />
    public partial class NamesUniqueWhateverTheirCase : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_tags_tag_name_tag_type_id",
                table: "tags");

            migrationBuilder.DropIndex(
                name: "ix_series_author_id_name",
                table: "series");

            migrationBuilder.DropIndex(
                name: "ix_saved_tag_selections_user_id_nickname",
                table: "saved_tag_selections");

            migrationBuilder.DropIndex(
                name: "ix_custom_lists_user_id_list_name",
                table: "custom_lists");

            migrationBuilder.AddColumn<string>(
                name: "tag_name_lower",
                table: "tags",
                type: "text",
                nullable: true,
                computedColumnSql: "lower(tag_name)",
                stored: true);

            migrationBuilder.AddColumn<string>(
                name: "name_lower",
                table: "series",
                type: "text",
                nullable: true,
                computedColumnSql: "lower(name)",
                stored: true);

            migrationBuilder.AddColumn<string>(
                name: "nickname_lower",
                table: "saved_tag_selections",
                type: "text",
                nullable: true,
                computedColumnSql: "lower(nickname)",
                stored: true);

            migrationBuilder.AddColumn<string>(
                name: "list_name_lower",
                table: "custom_lists",
                type: "text",
                nullable: true,
                computedColumnSql: "lower(list_name)",
                stored: true);

            migrationBuilder.CreateIndex(
                name: "ix_tags_tag_name_lower_tag_type_id",
                table: "tags",
                columns: new[] { "tag_name_lower", "tag_type_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_series_author_id_name_lower",
                table: "series",
                columns: new[] { "author_id", "name_lower" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_saved_tag_selections_user_id_nickname_lower",
                table: "saved_tag_selections",
                columns: new[] { "user_id", "nickname_lower" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_custom_lists_user_id_list_name_lower",
                table: "custom_lists",
                columns: new[] { "user_id", "list_name_lower" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_tags_tag_name_lower_tag_type_id",
                table: "tags");

            migrationBuilder.DropIndex(
                name: "ix_series_author_id_name_lower",
                table: "series");

            migrationBuilder.DropIndex(
                name: "ix_saved_tag_selections_user_id_nickname_lower",
                table: "saved_tag_selections");

            migrationBuilder.DropIndex(
                name: "ix_custom_lists_user_id_list_name_lower",
                table: "custom_lists");

            migrationBuilder.DropColumn(
                name: "tag_name_lower",
                table: "tags");

            migrationBuilder.DropColumn(
                name: "name_lower",
                table: "series");

            migrationBuilder.DropColumn(
                name: "nickname_lower",
                table: "saved_tag_selections");

            migrationBuilder.DropColumn(
                name: "list_name_lower",
                table: "custom_lists");

            migrationBuilder.CreateIndex(
                name: "ix_tags_tag_name_tag_type_id",
                table: "tags",
                columns: new[] { "tag_name", "tag_type_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_series_author_id_name",
                table: "series",
                columns: new[] { "author_id", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_saved_tag_selections_user_id_nickname",
                table: "saved_tag_selections",
                columns: new[] { "user_id", "nickname" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_custom_lists_user_id_list_name",
                table: "custom_lists",
                columns: new[] { "user_id", "list_name" },
                unique: true);
        }
    }
}
