using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TheCanalaveLibrary.Server.Migrations
{
    /// <inheritdoc />
    public partial class SiteSettingsWithinTheirRanges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "ck_site_settings_value",
                table: "site_settings",
                sql: "CASE setting_key WHEN 'Spotlight.BlockDurationDays' THEN value::int BETWEEN 1 AND 365 WHEN 'Spotlight.PositionCount' THEN value::int BETWEEN 1 AND 50 WHEN 'Spotlight.CooldownDays' THEN value::int BETWEEN 0 AND 3650 WHEN 'Spotlight.BookingHorizonDays' THEN value::int BETWEEN 1 AND 365 WHEN 'Spotlight.MonthlyGrantCap' THEN value::int BETWEEN 0 AND 1000 WHEN 'Fanon.MinAuthorReach' THEN value::int BETWEEN 1 AND 1000 END");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_site_settings_value",
                table: "site_settings");
        }
    }
}
