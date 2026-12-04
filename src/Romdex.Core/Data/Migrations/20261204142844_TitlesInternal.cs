using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Romdex.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class TitlesInternal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Requests and arrivals asked for by a DAT title go on as asked for by the game it's linked to. A request
            // whose title is linked to none is dropped; its attempts stay, as arrivals no request is for.
            migrationBuilder.Sql("""
                UPDATE Requests SET EditionId = (SELECT l.EditionId FROM DatLinks l WHERE l.TitleId = Requests.TitleId)
                WHERE EditionId IS NULL AND TitleId IS NOT NULL;
                UPDATE Downloads SET RequestId = NULL WHERE RequestId IN (SELECT Id FROM Requests WHERE EditionId IS NULL);
                DELETE FROM Requests WHERE EditionId IS NULL;
                UPDATE Downloads SET EditionId = (SELECT l.EditionId FROM DatLinks l WHERE l.TitleId = Downloads.TitleId)
                WHERE EditionId IS NULL AND TitleId IS NOT NULL;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_Downloads_Titles_TitleId",
                table: "Downloads");

            migrationBuilder.DropForeignKey(
                name: "FK_Requests_Titles_TitleId",
                table: "Requests");

            migrationBuilder.DropIndex(
                name: "IX_Requests_TitleId",
                table: "Requests");

            migrationBuilder.DropIndex(
                name: "IX_Downloads_TitleId",
                table: "Downloads");

            migrationBuilder.DropColumn(
                name: "TitleId",
                table: "Requests");

            migrationBuilder.DropColumn(
                name: "TitleId",
                table: "Downloads");

            migrationBuilder.AlterColumn<Guid>(
                name: "EditionId",
                table: "Requests",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "TEXT",
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "EditionId",
                table: "Requests",
                type: "TEXT",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "TEXT");

            migrationBuilder.AddColumn<Guid>(
                name: "TitleId",
                table: "Requests",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TitleId",
                table: "Downloads",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Requests_TitleId",
                table: "Requests",
                column: "TitleId");

            migrationBuilder.CreateIndex(
                name: "IX_Downloads_TitleId",
                table: "Downloads",
                column: "TitleId");

            migrationBuilder.AddForeignKey(
                name: "FK_Downloads_Titles_TitleId",
                table: "Downloads",
                column: "TitleId",
                principalTable: "Titles",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_Requests_Titles_TitleId",
                table: "Requests",
                column: "TitleId",
                principalTable: "Titles",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
