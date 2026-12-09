using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Romdex.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class WholeGameWishesAndScreenshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ScreenshotsJson",
                table: "Games",
                type: "TEXT",
                nullable: true);

            // A wish is for the whole game: those made for one region are for any now.
            migrationBuilder.Sql("UPDATE WishlistEntries SET Region = NULL WHERE Region IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ScreenshotsJson",
                table: "Games");
        }
    }
}
