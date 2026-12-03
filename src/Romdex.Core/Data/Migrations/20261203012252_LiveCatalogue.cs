using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Romdex.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class LiveCatalogue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FullSyncAt",
                table: "PlatformSources");

            migrationBuilder.DropColumn(
                name: "SyncedAt",
                table: "PlatformSources");

            migrationBuilder.RenameColumn(
                name: "SyncedAt",
                table: "Games",
                newName: "LookedUpAt");

            migrationBuilder.AddColumn<bool>(
                name: "Local",
                table: "Games",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Local",
                table: "Games");

            migrationBuilder.RenameColumn(
                name: "LookedUpAt",
                table: "Games",
                newName: "SyncedAt");

            migrationBuilder.AddColumn<DateTime>(
                name: "FullSyncAt",
                table: "PlatformSources",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SyncedAt",
                table: "PlatformSources",
                type: "TEXT",
                nullable: true);
        }
    }
}
