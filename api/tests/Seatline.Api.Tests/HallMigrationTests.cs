using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Pricing;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

/// <summary>The migration to hall plans, on a database that already has sales in Hall 1.</summary>
[Collection(ApiCollection.Name)]
public sealed class HallMigrationTests(SeatlineApiFactory factory)
{
    private const string PreviousMigration = "20261222231426_AddDemoHistoryPending";
    private const string HallPlansMigration = "20261223013717_AddHallPlans";

    private static readonly string[] SalesTables = ["Screenings", "Orders", "OrderSeats", "Tickets", "SeatReservations"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public Task Old_seats_keep_their_identity_and_gain_a_position() => WithSoldDatabaseAsync(async (db, connection) =>
    {
        const string identities = """
            SELECT concat_ws(' ', "Id", "AuditoriumId", "Row", "Number", "Kind") FROM "Seats" ORDER BY "Id"
            """;
        var seatsBefore = await ReadAsync(connection, identities);
        Assert.Equal(200, seatsBefore.Count);
        var salesBefore = await SalesAsync(connection);

        await db.GetService<IMigrator>().MigrateAsync(HallPlansMigration, Ct);

        Assert.Equal(seatsBefore, await ReadAsync(connection, identities));
        Assert.Equal(salesBefore, await SalesAsync(connection));

        var positions = await ReadAsync(connection, """
            SELECT concat_ws(' ', "Row" || "Number", "Line", "Column") FROM "Seats" ORDER BY "Row", "Number"
            """);
        Assert.Contains("A10 0 9", positions);
        Assert.Contains("A11 0 11", positions);
        Assert.Contains("J20 9 20", positions);
        Assert.Equal(HallLayout.Seats().Select(s => $"{s.Row}{s.Number} {s.Line} {s.Column}"), positions);

        Assert.Equal(
            [$"{HallLayout.AuditoriumId} Hall 1 10 21 200 t"],
            await ReadAsync(connection, """
                SELECT concat_ws(' ', "Id", "Name", "Lines", "Columns", "Capacity", "Active") FROM "Auditoriums"
                """));
    });

    [Fact]
    public Task Going_back_restores_the_old_shape() => WithSoldDatabaseAsync(async (db, connection) =>
    {
        const string hall = """
            SELECT to_jsonb(a)::text FROM "Auditoriums" a UNION ALL (SELECT to_jsonb(s)::text FROM "Seats" s ORDER BY s."Id")
            """;
        var before = await ReadAsync(connection, hall);
        var salesBefore = await SalesAsync(connection);

        await db.GetService<IMigrator>().MigrateAsync(HallPlansMigration, Ct);
        await db.GetService<IMigrator>().MigrateAsync(PreviousMigration, Ct);

        Assert.Equal(before, await ReadAsync(connection, hall));
        Assert.Equal(salesBefore, await SalesAsync(connection));
    });

    private static async Task<List<string>> SalesAsync(string connection)
    {
        var rows = new List<string>();
        foreach (var table in SalesTables)
        {
            var found = await ReadAsync(connection, $"""SELECT '{table} ' || to_jsonb(t)::text FROM "{table}" t ORDER BY 1""");
            Assert.NotEmpty(found);
            rows.AddRange(found);
        }

        return rows;
    }

    private static async Task<List<string>> ReadAsync(string connection, string sql)
    {
        await using var reading = new NpgsqlConnection(connection);
        await reading.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, reading);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    /// <summary>
    /// A scratch database at the migration before this one, with a paid order, its ticket for A11 and a held seat.
    /// Inserting or deleting a seat fails in it, so a migration can only pass by updating the seats in place.
    /// </summary>
    private async Task WithSoldDatabaseAsync(Func<AppDbContext, string, Task> test)
    {
        var database = "halls_" + Guid.NewGuid().ToString("N")[..12];
        var connection = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Database = database }.ConnectionString;
        await AdminAsync($"CREATE DATABASE \"{database}\"");
        try
        {
            await using var db = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options);
            await db.GetService<IMigrator>().MigrateAsync(PreviousMigration, Ct);

            var user = Guid.NewGuid();
            var movie = Guid.NewGuid();
            var screening = Guid.NewGuid();
            var order = Guid.NewGuid();
            var hold = Guid.NewGuid();
            var sold = HallLayout.SeatId("A", 11);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "AspNetUsers" ("Id", "DisplayName", "CreatedAt", "EmailConfirmed", "PhoneNumberConfirmed",
                    "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
                VALUES ({user}, 'Halls', now(), true, false, false, false, 0);
                INSERT INTO "Movies" ("Id", "Title", "Synopsis", "DurationMinutes", "AgeRating", "CreatedAt")
                VALUES ({movie}, 'Halls', 'Synopsis', 100, '12', now());
                INSERT INTO "Screenings" ("Id", "MovieId", "AuditoriumId", "StartsAt", "EndsAt", "Price", "Status", "CreatedAt")
                VALUES ({screening}, {movie}, {HallLayout.AuditoriumId}, now() + interval '1 day', now() + interval '1 day 2 hours',
                    8.50, 'Scheduled', now());
                INSERT INTO "Orders" ("Id", "UserId", "ScreeningId", "HoldId", "Amount", "Discount", "Status", "Provider",
                    "Language", "CreatedAt", "PaidAt")
                VALUES ({order}, {user}, {screening}, {hold}, 8.50, 0, 'Paid', 'simulated', 'en', now(), now());
                INSERT INTO "OrderSeats" ("OrderId", "SeatId", "Row", "Number", "TicketTypeId", "ListPrice", "PaidPrice")
                VALUES ({order}, {sold}, 'A', 11, {DefaultTicketTypes.GeneralId}, 8.50, 8.50);
                INSERT INTO "Tickets" ("Id", "OrderId", "ScreeningId", "SeatId", "Row", "Number", "TicketTypeId", "PaidPrice",
                    "Status", "CreatedAt")
                VALUES ({Guid.NewGuid()}, {order}, {screening}, {sold}, 'A', 11, {DefaultTicketTypes.GeneralId}, 8.50,
                    'Valid', now());
                INSERT INTO "SeatReservations" ("Id", "ScreeningId", "SeatId", "UserId", "HoldId", "Status", "ExpiresAt", "CreatedAt")
                VALUES ({Guid.NewGuid()}, {screening}, {sold}, {user}, {hold}, 'Sold', NULL, now()),
                    ({Guid.NewGuid()}, {screening}, {HallLayout.SeatId("J", 20)}, {user}, {Guid.NewGuid()}, 'Held',
                    now() + interval '10 minutes', now());
                """, Ct);
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION refuse_seat_change() RETURNS trigger LANGUAGE plpgsql
                    AS $$ BEGIN RAISE EXCEPTION 'A seat was inserted or deleted'; END $$;
                CREATE TRIGGER keep_seats BEFORE INSERT OR DELETE ON "Seats"
                    FOR EACH ROW EXECUTE FUNCTION refuse_seat_change();
                """, Ct);

            await test(db, connection);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await AdminAsync($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)");
        }
    }

    private async Task AdminAsync(string sql)
    {
        await using var admin = new NpgsqlConnection(factory.ConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, admin);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
