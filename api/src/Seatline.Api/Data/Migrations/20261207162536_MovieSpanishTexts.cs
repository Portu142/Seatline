using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Seatline.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class MovieSpanishTexts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SynopsisEs",
                table: "Movies",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TitleEs",
                table: "Movies",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SynopsisEs",
                table: "Movies");

            migrationBuilder.DropColumn(
                name: "TitleEs",
                table: "Movies");
        }
    }
}
