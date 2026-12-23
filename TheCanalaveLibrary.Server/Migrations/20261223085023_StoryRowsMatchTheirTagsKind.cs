using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TheCanalaveLibrary.Server.Migrations
{
    /// <inheritdoc />
    public partial class StoryRowsMatchTheirTagsKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Not in the EF model, which allows no generated column in a key: re-append it on a regeneration, as
            // canalave-conventions/layer1-data-model.md "Migrations" says.
            migrationBuilder.Sql(
                """
                ALTER TABLE tags
                    ADD COLUMN is_character boolean GENERATED ALWAYS AS (tag_type_id = 0) STORED,
                    ADD CONSTRAINT ak_tags_tag_id_is_character UNIQUE (tag_id, is_character);

                ALTER TABLE story_characters
                    ADD COLUMN is_character boolean GENERATED ALWAYS AS (true) STORED,
                    ADD CONSTRAINT fk_story_characters_tags_character_tag_id_is_character
                        FOREIGN KEY (character_tag_id, is_character) REFERENCES tags (tag_id, is_character) ON DELETE RESTRICT;

                ALTER TABLE story_tags
                    ADD COLUMN is_character boolean GENERATED ALWAYS AS (false) STORED,
                    ADD CONSTRAINT fk_story_tags_tags_tag_id_is_character
                        FOREIGN KEY (tag_id, is_character) REFERENCES tags (tag_id, is_character) ON DELETE RESTRICT;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Each column takes its constraint with it.
            migrationBuilder.Sql(
                """
                ALTER TABLE story_tags DROP COLUMN is_character;
                ALTER TABLE story_characters DROP COLUMN is_character;
                ALTER TABLE tags DROP COLUMN is_character;
                """);
        }
    }
}
