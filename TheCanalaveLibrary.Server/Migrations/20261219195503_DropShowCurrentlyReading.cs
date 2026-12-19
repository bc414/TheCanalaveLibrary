using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TheCanalaveLibrary.Server.Migrations
{
    /// <inheritdoc />
    public partial class DropShowCurrentlyReading : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The setting governed nothing; strip its key so no stored row keeps it.
            migrationBuilder.Sql("""UPDATE "AspNetUsers" SET privacy_settings = privacy_settings - 'ShowCurrentlyReading';""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""UPDATE "AspNetUsers" SET privacy_settings = privacy_settings || '{"ShowCurrentlyReading": true}'::jsonb;""");
        }
    }
}
