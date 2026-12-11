using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Seatline.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddRefunds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OutgoingEmails_OrderId_Kind",
                table: "OutgoingEmails");

            migrationBuilder.AddColumn<Guid>(
                name: "RefundId",
                table: "Tickets",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RefundId",
                table: "OutgoingEmails",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Refunds",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(8,2)", nullable: false),
                    Reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ClosesOrder = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Refunds", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Refunds_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Orders already refunding or refunded each get one record that covers the whole order. The key stays
            // refund-{orderId}: that is what the gateway was (or may yet be) called with.
            migrationBuilder.Sql("""
                INSERT INTO "Refunds" ("Id","OrderId","Amount","Reason","Status","IdempotencyKey","ClosesOrder","CreatedAt","CompletedAt")
                SELECT gen_random_uuid(), o."Id", o."Amount", COALESCE(o."RefundReason", 'unknown'),
                       CASE WHEN o."Status" = 'Refunded' THEN 'Refunded' ELSE 'Pending' END,
                       'refund-' || o."Id"::text, TRUE, COALESCE(o."ClosedAt", o."PaidAt", o."CreatedAt"),
                       CASE WHEN o."Status" = 'Refunded' THEN o."ClosedAt" END
                FROM "Orders" o WHERE o."Status" IN ('Refunding', 'Refunded');
                UPDATE "Tickets" t SET "RefundId" = r."Id" FROM "Refunds" r WHERE r."OrderId" = t."OrderId";
                UPDATE "OutgoingEmails" e SET "RefundId" = r."Id" FROM "Refunds" r
                WHERE r."OrderId" = e."OrderId" AND e."Kind" = 'Cancellation';
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Tickets_RefundId",
                table: "Tickets",
                column: "RefundId");

            migrationBuilder.CreateIndex(
                name: "IX_OutgoingEmails_OrderId_Kind_RefundId",
                table: "OutgoingEmails",
                columns: new[] { "OrderId", "Kind", "RefundId" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_OutgoingEmails_RefundId",
                table: "OutgoingEmails",
                column: "RefundId");

            migrationBuilder.CreateIndex(
                name: "IX_Refunds_IdempotencyKey",
                table: "Refunds",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Refunds_OrderId",
                table: "Refunds",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_Refunds_Status",
                table: "Refunds",
                column: "Status",
                filter: "\"Status\" = 'Pending'");

            migrationBuilder.AddForeignKey(
                name: "FK_OutgoingEmails_Refunds_RefundId",
                table: "OutgoingEmails",
                column: "RefundId",
                principalTable: "Refunds",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_Tickets_Refunds_RefundId",
                table: "Tickets",
                column: "RefundId",
                principalTable: "Refunds",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The old unique index on (OrderId, Kind) cannot hold two cancellations of one order: keep the earliest.
            migrationBuilder.Sql("""
                DELETE FROM "OutgoingEmails" e
                USING (
                    SELECT "Id", ROW_NUMBER() OVER (PARTITION BY "OrderId" ORDER BY "CreatedAt", "Id") AS n
                    FROM "OutgoingEmails" WHERE "Kind" = 'Cancellation'
                ) ranked
                WHERE e."Id" = ranked."Id" AND ranked.n > 1;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_OutgoingEmails_Refunds_RefundId",
                table: "OutgoingEmails");

            migrationBuilder.DropForeignKey(
                name: "FK_Tickets_Refunds_RefundId",
                table: "Tickets");

            migrationBuilder.DropTable(
                name: "Refunds");

            migrationBuilder.DropIndex(
                name: "IX_Tickets_RefundId",
                table: "Tickets");

            migrationBuilder.DropIndex(
                name: "IX_OutgoingEmails_OrderId_Kind_RefundId",
                table: "OutgoingEmails");

            migrationBuilder.DropIndex(
                name: "IX_OutgoingEmails_RefundId",
                table: "OutgoingEmails");

            migrationBuilder.DropColumn(
                name: "RefundId",
                table: "Tickets");

            migrationBuilder.DropColumn(
                name: "RefundId",
                table: "OutgoingEmails");

            migrationBuilder.CreateIndex(
                name: "IX_OutgoingEmails_OrderId_Kind",
                table: "OutgoingEmails",
                columns: new[] { "OrderId", "Kind" },
                unique: true);
        }
    }
}
