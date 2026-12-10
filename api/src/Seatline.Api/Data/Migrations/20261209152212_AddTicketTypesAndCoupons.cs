using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Seatline.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddTicketTypesAndCoupons : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "PaidPrice",
                table: "Tickets",
                type: "numeric(10,2)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TicketTypeId",
                table: "Tickets",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CouponId",
                table: "Orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Discount",
                table: "Orders",
                type: "numeric(10,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "ListPrice",
                table: "OrderSeats",
                type: "numeric(10,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PaidPrice",
                table: "OrderSeats",
                type: "numeric(10,2)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TicketTypeId",
                table: "OrderSeats",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Coupons",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Value = table.Column<decimal>(type: "numeric(10,2)", nullable: false),
                    MaxUses = table.Column<int>(type: "integer", nullable: false),
                    ExpiresOn = table.Column<DateOnly>(type: "date", nullable: true),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Coupons", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TicketTypes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    NameEs = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    DiscountPercent = table.Column<int>(type: "integer", nullable: false),
                    RequiresProof = table.Column<bool>(type: "boolean", nullable: false),
                    IsDefault = table.Column<bool>(type: "boolean", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TicketTypes", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "TicketTypes",
                columns: new[] { "Id", "Active", "CreatedAt", "DiscountPercent", "IsDefault", "Name", "NameEs", "RequiresProof", "SortOrder" },
                values: new object[,]
                {
                    { new Guid("00000000-0000-0000-0000-00000000a001"), true, new DateTimeOffset(new DateTime(2026, 12, 9, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 0, true, "General", "General", false, 0 },
                    { new Guid("00000000-0000-0000-0000-00000000a002"), true, new DateTimeOffset(new DateTime(2026, 12, 9, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 25, false, "Reduced", "Reducida", true, 1 }
                });

            // Every existing seat becomes a General seat priced at its share of the order: the amount split evenly
            // to the cent, the remainder on the last seat in row/number order. Tickets copy their order seat.
            migrationBuilder.Sql("""
                UPDATE "OrderSeats" AS os
                SET "TicketTypeId" = '00000000-0000-0000-0000-00000000a001',
                    "ListPrice" = priced.price,
                    "PaidPrice" = priced.price
                FROM (
                    SELECT s."OrderId", s."SeatId",
                           ROUND(o."Amount" / c.n, 2)
                           + CASE WHEN ROW_NUMBER() OVER (PARTITION BY s."OrderId" ORDER BY s."Row" DESC, s."Number" DESC) = 1
                                  THEN o."Amount" - ROUND(o."Amount" / c.n, 2) * c.n
                                  ELSE 0 END AS price
                    FROM "OrderSeats" s
                    JOIN "Orders" o ON o."Id" = s."OrderId"
                    JOIN (SELECT "OrderId", COUNT(*) AS n FROM "OrderSeats" GROUP BY "OrderId") c ON c."OrderId" = s."OrderId"
                ) AS priced
                WHERE os."OrderId" = priced."OrderId" AND os."SeatId" = priced."SeatId";
                """);

            migrationBuilder.Sql("""
                UPDATE "Tickets" AS t
                SET "TicketTypeId" = os."TicketTypeId",
                    "PaidPrice" = os."PaidPrice"
                FROM "OrderSeats" os
                WHERE os."OrderId" = t."OrderId" AND os."SeatId" = t."SeatId";
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "TicketTypeId",
                table: "OrderSeats",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "ListPrice",
                table: "OrderSeats",
                type: "numeric(10,2)",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(10,2)",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "PaidPrice",
                table: "OrderSeats",
                type: "numeric(10,2)",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(10,2)",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "TicketTypeId",
                table: "Tickets",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "PaidPrice",
                table: "Tickets",
                type: "numeric(10,2)",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(10,2)",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Tickets_TicketTypeId",
                table: "Tickets",
                column: "TicketTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_CouponId_Status",
                table: "Orders",
                columns: new[] { "CouponId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_OrderSeats_TicketTypeId",
                table: "OrderSeats",
                column: "TicketTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_Coupons_Code",
                table: "Coupons",
                column: "Code",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_OrderSeats_TicketTypes_TicketTypeId",
                table: "OrderSeats",
                column: "TicketTypeId",
                principalTable: "TicketTypes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Orders_Coupons_CouponId",
                table: "Orders",
                column: "CouponId",
                principalTable: "Coupons",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Tickets_TicketTypes_TicketTypeId",
                table: "Tickets",
                column: "TicketTypeId",
                principalTable: "TicketTypes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_OrderSeats_TicketTypes_TicketTypeId",
                table: "OrderSeats");

            migrationBuilder.DropForeignKey(
                name: "FK_Orders_Coupons_CouponId",
                table: "Orders");

            migrationBuilder.DropForeignKey(
                name: "FK_Tickets_TicketTypes_TicketTypeId",
                table: "Tickets");

            migrationBuilder.DropTable(
                name: "Coupons");

            migrationBuilder.DropTable(
                name: "TicketTypes");

            migrationBuilder.DropIndex(
                name: "IX_Tickets_TicketTypeId",
                table: "Tickets");

            migrationBuilder.DropIndex(
                name: "IX_Orders_CouponId_Status",
                table: "Orders");

            migrationBuilder.DropIndex(
                name: "IX_OrderSeats_TicketTypeId",
                table: "OrderSeats");

            migrationBuilder.DropColumn(
                name: "PaidPrice",
                table: "Tickets");

            migrationBuilder.DropColumn(
                name: "TicketTypeId",
                table: "Tickets");

            migrationBuilder.DropColumn(
                name: "CouponId",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "Discount",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "ListPrice",
                table: "OrderSeats");

            migrationBuilder.DropColumn(
                name: "PaidPrice",
                table: "OrderSeats");

            migrationBuilder.DropColumn(
                name: "TicketTypeId",
                table: "OrderSeats");
        }
    }
}
