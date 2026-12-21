using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TheCanalaveLibrary.Server.Migrations
{
    /// <inheritdoc />
    public partial class BadgeIconsAsSvg : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "badges",
                keyColumn: "badge_key",
                keyValue: "Architect",
                column: "icon_base_url",
                value: "icons/badges/architect.svg");

            migrationBuilder.UpdateData(
                table: "badges",
                keyColumn: "badge_key",
                keyValue: "Artist",
                column: "icon_base_url",
                value: "icons/badges/artist.svg");

            migrationBuilder.UpdateData(
                table: "badges",
                keyColumn: "badge_key",
                keyValue: "BetaReader",
                column: "icon_base_url",
                value: "icons/badges/beta.svg");

            migrationBuilder.UpdateData(
                table: "badges",
                keyColumn: "badge_key",
                keyValue: "Patron",
                column: "icon_base_url",
                value: "icons/badges/patron.svg");

            migrationBuilder.UpdateData(
                table: "badges",
                keyColumn: "badge_key",
                keyValue: "Recommender",
                column: "icon_base_url",
                value: "icons/badges/recommender.svg");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "badges",
                keyColumn: "badge_key",
                keyValue: "Architect",
                column: "icon_base_url",
                value: "icons/badges/architect.png");

            migrationBuilder.UpdateData(
                table: "badges",
                keyColumn: "badge_key",
                keyValue: "Artist",
                column: "icon_base_url",
                value: "icons/badges/artist.png");

            migrationBuilder.UpdateData(
                table: "badges",
                keyColumn: "badge_key",
                keyValue: "BetaReader",
                column: "icon_base_url",
                value: "icons/badges/beta.png");

            migrationBuilder.UpdateData(
                table: "badges",
                keyColumn: "badge_key",
                keyValue: "Patron",
                column: "icon_base_url",
                value: "icons/badges/patron.png");

            migrationBuilder.UpdateData(
                table: "badges",
                keyColumn: "badge_key",
                keyValue: "Recommender",
                column: "icon_base_url",
                value: "icons/badges/recommender.png");
        }
    }
}
