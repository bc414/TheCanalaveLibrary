using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TheCanalaveLibrary.Server.Migrations
{
    /// <inheritdoc />
    public partial class ReportsNameTheAction : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<short>(
                name: "moderator_action",
                table: "reports",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "suspended_until_utc",
                table: "reports",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_reports_moderator_action",
                table: "reports",
                sql: "moderator_action IN (0, 1, 2, 3, 4, 5, 6, 7)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_reports_moderator_action",
                table: "reports");

            migrationBuilder.DropColumn(
                name: "moderator_action",
                table: "reports");

            migrationBuilder.DropColumn(
                name: "suspended_until_utc",
                table: "reports");
        }
    }
}
