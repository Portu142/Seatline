using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Seatline.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddHallPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "Rows",
                table: "Auditoriums",
                newName: "Lines");

            migrationBuilder.RenameColumn(
                name: "SeatsPerRow",
                table: "Auditoriums",
                newName: "Columns");

            migrationBuilder.AddColumn<int>(
                name: "Column",
                table: "Seats",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Line",
                table: "Seats",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "Active",
                table: "Auditoriums",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "Capacity",
                table: "Auditoriums",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Written by hand instead of the scaffolded update per seat: every stored seat keeps its row and only gains
            // a position, with one aisle after half of the hall's seats per row. With an even number of them, as in
            // Hall 1, that is where it is drawn today; with an odd one the middle seat moves across the aisle. The
            // first statement still reads that number from "Columns"; the second one adds the aisle to it.
            migrationBuilder.Sql("""
                UPDATE "Seats" s
                SET "Line" = ascii(s."Row") - ascii('A'),
                    "Column" = s."Number" - CASE WHEN s."Number" * 2 > a."Columns" THEN 0 ELSE 1 END
                FROM "Auditoriums" a
                WHERE a."Id" = s."AuditoriumId";

                UPDATE "Auditoriums" a
                SET "Columns" = a."Columns" + 1,
                    "Capacity" = (SELECT count(*) FROM "Seats" s WHERE s."AuditoriumId" = a."Id");
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Seats_AuditoriumId_Line_Column",
                table: "Seats",
                columns: new[] { "AuditoriumId", "Line", "Column" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Seats_AuditoriumId_Line_Column",
                table: "Seats");

            migrationBuilder.DropColumn(
                name: "Column",
                table: "Seats");

            migrationBuilder.DropColumn(
                name: "Line",
                table: "Seats");

            migrationBuilder.DropColumn(
                name: "Active",
                table: "Auditoriums");

            migrationBuilder.DropColumn(
                name: "Capacity",
                table: "Auditoriums");

            migrationBuilder.RenameColumn(
                name: "Lines",
                table: "Auditoriums",
                newName: "Rows");

            migrationBuilder.RenameColumn(
                name: "Columns",
                table: "Auditoriums",
                newName: "SeatsPerRow");

            // The old shape counts rows and seats, without the aisles.
            migrationBuilder.Sql("""
                UPDATE "Auditoriums" a
                SET "Rows" = (SELECT count(DISTINCT s."Row") FROM "Seats" s WHERE s."AuditoriumId" = a."Id"),
                    "SeatsPerRow" = (SELECT coalesce(max(s."Number"), 0) FROM "Seats" s WHERE s."AuditoriumId" = a."Id");
                """);
        }
    }
}
