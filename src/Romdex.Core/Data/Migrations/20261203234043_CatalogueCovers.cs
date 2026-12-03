using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Romdex.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class CatalogueCovers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CoverUrl",
                table: "Games",
                type: "TEXT",
                nullable: true);

            // Games kept before covers came are due a look-up, which brings theirs.
            migrationBuilder.Sql("UPDATE Games SET LookedUpAt = '2000-01-01 00:00:00' WHERE Local = 0;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CoverUrl",
                table: "Games");
        }
    }
}
