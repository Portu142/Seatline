using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Seatline.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddRescheduledNotices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OutgoingEmails_OrderId_Kind_RefundId",
                table: "OutgoingEmails");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PreviousStartsAt",
                table: "OutgoingEmails",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_OutgoingEmails_OrderId_Kind_RefundId",
                table: "OutgoingEmails",
                columns: new[] { "OrderId", "Kind", "RefundId" },
                unique: true,
                filter: "\"Kind\" IN ('Confirmation', 'Cancellation')")
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The restored unique index has no room for several rows per order, and the kind would be unknown.
            migrationBuilder.Sql("DELETE FROM \"OutgoingEmails\" WHERE \"Kind\" = 'Rescheduled'");

            migrationBuilder.DropIndex(
                name: "IX_OutgoingEmails_OrderId_Kind_RefundId",
                table: "OutgoingEmails");

            migrationBuilder.DropColumn(
                name: "PreviousStartsAt",
                table: "OutgoingEmails");

            migrationBuilder.CreateIndex(
                name: "IX_OutgoingEmails_OrderId_Kind_RefundId",
                table: "OutgoingEmails",
                columns: new[] { "OrderId", "Kind", "RefundId" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }
    }
}
