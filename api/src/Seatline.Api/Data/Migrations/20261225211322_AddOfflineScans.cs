using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Seatline.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddOfflineScans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "UsedReportedBy",
                table: "Tickets",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "UsedScanId",
                table: "Tickets",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "OfflineConflicts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    ScreeningId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ScannedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ScannedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    SentByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OfflineConflicts", x => x.Id);
                    table.CheckConstraint("CK_OfflineConflicts_kind", "\"Kind\" IN ('repeated', 'cancelled')");
                    table.ForeignKey(
                        name: "FK_OfflineConflicts_Tickets_TicketId",
                        column: x => x.TicketId,
                        principalTable: "Tickets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OfflineConflicts_TicketId",
                table: "OfflineConflicts",
                column: "TicketId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OfflineConflicts");

            migrationBuilder.DropColumn(
                name: "UsedReportedBy",
                table: "Tickets");

            migrationBuilder.DropColumn(
                name: "UsedScanId",
                table: "Tickets");
        }
    }
}
