using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Seatline.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Catalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:btree_gist", ",,");

            migrationBuilder.CreateTable(
                name: "Auditoriums",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Rows = table.Column<int>(type: "integer", nullable: false),
                    SeatsPerRow = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Auditoriums", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Movies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Synopsis = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    DurationMinutes = table.Column<int>(type: "integer", nullable: false),
                    AgeRating = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    PosterUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Movies", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Seats",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AuditoriumId = table.Column<Guid>(type: "uuid", nullable: false),
                    Row = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Seats", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Seats_Auditoriums_AuditoriumId",
                        column: x => x.AuditoriumId,
                        principalTable: "Auditoriums",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Screenings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MovieId = table.Column<Guid>(type: "uuid", nullable: false),
                    AuditoriumId = table.Column<Guid>(type: "uuid", nullable: false),
                    StartsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EndsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Price = table.Column<decimal>(type: "numeric(6,2)", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Screenings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Screenings_Auditoriums_AuditoriumId",
                        column: x => x.AuditoriumId,
                        principalTable: "Auditoriums",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Screenings_Movies_MovieId",
                        column: x => x.MovieId,
                        principalTable: "Movies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SeatReservations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ScreeningId = table.Column<Guid>(type: "uuid", nullable: false),
                    SeatId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    HoldId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeatReservations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SeatReservations_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SeatReservations_Screenings_ScreeningId",
                        column: x => x.ScreeningId,
                        principalTable: "Screenings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SeatReservations_Seats_SeatId",
                        column: x => x.SeatId,
                        principalTable: "Seats",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "Auditoriums",
                columns: new[] { "Id", "Name", "Rows", "SeatsPerRow" },
                values: new object[] { new Guid("5ea7a000-0000-0000-0000-000000000001"), "Hall 1", 10, 20 });

            migrationBuilder.InsertData(
                table: "Seats",
                columns: new[] { "Id", "AuditoriumId", "Kind", "Number", "Row" },
                values: new object[,]
                {
                    { new Guid("5ea70000-0000-0000-0000-000001000001"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 1, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000002"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 2, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000003"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 3, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000004"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 4, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000005"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 5, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000006"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 6, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000007"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 7, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000008"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 8, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000009"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 9, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000010"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 10, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000011"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 11, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000012"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 12, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000013"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 13, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000014"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 14, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000015"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 15, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000016"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 16, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000017"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 17, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000018"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 18, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000019"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 19, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000001000020"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 20, "A" },
                    { new Guid("5ea70000-0000-0000-0000-000002000001"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 1, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000002"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 2, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000003"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 3, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000004"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 4, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000005"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 5, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000006"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 6, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000007"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 7, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000008"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 8, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000009"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 9, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000010"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 10, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000011"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 11, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000012"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 12, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000013"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 13, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000014"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 14, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000015"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 15, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000016"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 16, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000017"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 17, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000018"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 18, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000019"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 19, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000002000020"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 20, "B" },
                    { new Guid("5ea70000-0000-0000-0000-000003000001"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 1, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000002"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 2, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000003"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 3, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000004"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 4, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000005"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 5, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000006"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 6, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000007"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 7, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000008"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 8, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000009"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 9, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000010"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 10, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000011"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 11, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000012"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 12, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000013"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 13, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000014"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 14, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000015"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 15, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000016"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 16, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000017"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 17, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000018"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 18, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000019"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 19, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000003000020"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 20, "C" },
                    { new Guid("5ea70000-0000-0000-0000-000004000001"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 1, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000002"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 2, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000003"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 3, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000004"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 4, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000005"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 5, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000006"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 6, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000007"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 7, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000008"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 8, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000009"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 9, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000010"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 10, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000011"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 11, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000012"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 12, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000013"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 13, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000014"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 14, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000015"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 15, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000016"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 16, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000017"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 17, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000018"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 18, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000019"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 19, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000004000020"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 20, "D" },
                    { new Guid("5ea70000-0000-0000-0000-000005000001"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 1, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000002"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 2, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000003"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 3, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000004"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 4, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000005"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 5, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000006"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 6, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000007"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 7, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000008"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 8, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000009"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 9, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000010"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 10, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000011"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 11, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000012"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 12, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000013"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 13, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000014"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 14, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000015"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 15, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000016"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 16, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000017"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 17, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000018"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 18, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000019"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 19, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000005000020"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 20, "E" },
                    { new Guid("5ea70000-0000-0000-0000-000006000001"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 1, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000002"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 2, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000003"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 3, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000004"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 4, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000005"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 5, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000006"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 6, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000007"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 7, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000008"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 8, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000009"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 9, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000010"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 10, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000011"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 11, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000012"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 12, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000013"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 13, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000014"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 14, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000015"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 15, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000016"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 16, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000017"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 17, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000018"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 18, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000019"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 19, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000006000020"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 20, "F" },
                    { new Guid("5ea70000-0000-0000-0000-000007000001"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 1, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000002"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 2, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000003"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 3, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000004"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 4, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000005"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 5, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000006"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 6, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000007"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 7, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000008"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 8, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000009"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 9, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000010"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 10, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000011"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 11, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000012"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 12, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000013"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 13, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000014"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 14, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000015"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 15, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000016"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 16, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000017"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 17, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000018"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 18, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000019"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 19, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000007000020"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 20, "G" },
                    { new Guid("5ea70000-0000-0000-0000-000008000001"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 1, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000002"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 2, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000003"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 3, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000004"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 4, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000005"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 5, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000006"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 6, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000007"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 7, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000008"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 8, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000009"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 9, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000010"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 10, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000011"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 11, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000012"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 12, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000013"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 13, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000014"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 14, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000015"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 15, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000016"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 16, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000017"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 17, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000018"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 18, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000019"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 19, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000008000020"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 20, "H" },
                    { new Guid("5ea70000-0000-0000-0000-000009000001"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 1, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000002"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 2, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000003"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 3, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000004"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 4, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000005"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 5, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000006"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 6, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000007"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 7, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000008"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 8, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000009"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 9, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000010"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 10, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000011"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 11, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000012"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 12, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000013"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 13, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000014"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 14, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000015"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 15, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000016"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 16, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000017"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 17, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000018"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 18, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000019"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 19, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000009000020"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 20, "I" },
                    { new Guid("5ea70000-0000-0000-0000-000010000001"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Accessible", 1, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000002"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Accessible", 2, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000003"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 3, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000004"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 4, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000005"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 5, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000006"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 6, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000007"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 7, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000008"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 8, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000009"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 9, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000010"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 10, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000011"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 11, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000012"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 12, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000013"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 13, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000014"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 14, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000015"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 15, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000016"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 16, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000017"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 17, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000018"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Standard", 18, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000019"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Accessible", 19, "J" },
                    { new Guid("5ea70000-0000-0000-0000-000010000020"), new Guid("5ea7a000-0000-0000-0000-000000000001"), "Accessible", 20, "J" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_Screenings_AuditoriumId_StartsAt",
                table: "Screenings",
                columns: new[] { "AuditoriumId", "StartsAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Screenings_MovieId",
                table: "Screenings",
                column: "MovieId");

            migrationBuilder.CreateIndex(
                name: "IX_SeatReservations_ExpiresAt",
                table: "SeatReservations",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_SeatReservations_HoldId",
                table: "SeatReservations",
                column: "HoldId");

            migrationBuilder.CreateIndex(
                name: "IX_SeatReservations_ScreeningId_SeatId",
                table: "SeatReservations",
                columns: new[] { "ScreeningId", "SeatId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SeatReservations_SeatId",
                table: "SeatReservations",
                column: "SeatId");

            migrationBuilder.CreateIndex(
                name: "IX_SeatReservations_UserId",
                table: "SeatReservations",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_Seats_AuditoriumId_Row_Number",
                table: "Seats",
                columns: new[] { "AuditoriumId", "Row", "Number" },
                unique: true);

            migrationBuilder.Sql("""
                ALTER TABLE "Screenings" ADD CONSTRAINT "EX_Screenings_NoOverlap"
                EXCLUDE USING gist ("AuditoriumId" WITH =, tstzrange("StartsAt", "EndsAt") WITH &&)
                WHERE ("Status" = 'Scheduled');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""ALTER TABLE "Screenings" DROP CONSTRAINT "EX_Screenings_NoOverlap";""");

            migrationBuilder.DropTable(
                name: "SeatReservations");

            migrationBuilder.DropTable(
                name: "Screenings");

            migrationBuilder.DropTable(
                name: "Seats");

            migrationBuilder.DropTable(
                name: "Movies");

            migrationBuilder.DropTable(
                name: "Auditoriums");

            migrationBuilder.AlterDatabase()
                .OldAnnotation("Npgsql:PostgresExtension:btree_gist", ",,");
        }
    }
}
