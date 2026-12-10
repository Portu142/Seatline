using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Seatline.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEmailKindAndCancellations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OutgoingEmails_OrderId",
                table: "OutgoingEmails");

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "OutgoingEmails",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Confirmation");

            migrationBuilder.CreateIndex(
                name: "IX_OutgoingEmails_OrderId_Kind",
                table: "OutgoingEmails",
                columns: new[] { "OrderId", "Kind" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OutgoingEmails_OrderId_Kind",
                table: "OutgoingEmails");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "OutgoingEmails");

            migrationBuilder.CreateIndex(
                name: "IX_OutgoingEmails_OrderId",
                table: "OutgoingEmails",
                column: "OrderId",
                unique: true);
        }
    }
}
