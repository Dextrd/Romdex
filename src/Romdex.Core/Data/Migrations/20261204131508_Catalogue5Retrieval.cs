using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Romdex.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class Catalogue5Retrieval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_GameAbout_Titles_TitleId",
                table: "GameAbout");

            migrationBuilder.AlterColumn<Guid>(
                name: "TitleId",
                table: "Requests",
                type: "TEXT",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "TEXT");

            migrationBuilder.AddColumn<Guid>(
                name: "EditionId",
                table: "Requests",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "EditionId",
                table: "Downloads",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FiledPaths",
                table: "Downloads",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Requests_EditionId",
                table: "Requests",
                column: "EditionId");

            migrationBuilder.CreateIndex(
                name: "IX_Downloads_EditionId",
                table: "Downloads",
                column: "EditionId");

            migrationBuilder.AddForeignKey(
                name: "FK_Downloads_Editions_EditionId",
                table: "Downloads",
                column: "EditionId",
                principalTable: "Editions",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_Requests_Editions_EditionId",
                table: "Requests",
                column: "EditionId",
                principalTable: "Editions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Downloads_Editions_EditionId",
                table: "Downloads");

            migrationBuilder.DropForeignKey(
                name: "FK_Requests_Editions_EditionId",
                table: "Requests");

            migrationBuilder.DropIndex(
                name: "IX_Requests_EditionId",
                table: "Requests");

            migrationBuilder.DropIndex(
                name: "IX_Downloads_EditionId",
                table: "Downloads");

            migrationBuilder.DropColumn(
                name: "EditionId",
                table: "Requests");

            migrationBuilder.DropColumn(
                name: "EditionId",
                table: "Downloads");

            migrationBuilder.DropColumn(
                name: "FiledPaths",
                table: "Downloads");

            migrationBuilder.AlterColumn<Guid>(
                name: "TitleId",
                table: "Requests",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "TEXT",
                oldNullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_GameAbout_Titles_TitleId",
                table: "GameAbout",
                column: "TitleId",
                principalTable: "Titles",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
