using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Tickets;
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
        var all = await factory.WithDbAsync(db =>
            db.TicketTypes.OrderBy(t => t.SortOrder).ToListAsync(TestContext.Current.CancellationToken));

        // Other tests on the shared database add types of their own, so only the two seeded ones are counted.
        var types = all.Where(t => t.Id == DefaultTicketTypes.GeneralId || t.Id == DefaultTicketTypes.ReducedId).ToList();
        Assert.Equal(2, types.Count);
        Assert.Equal(1, all.Count(t => t.IsDefault));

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

    private static Refund NewRefund(Guid orderId, Guid? id = null, string? key = null)
    {
        var refundId = id ?? Guid.NewGuid();
        return new Refund
        {
            Id = refundId,
            OrderId = orderId,
            Amount = 4.75m,
            Reason = RefundReasons.CustomerCancelled,
            Status = RefundStatus.Pending,
            IdempotencyKey = key ?? Refund.KeyFor(refundId),
            CreatedAt = DateTimeOffset.UtcNow,
        };
    }

    [Fact]
    public async Task Outgoing_emails_are_unique_per_order_kind_and_refund()
    {
        var ct = TestContext.Current.CancellationToken;
        var order = await NewEmailOrderAsync();
        var first = NewRefund(order);
        var second = NewRefund(order);

        await factory.WithDbAsync(async db =>
        {
            db.Refunds.AddRange(first, second);
            await db.SaveChangesAsync(ct);
            db.OutgoingEmails.Add(NewEmail(order, OutgoingEmailKind.Confirmation));
            var one = NewEmail(order, OutgoingEmailKind.Cancellation);
            one.RefundId = first.Id;
            var two = NewEmail(order, OutgoingEmailKind.Cancellation);
            two.RefundId = second.Id;
            db.OutgoingEmails.AddRange(one, two);
            await db.SaveChangesAsync(ct);
        });

        // A second confirmation (no refund on either) is a duplicate: NULLS NOT DISTINCT.
        await Assert.ThrowsAsync<DbUpdateException>(() => factory.WithDbAsync(async db =>
        {
            db.OutgoingEmails.Add(NewEmail(order, OutgoingEmailKind.Confirmation));
            await db.SaveChangesAsync(ct);
        }));

        // So is a second cancellation of the same refund.
        await Assert.ThrowsAsync<DbUpdateException>(() => factory.WithDbAsync(async db =>
        {
            var again = NewEmail(order, OutgoingEmailKind.Cancellation);
            again.RefundId = first.Id;
            db.OutgoingEmails.Add(again);
            await db.SaveChangesAsync(ct);
        }));
    }

    [Fact]
    public async Task Refund_keys_are_unique()
    {
        var ct = TestContext.Current.CancellationToken;
        var order = await NewEmailOrderAsync();
        var key = "refund-" + Guid.NewGuid();
        await factory.WithDbAsync(async db =>
        {
            db.Refunds.Add(NewRefund(order, key: key));
            await db.SaveChangesAsync(ct);
        });

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => factory.WithDbAsync(async db =>
        {
            db.Refunds.Add(NewRefund(order, key: key));
            await db.SaveChangesAsync(ct);
        }));
        Assert.True(PostgresErrors.IsUniqueViolation(ex));
    }

    [Fact]
    public async Task Backfill_creates_one_refund_record_per_refunding_or_refunded_order()
    {
        var ct = TestContext.Current.CancellationToken;
        const string previousMigration = "20261210093823_AddEmailKindAndCancellations";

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

            var closedAt = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
            var cancelled = await InsertLegacyOrderAsync(db, user, screening, 17.00m, "Refunded", "customer_cancelled", closedAt,
                [("D", 1, "Cancelled"), ("D", 2, "Cancelled")], ct);
            var cancellationEmail = Guid.NewGuid();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "OutgoingEmails" ("Id", "OrderId", "To", "Language", "Status", "Attempts", "NextAttemptAt", "CreatedAt", "Kind")
                VALUES ({cancellationEmail}, {cancelled}, 'a@example.com', 'en', 'Sent', 1, now(), now(), 'Cancellation');
                """, ct);
            var refunding = await InsertLegacyOrderAsync(db, user, screening, 17.00m, "Refunding", "screening_cancelled", null,
                [("D", 3, "Used"), ("D", 4, "Cancelled")], ct);
            var seatsTaken = await InsertLegacyOrderAsync(db, user, screening, 8.50m, "Refunded", "seats_taken", closedAt, [], ct);
            var paid = await InsertLegacyOrderAsync(db, user, screening, 8.50m, "Paid", null, null, [("D", 5, "Valid")], ct);

            await db.GetService<IMigrator>().MigrateAsync(null, ct);

            await using var read = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options);
            var refunds = await read.Refunds.AsNoTracking().ToListAsync(ct);
            Assert.Equal(3, refunds.Count);
            Assert.All(refunds, r => Assert.True(r.ClosesOrder));

            var byOrder = refunds.ToDictionary(r => r.OrderId);
            Assert.False(byOrder.ContainsKey(paid));
            foreach (var (orderId, amount, reason) in new[]
                     { (cancelled, 17.00m, "customer_cancelled"), (refunding, 17.00m, "screening_cancelled"), (seatsTaken, 8.50m, "seats_taken") })
            {
                var record = byOrder[orderId];
                Assert.Equal($"refund-{orderId}", record.IdempotencyKey);
                Assert.Equal(amount, record.Amount);
                Assert.Equal(reason, record.Reason);
            }

            Assert.Equal(RefundStatus.Refunded, byOrder[cancelled].Status);
            Assert.Equal(closedAt, byOrder[cancelled].CompletedAt);
            Assert.Equal(RefundStatus.Refunded, byOrder[seatsTaken].Status);
            Assert.Equal(closedAt, byOrder[seatsTaken].CompletedAt);
            Assert.Equal(RefundStatus.Pending, byOrder[refunding].Status);
            Assert.Null(byOrder[refunding].CompletedAt);

            var tickets = await read.Tickets.AsNoTracking().ToListAsync(ct);
            Assert.Equal(5, tickets.Count);
            foreach (var ticket in tickets.Where(t => t.OrderId == cancelled || t.OrderId == refunding))
            {
                Assert.Equal(byOrder[ticket.OrderId].Id, ticket.RefundId);
            }

            Assert.All(tickets.Where(t => t.OrderId == paid), t => Assert.Null(t.RefundId));
            var email = await read.OutgoingEmails.AsNoTracking().SingleAsync(e => e.Id == cancellationEmail, ct);
            Assert.Equal(byOrder[cancelled].Id, email.RefundId);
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

    /// <summary>An order and its tickets as they exist before the refund records (the previous migration's schema).</summary>
    private static async Task<Guid> InsertLegacyOrderAsync(
        AppDbContext db, Guid user, Guid screening, decimal amount, string status, string? reason, DateTimeOffset? closedAt,
        (string Row, int Number, string Status)[] tickets, CancellationToken ct)
    {
        var order = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "Orders" ("Id", "UserId", "ScreeningId", "HoldId", "Amount", "Discount", "Status", "Provider", "Language",
                "RefundReason", "CreatedAt", "PaidAt", "ClosedAt")
            VALUES ({order}, {user}, {screening}, {Guid.NewGuid()}, {amount}, 0, {status}, 'simulated', 'en',
                {reason}, now(), now(), {closedAt});
            """, ct);
        var general = DefaultTicketTypes.GeneralId;
        foreach (var (row, number, ticketStatus) in tickets)
        {
            var seat = HallLayout.SeatId(row, number);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "Tickets" ("Id", "OrderId", "ScreeningId", "SeatId", "Row", "Number", "TicketTypeId", "PaidPrice", "Status", "CreatedAt")
                VALUES ({Guid.NewGuid()}, {order}, {screening}, {seat}, {row}, {number}, {general}, 8.50, {ticketStatus}, now());
                """, ct);
        }

        return order;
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

    private async Task<(Order Order, Guid AdminId)> NewCounterOrderAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var adminId = await factory.WithDbAsync(db => db.Users.Select(u => u.Id).FirstAsync(ct));
        var movie = NewMovie();
        var screening = NewScreening(movie.Id, factory.NextSlot());
        await factory.WithDbAsync(async db =>
        {
            db.Movies.Add(movie);
            db.Screenings.Add(screening);
            await db.SaveChangesAsync(ct);
        });
        var order = new Order
        {
            Id = Guid.CreateVersion7(),
            UserId = null,
            SoldById = adminId,
            PaymentMethod = PaymentMethods.Cash,
            ScreeningId = screening.Id,
            HoldId = Guid.NewGuid(),
            Amount = 9.50m,
            Status = OrderStatus.Refunded,
            Provider = PaymentProviders.Counter,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        return (order, adminId);
    }

    private async Task AssertRefusedAsync(Order order)
    {
        var ct = TestContext.Current.CancellationToken;
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => factory.WithDbAsync(async db =>
        {
            db.Orders.Add(order);
            await db.SaveChangesAsync(ct);
        }));
        Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal(PostgresErrorCodes.CheckViolation, ((PostgresException)error.InnerException).SqlState);
    }

    [Fact]
    public async Task Orders_user_is_optional_and_counter_columns_exist()
    {
        var ct = TestContext.Current.CancellationToken;
        var (order, adminId) = await NewCounterOrderAsync();
        order.CustomerEmail = null;
        await factory.WithDbAsync(async db =>
        {
            db.Orders.Add(order);
            await db.SaveChangesAsync(ct);
        });

        var saved = await factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == order.Id, ct));

        Assert.Null(saved.UserId);
        Assert.Equal("counter", saved.Provider);
        Assert.Equal("cash", saved.PaymentMethod);
        Assert.Equal(adminId, saved.SoldById);
        Assert.Null(saved.CustomerEmail);
        Assert.True(saved.IsCounter);
    }

    [Fact]
    public async Task Counter_orders_need_a_seller_and_a_method()
    {
        var (noSeller, _) = await NewCounterOrderAsync();
        noSeller.SoldById = null;
        await AssertRefusedAsync(noSeller);

        var (noMethod, _) = await NewCounterOrderAsync();
        noMethod.PaymentMethod = null;
        await AssertRefusedAsync(noMethod);

        var (badMethod, _) = await NewCounterOrderAsync();
        badMethod.PaymentMethod = "bitcoin";
        await AssertRefusedAsync(badMethod);

        var (online, _) = await NewCounterOrderAsync();
        online.Provider = PaymentProviders.Simulated;
        online.PaymentMethod = null;
        online.SoldById = null;
        await AssertRefusedAsync(online);
    }
}
