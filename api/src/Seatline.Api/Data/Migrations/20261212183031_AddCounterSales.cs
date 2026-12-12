using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Seatline.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCounterSales : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "UserId",
                table: "Orders",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "CustomerEmail",
                table: "Orders",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PaymentMethod",
                table: "Orders",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SoldById",
                table: "Orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Orders_SoldById",
                table: "Orders",
                column: "SoldById");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_counter_seller_and_method",
                table: "Orders",
                sql: "\"Provider\" <> 'counter' OR (\"SoldById\" IS NOT NULL AND \"PaymentMethod\" IS NOT NULL AND \"PaymentMethod\" IN ('cash', 'card'))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_online_has_customer",
                table: "Orders",
                sql: "\"Provider\" = 'counter' OR \"UserId\" IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Orders_AspNetUsers_SoldById",
                table: "Orders",
                column: "SoldById",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Fails while counter orders exist (UserId becomes NOT NULL again); no data is deleted.
            migrationBuilder.DropForeignKey(
                name: "FK_Orders_AspNetUsers_SoldById",
                table: "Orders");

            migrationBuilder.DropIndex(
                name: "IX_Orders_SoldById",
                table: "Orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_counter_seller_and_method",
                table: "Orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_online_has_customer",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "CustomerEmail",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "PaymentMethod",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "SoldById",
                table: "Orders");

            migrationBuilder.AlterColumn<Guid>(
                name: "UserId",
                table: "Orders",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
