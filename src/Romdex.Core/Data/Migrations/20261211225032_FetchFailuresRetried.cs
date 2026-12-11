using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Romdex.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class FetchFailuresRetried : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LookingSince",
                table: "Requests",
                type: "TEXT",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<bool>(
                name: "FetchFailed",
                table: "Downloads",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            // Requests have been looking since they were made; failed fetches are those that failed with nothing staged,
            // as a fetch that's identified records what it staged.
            migrationBuilder.Sql("UPDATE \"Requests\" SET \"LookingSince\" = \"CreatedAt\";");
            migrationBuilder.Sql("UPDATE \"Downloads\" SET \"FetchFailed\" = 1 WHERE \"State\" = 'Failed' AND \"FilesJson\" IS NULL AND \"PluginInstanceId\" IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LookingSince",
                table: "Requests");

            migrationBuilder.DropColumn(
                name: "FetchFailed",
                table: "Downloads");
        }
    }
}
