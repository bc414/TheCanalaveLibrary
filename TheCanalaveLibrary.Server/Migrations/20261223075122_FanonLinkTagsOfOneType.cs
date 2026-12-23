using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TheCanalaveLibrary.Server.Migrations
{
    /// <inheritdoc />
    public partial class FanonLinkTagsOfOneType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_fanon_links_tags_base_tag_id",
                table: "fanon_links");

            migrationBuilder.DropForeignKey(
                name: "fk_fanon_links_tags_target_tag_id",
                table: "fanon_links");

            migrationBuilder.DropIndex(
                name: "ix_fanon_links_base_tag_id",
                table: "fanon_links");

            migrationBuilder.DropIndex(
                name: "ix_fanon_links_target_tag_id",
                table: "fanon_links");

            migrationBuilder.AddColumn<short>(
                name: "tag_type_id",
                table: "fanon_links",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            // The default is Character, and the keys below refuse it for a link between tags of another type.
            migrationBuilder.Sql(
                "UPDATE fanon_links SET tag_type_id = tags.tag_type_id FROM tags WHERE tags.tag_id = fanon_links.base_tag_id;");

            migrationBuilder.AddUniqueConstraint(
                name: "ak_tags_tag_id_tag_type_id",
                table: "tags",
                columns: new[] { "tag_id", "tag_type_id" });

            migrationBuilder.CreateIndex(
                name: "ix_fanon_links_base_tag_id_tag_type_id",
                table: "fanon_links",
                columns: new[] { "base_tag_id", "tag_type_id" });

            migrationBuilder.CreateIndex(
                name: "ix_fanon_links_target_tag_id_tag_type_id",
                table: "fanon_links",
                columns: new[] { "target_tag_id", "tag_type_id" });

            migrationBuilder.AddForeignKey(
                name: "fk_fanon_links_tags_base_tag_id_tag_type_id",
                table: "fanon_links",
                columns: new[] { "base_tag_id", "tag_type_id" },
                principalTable: "tags",
                principalColumns: new[] { "tag_id", "tag_type_id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_fanon_links_tags_target_tag_id_tag_type_id",
                table: "fanon_links",
                columns: new[] { "target_tag_id", "tag_type_id" },
                principalTable: "tags",
                principalColumns: new[] { "tag_id", "tag_type_id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_fanon_links_tags_base_tag_id_tag_type_id",
                table: "fanon_links");

            migrationBuilder.DropForeignKey(
                name: "fk_fanon_links_tags_target_tag_id_tag_type_id",
                table: "fanon_links");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_tags_tag_id_tag_type_id",
                table: "tags");

            migrationBuilder.DropIndex(
                name: "ix_fanon_links_base_tag_id_tag_type_id",
                table: "fanon_links");

            migrationBuilder.DropIndex(
                name: "ix_fanon_links_target_tag_id_tag_type_id",
                table: "fanon_links");

            migrationBuilder.DropColumn(
                name: "tag_type_id",
                table: "fanon_links");

            migrationBuilder.CreateIndex(
                name: "ix_fanon_links_base_tag_id",
                table: "fanon_links",
                column: "base_tag_id");

            migrationBuilder.CreateIndex(
                name: "ix_fanon_links_target_tag_id",
                table: "fanon_links",
                column: "target_tag_id");

            migrationBuilder.AddForeignKey(
                name: "fk_fanon_links_tags_base_tag_id",
                table: "fanon_links",
                column: "base_tag_id",
                principalTable: "tags",
                principalColumn: "tag_id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_fanon_links_tags_target_tag_id",
                table: "fanon_links",
                column: "target_tag_id",
                principalTable: "tags",
                principalColumn: "tag_id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
