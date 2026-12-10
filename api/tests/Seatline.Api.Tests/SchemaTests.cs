using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Emails;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class SchemaTests(SeatlineApiFactory factory)
{
    private static Movie NewMovie() => new()
    {
        Id = Guid.NewGuid(),
        Title = "Schema Test " + Guid.NewGuid().ToString("N")[..8],
        Synopsis = "Synopsis",
        DurationMinutes = 100,
        AgeRating = "PG",
        CreatedAt = DateTimeOffset.UtcNow,
    };

    private static Screening NewScreening(Guid movieId, DateTimeOffset startsAt, ScreeningStatus status = ScreeningStatus.Scheduled) => new()
    {
        Id = Guid.NewGuid(),
        MovieId = movieId,
        AuditoriumId = HallLayout.AuditoriumId,
        StartsAt = startsAt,
        EndsAt = startsAt.AddHours(2),
        Price = 9.50m,
        Status = status,
        CreatedAt = DateTimeOffset.UtcNow,
    };

    [Fact]
    public async Task Hall_has_200_seats_with_four_accessible()
    {
        var seats = await factory.WithDbAsync(db =>
            db.Seats.Where(s => s.AuditoriumId == HallLayout.AuditoriumId).ToListAsync(TestContext.Current.CancellationToken));

        Assert.Equal(200, seats.Count);
        var accessible = seats.Where(s => s.Kind == SeatKind.Accessible).Select(s => s.Row + s.Number).Order().ToArray();
        Assert.Equal(new[] { "J1", "J19", "J2", "J20" }, accessible);
    }

    [Fact]
    public async Task Database_rejects_two_reservations_for_the_same_seat_and_screening()
    {
        var ct = TestContext.Current.CancellationToken;
        var user = await factory.WithDbAsync(db => db.Users.FirstAsync(ct));
        var movie = NewMovie();
        var screening = NewScreening(movie.Id, factory.NextSlot());
        await factory.WithDbAsync(async db =>
        {
            db.Movies.Add(movie);
            db.Screenings.Add(screening);
            await db.SaveChangesAsync(ct);
        });

        SeatReservation Reservation() => new()
        {
            Id = Guid.NewGuid(),
            ScreeningId = screening.Id,
            SeatId = HallLayout.SeatId("A", 1),
            UserId = user.Id,
            HoldId = Guid.NewGuid(),
            Status = ReservationStatus.Held,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
            CreatedAt = DateTimeOffset.UtcNow,
        };

        await factory.WithDbAsync(async db =>
        {
            db.SeatReservations.Add(Reservation());
            await db.SaveChangesAsync(ct);
        });

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => factory.WithDbAsync(async db =>
        {
            db.SeatReservations.Add(Reservation());
            await db.SaveChangesAsync(ct);
        }));
        Assert.True(PostgresErrors.IsUniqueViolation(ex));
    }

    [Fact]
    public async Task Database_rejects_overlapping_scheduled_screenings()
    {
        var ct = TestContext.Current.CancellationToken;
        var movie = NewMovie();
        var start = factory.NextSlot();
        await factory.WithDbAsync(async db =>
        {
            db.Movies.Add(movie);
            db.Screenings.Add(NewScreening(movie.Id, start));
            await db.SaveChangesAsync(ct);
        });

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => factory.WithDbAsync(async db =>
        {
            db.Screenings.Add(NewScreening(movie.Id, start.AddHours(1)));
            await db.SaveChangesAsync(ct);
        }));
        Assert.True(PostgresErrors.IsExclusionViolation(ex));
    }

    [Fact]
    public async Task Cancelled_screenings_do_not_block_the_slot()
    {
        var ct = TestContext.Current.CancellationToken;
        var movie = NewMovie();
        var start = factory.NextSlot();
        await factory.WithDbAsync(async db =>
        {
            db.Movies.Add(movie);
            db.Screenings.Add(NewScreening(movie.Id, start, ScreeningStatus.Cancelled));
            db.Screenings.Add(NewScreening(movie.Id, start));
            await db.SaveChangesAsync(ct);
        });
    }

    [Fact]
    public async Task Default_ticket_types_exist_after_migration()
    {
        var types = await factory.WithDbAsync(db =>
            db.TicketTypes.OrderBy(t => t.SortOrder).ToListAsync(TestContext.Current.CancellationToken));

        Assert.Equal(2, types.Count);
        Assert.Equal(1, types.Count(t => t.IsDefault));

        var general = types[0];
        Assert.Equal(DefaultTicketTypes.GeneralId, general.Id);
        Assert.Equal("General", general.Name);
        Assert.Equal("General", general.NameEs);
        Assert.Equal(0, general.DiscountPercent);
        Assert.False(general.RequiresProof);
        Assert.True(general.IsDefault);
        Assert.True(general.Active);
        Assert.Equal(0, general.SortOrder);

        var reduced = types[1];
        Assert.Equal(DefaultTicketTypes.ReducedId, reduced.Id);
        Assert.Equal("Reduced", reduced.Name);
        Assert.Equal("Reducida", reduced.NameEs);
        Assert.Equal(25, reduced.DiscountPercent);
        Assert.True(reduced.RequiresProof);
        Assert.False(reduced.IsDefault);
        Assert.True(reduced.Active);
        Assert.Equal(1, reduced.SortOrder);
    }

    [Fact]
    public async Task Coupon_codes_are_unique()
    {
        var ct = TestContext.Current.CancellationToken;
        Coupon Estreno() => new()
        {
            Id = Guid.NewGuid(),
            Code = "ESTRENO10",
            Kind = CouponKind.Percent,
            Value = 10,
            MaxUses = 500,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => factory.WithDbAsync(async db =>
        {
            db.Coupons.AddRange(Estreno(), Estreno());
            await db.SaveChangesAsync(ct);
        }));
        Assert.True(PostgresErrors.IsUniqueViolation(ex));
    }

    [Fact]
    public async Task Backfill_gives_existing_orders_the_general_type_and_their_price()
    {
        var ct = TestContext.Current.CancellationToken;
        const string previousMigration = "20261207162536_MovieSpanishTexts";

        // A scratch database on the shared container, migrated to the migration before the pricing one.
        var database = "backfill_" + Guid.NewGuid().ToString("N")[..12];
        var connection = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Database = database }.ConnectionString;
        await using (var admin = new NpgsqlConnection(factory.ConnectionString))
        {
            await admin.OpenAsync(ct);
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", admin);
            await create.ExecuteNonQueryAsync(ct);
        }

        try
        {
            await using var db = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options);
            await db.GetService<IMigrator>().MigrateAsync(previousMigration, ct);

            var user = Guid.NewGuid();
            var movie = Guid.NewGuid();
            var screening = Guid.NewGuid();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "AspNetUsers" ("Id", "DisplayName", "CreatedAt", "EmailConfirmed", "PhoneNumberConfirmed",
                    "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
                VALUES ({user}, 'Backfill', now(), true, false, false, false, 0);
                INSERT INTO "Movies" ("Id", "Title", "Synopsis", "DurationMinutes", "AgeRating", "CreatedAt")
                VALUES ({movie}, 'Backfill', 'Synopsis', 100, 'PG', now());
                INSERT INTO "Screenings" ("Id", "MovieId", "AuditoriumId", "StartsAt", "EndsAt", "Price", "Status", "CreatedAt")
                VALUES ({screening}, {movie}, {HallLayout.AuditoriumId}, now() + interval '1 day', now() + interval '1 day 2 hours',
                    8.50, 'Scheduled', now());
                """, ct);

            // Rows are inserted out of order so the "last seat" is decided by row and number, not insertion order.
            var first = await InsertOrderAsync(db, user, screening, 25.50m, [("B", 3), ("A", 1), ("A", 2)], ct);
            var second = await InsertOrderAsync(db, user, screening, 10.00m, [("C", 9), ("C", 7), ("C", 8)], ct);

            await db.GetService<IMigrator>().MigrateAsync(null, ct);

            async Task<List<(string Row, int Number, Guid TypeId, decimal List, decimal Paid)>> SeatsAsync(Guid orderId)
            {
                var rows = new List<(string, int, Guid, decimal, decimal)>();
                await using var connectionToRead = new NpgsqlConnection(connection);
                await connectionToRead.OpenAsync(ct);
                await using var command = new NpgsqlCommand("""
                    SELECT "Row", "Number", "TicketTypeId", "ListPrice", "PaidPrice" FROM "OrderSeats"
                    WHERE "OrderId" = @id ORDER BY "Row", "Number"
                    """, connectionToRead);
                command.Parameters.AddWithValue("id", orderId);
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    rows.Add((reader.GetString(0), reader.GetInt32(1), reader.GetGuid(2), reader.GetDecimal(3), reader.GetDecimal(4)));
                }

                return rows;
            }

            async Task<List<(string Row, int Number, Guid TypeId, decimal Paid)>> TicketsAsync(Guid orderId)
            {
                var rows = new List<(string, int, Guid, decimal)>();
                await using var connectionToRead = new NpgsqlConnection(connection);
                await connectionToRead.OpenAsync(ct);
                await using var command = new NpgsqlCommand("""
                    SELECT "Row", "Number", "TicketTypeId", "PaidPrice" FROM "Tickets"
                    WHERE "OrderId" = @id ORDER BY "Row", "Number"
                    """, connectionToRead);
                command.Parameters.AddWithValue("id", orderId);
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    rows.Add((reader.GetString(0), reader.GetInt32(1), reader.GetGuid(2), reader.GetDecimal(3)));
                }

                return rows;
            }

            var general = DefaultTicketTypes.GeneralId;
            Assert.Equal(
                [("A", 1, general, 8.50m, 8.50m), ("A", 2, general, 8.50m, 8.50m), ("B", 3, general, 8.50m, 8.50m)],
                await SeatsAsync(first));
            Assert.Equal(
                [("A", 1, general, 8.50m), ("A", 2, general, 8.50m), ("B", 3, general, 8.50m)],
                await TicketsAsync(first));

            Assert.Equal(
                [("C", 7, general, 3.33m, 3.33m), ("C", 8, general, 3.33m, 3.33m), ("C", 9, general, 3.34m, 3.34m)],
                await SeatsAsync(second));
            Assert.Equal(
                [("C", 7, general, 3.33m), ("C", 8, general, 3.33m), ("C", 9, general, 3.34m)],
                await TicketsAsync(second));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var admin = new NpgsqlConnection(factory.ConnectionString);
            await admin.OpenAsync(ct);
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync(ct);
        }
    }

    private async Task<Guid> NewEmailOrderAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var user = await factory.WithDbAsync(db => db.Users.Select(u => u.Id).FirstAsync(ct));
        var movie = NewMovie();
        var screening = NewScreening(movie.Id, factory.NextSlot());
        return await factory.WithDbAsync(async db =>
        {
            db.Movies.Add(movie);
            db.Screenings.Add(screening);
            await db.SaveChangesAsync(ct);

            // Refunded, so the ticket backfill (which looks for Paid orders without tickets) leaves it alone.
            var order = Guid.NewGuid();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "Orders" ("Id", "UserId", "ScreeningId", "HoldId", "Amount", "Discount", "Status", "Provider", "Language", "CreatedAt")
                VALUES ({order}, {user}, {screening.Id}, {Guid.NewGuid()}, 9.50, 0, 'Refunded', 'simulated', 'en', now());
                """, ct);
            return order;
        });
    }

    private static OutgoingEmail NewEmail(Guid orderId, OutgoingEmailKind kind) => new()
    {
        Id = Guid.NewGuid(),
        OrderId = orderId,
        Kind = kind,
        To = "schema@example.com",
        Status = OutgoingEmailStatus.NotSent,
        CreatedAt = DateTimeOffset.UtcNow,
        NextAttemptAt = DateTimeOffset.UtcNow,
    };

    [Fact]
    public async Task Outgoing_emails_are_unique_per_order_and_kind()
    {
        var ct = TestContext.Current.CancellationToken;
        var order = await NewEmailOrderAsync();

        await factory.WithDbAsync(async db =>
        {
            db.OutgoingEmails.Add(NewEmail(order, OutgoingEmailKind.Confirmation));
            db.OutgoingEmails.Add(NewEmail(order, OutgoingEmailKind.Cancellation));
            await db.SaveChangesAsync(ct);
        });

        await Assert.ThrowsAsync<DbUpdateException>(() => factory.WithDbAsync(async db =>
        {
            db.OutgoingEmails.Add(NewEmail(order, OutgoingEmailKind.Confirmation));
            await db.SaveChangesAsync(ct);
        }));
    }

    [Fact]
    public async Task Existing_email_rows_are_confirmations()
    {
        var ct = TestContext.Current.CancellationToken;
        var order = await NewEmailOrderAsync();
        var id = Guid.NewGuid();
        await factory.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO "OutgoingEmails" ("Id", "OrderId", "To", "Language", "Status", "Attempts", "NextAttemptAt", "CreatedAt")
            VALUES ({id}, {order}, 'old@example.com', 'en', 'Sent', 1, now(), now());
            """, ct));

        var kind = await factory.WithDbAsync(db =>
            db.OutgoingEmails.AsNoTracking().Where(e => e.Id == id).Select(e => e.Kind).SingleAsync(ct));

        Assert.Equal(OutgoingEmailKind.Confirmation, kind);
    }

    /// <summary>An order and its tickets as they exist before the pricing migration (no per-seat price columns yet).</summary>
    private static async Task<Guid> InsertOrderAsync(
        AppDbContext db, Guid user, Guid screening, decimal amount, (string Row, int Number)[] seats, CancellationToken ct)
    {
        var order = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "Orders" ("Id", "UserId", "ScreeningId", "HoldId", "Amount", "Status", "Provider", "CreatedAt", "PaidAt")
            VALUES ({order}, {user}, {screening}, {Guid.NewGuid()}, {amount}, 'Paid', 'simulated', now(), now());
            """, ct);
        foreach (var (row, number) in seats)
        {
            var seat = HallLayout.SeatId(row, number);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "OrderSeats" ("OrderId", "SeatId", "Row", "Number") VALUES ({order}, {seat}, {row}, {number});
                INSERT INTO "Tickets" ("Id", "OrderId", "ScreeningId", "SeatId", "Row", "Number", "Status", "CreatedAt")
                VALUES ({Guid.NewGuid()}, {order}, {screening}, {seat}, {row}, {number}, 'Valid', now());
                """, ct);
        }

        return order;
    }
}
