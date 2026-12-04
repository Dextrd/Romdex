using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Romdex.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class EditionMarksWishes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "TitleId",
                table: "WishlistEntries",
                type: "TEXT",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "TEXT");

            migrationBuilder.AddColumn<Guid>(
                name: "EditionId",
                table: "WishlistEntries",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Region",
                table: "WishlistEntries",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RatePerPlatform",
                table: "Users",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "IgnoredAt",
                table: "Editions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_WishlistEntries_EditionId",
                table: "WishlistEntries",
                column: "EditionId");

            migrationBuilder.CreateIndex(
                name: "IX_WishlistEntries_UserId_EditionId",
                table: "WishlistEntries",
                columns: new[] { "UserId", "EditionId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_WishlistEntries_Editions_EditionId",
                table: "WishlistEntries",
                column: "EditionId",
                principalTable: "Editions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_WishlistEntries_Editions_EditionId",
                table: "WishlistEntries");

            migrationBuilder.DropIndex(
                name: "IX_WishlistEntries_EditionId",
                table: "WishlistEntries");

            migrationBuilder.DropIndex(
                name: "IX_WishlistEntries_UserId_EditionId",
                table: "WishlistEntries");

            migrationBuilder.DropColumn(
                name: "EditionId",
                table: "WishlistEntries");

            migrationBuilder.DropColumn(
                name: "Region",
                table: "WishlistEntries");

            migrationBuilder.DropColumn(
                name: "RatePerPlatform",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "IgnoredAt",
                table: "Editions");

            migrationBuilder.AlterColumn<Guid>(
                name: "TitleId",
                table: "WishlistEntries",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "TEXT",
                oldNullable: true);
        }
    }
}
