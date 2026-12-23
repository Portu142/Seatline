using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Seatline.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddHallNameIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Unique without case. EF Core cannot describe an index on an expression, so it is not in the model.
            migrationBuilder.Sql(
                """CREATE UNIQUE INDEX "IX_Auditoriums_Name_Lower" ON "Auditoriums" (lower("Name"));""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DROP INDEX "IX_Auditoriums_Name_Lower";""");
        }
    }
}
