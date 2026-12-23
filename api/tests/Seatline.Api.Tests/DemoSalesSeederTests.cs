using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Door;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>
/// Each test runs against a brand-new database (a host of its own on the shared Testcontainers server, so the demo
/// accounts exist and nothing else does) with a fake clock in 2041 and the demo week the catalog seeder creates.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DemoSalesSeederTests(SeatlineApiFactory factory) : IAsyncLifetime
{
    private static readonly Dictionary<Guid, int> Capacity = DemoHalls.All.ToDictionary(h => h.Id, h => h.Plan.Capacity);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ScreeningOptions Options = new();
    private static readonly TimeZoneInfo Madrid = TimeZoneInfo.FindSystemTimeZoneById(Options.TimeZone);

    /// <summary>Wednesday 12 June 2041, 12:00 in Madrid: the window holds a past and an upcoming weekend.</summary>
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2041-06-12T10:00:00Z");

    private readonly string _database = $"sales_{Guid.NewGuid():N}";
    private readonly FakeTimeProvider _clock = new(Now);
    private WebApplicationFactory<Program> _host = null!;
    private AsyncServiceScope _scope;
    private AppDbContext _db = null!;
    private UserManager<AppUser> _users = null!;

    public async ValueTask InitializeAsync()
    {
        var admin = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Pooling = false };
        await using (var connection = new NpgsqlConnection(admin.ConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{_database}\"", connection);
            await command.ExecuteNonQueryAsync(Ct);
        }

        var fresh = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Database = _database };
        _host = factory.WithWebHostBuilder(builder =>
            builder.UseSetting("ConnectionStrings:Default", fresh.ConnectionString));
        _scope = _host.Services.CreateAsyncScope(); // starts the host: migrations and demo accounts
        _db = _scope.ServiceProvider.GetRequiredService<AppDbContext>();
        _users = _scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

        await DemoCatalogSeeder.SeedAsync(_db, _clock, Options, Ct);
        _db.ChangeTracker.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _host.DisposeAsync();
    }

    private Task<int> SeedAsync() => DemoSalesSeeder.SeedAsync(
        _db,
        _users,
        _scope.ServiceProvider.GetRequiredService<TicketDocuments>(),
        _scope.ServiceProvider.GetRequiredService<TicketEmailComposer>(),
        _clock,
        Options,
        Ct);

    private async Task<HttpClient> ClientAsAsync(string email)
    {
        using var anonymous = _host.CreateClient();
        var login = await anonymous.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(email, SeatlineApiFactory.DemoPassword), Ct);
        login.EnsureSuccessStatusCode();
        var auth = (await login.Content.ReadFromJsonAsync<AuthResponse>(Ct))!;
        var client = _host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return client;
    }

    private Task<List<Screening>> ScreeningsAsync() =>
        _db.Screenings.AsNoTracking().OrderBy(s => s.StartsAt).ToListAsync(Ct);

    private async Task<Dictionary<Guid, int>> SoldPerScreeningAsync() =>
        await _db.SeatReservations.AsNoTracking()
            .Where(r => r.Status == ReservationStatus.Sold)
            .GroupBy(r => r.ScreeningId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, Ct);

    private async Task<Guid> UserIdAsync(string email) => (await _users.FindByEmailAsync(email))!.Id;

    private async Task<Guid> NewCustomerAsync()
    {
        var email = $"real-{Guid.NewGuid():N}@test.seatline.dev";
        var user = new AppUser { UserName = email, Email = email, DisplayName = "Real customer", CreatedAt = Now };
        Assert.True((await _users.CreateAsync(user, SeatlineApiFactory.DemoPassword)).Succeeded);
        return user.Id;
    }

    [Fact]
    public async Task Fills_each_seeded_screening_within_its_target()
    {
        var filled = await SeedAsync();

        var screenings = await ScreeningsAsync();
        Assert.NotEmpty(screenings);
        Assert.Equal(screenings.Count, filled);
        var sold = await SoldPerScreeningAsync();
        foreach (var screening in screenings)
        {
            var count = sold.GetValueOrDefault(screening.Id);
            var capacity = Capacity[screening.AuditoriumId];
            var target = (int)Math.Round(DemoSalesSeeder.TargetFill(screening.Id, screening.StartsAt, Madrid) * capacity);
            Assert.InRange(count, (int)(0.15 * capacity), (int)(0.85 * capacity));
            Assert.InRange(count, target - 4, target + 4);
        }

        // Realistic groups (DemoHallTests looks at where they sit).
        var orders = await _db.Orders.AsNoTracking().Include(o => o.Seats).ToListAsync(Ct);
        Assert.All(orders, o => Assert.InRange(o.Seats.Count, 1, 4));
    }

    [Fact]
    public async Task Evening_and_weekend_targets_are_higher()
    {
        var screenings = await ScreeningsAsync();
        var targets = screenings.Select(s =>
        {
            var local = TimeZoneInfo.ConvertTime(s.StartsAt, Madrid);
            return (local, Target: DemoSalesSeeder.TargetFill(s.Id, s.StartsAt, Madrid));
        }).ToList();

        var busy = targets
            .Where(t => t.local.Hour >= 21
                || t.local.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday or DayOfWeek.Sunday)
            .Select(t => t.Target)
            .ToList();
        var quiet = targets
            .Where(t => t.local.Hour == 16
                && t.local.DayOfWeek is not (DayOfWeek.Friday or DayOfWeek.Saturday or DayOfWeek.Sunday))
            .Select(t => t.Target)
            .ToList();
        Assert.NotEmpty(busy);
        Assert.NotEmpty(quiet);
        Assert.True(busy.Average() > quiet.Average(), $"busy {busy.Average():P0} vs quiet {quiet.Average():P0}");

        // Deterministic per screening and always within 15-85 %.
        foreach (var (s, t) in screenings.Zip(targets))
        {
            Assert.Equal(t.Target, DemoSalesSeeder.TargetFill(s.Id, s.StartsAt, Madrid));
        }

        for (var i = 0; i < 500; i++)
        {
            var start = Now.AddMinutes(37 * i);
            Assert.InRange(DemoSalesSeeder.TargetFill(Guid.NewGuid(), start, Madrid), 0.15, 0.85);
        }
    }

    [Fact]
    public async Task Seeding_twice_changes_nothing()
    {
        Assert.True(await SeedAsync() > 0);
        var before = await CountsAsync();

        Assert.Equal(0, await SeedAsync());

        Assert.Equal(before, await CountsAsync());
    }

    private async Task<(int Orders, int OrderSeats, int Reservations, int Tickets, int Users)> CountsAsync() => (
        await _db.Orders.CountAsync(Ct),
        await _db.OrderSeats.CountAsync(Ct),
        await _db.SeatReservations.CountAsync(Ct),
        await _db.Tickets.CountAsync(Ct),
        await _db.Users.CountAsync(Ct));

    [Fact]
    public async Task Skips_screenings_with_real_orders_or_live_holds()
    {
        var upcoming = (await ScreeningsAsync())
            .Where(s => s.StartsAt > Now && s.AuditoriumId == HallLayout.AuditoriumId).ToList();
        var held = upcoming[0];
        var ordered = upcoming[1];
        var customer = await NewCustomerAsync();
        var seat = HallLayout.SeatId("F", 10);
        _db.SeatReservations.Add(new SeatReservation
        {
            Id = Guid.NewGuid(),
            ScreeningId = held.Id,
            SeatId = seat,
            UserId = customer,
            HoldId = Guid.NewGuid(),
            Status = ReservationStatus.Held,
            ExpiresAt = Now.AddMinutes(10),
            CreatedAt = Now,
        });
        _db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            UserId = customer,
            ScreeningId = ordered.Id,
            HoldId = Guid.NewGuid(),
            Amount = ordered.Price,
            Status = OrderStatus.Pending,
            Provider = PaymentProviders.Simulated,
            CreatedAt = Now,
            Seats = [new OrderSeat
            {
                SeatId = seat,
                Row = "F",
                Number = 10,
                TicketTypeId = DefaultTicketTypes.GeneralId,
                ListPrice = ordered.Price,
                PaidPrice = ordered.Price,
            }],
        });
        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();

        var filled = await SeedAsync();

        Assert.Equal((await ScreeningsAsync()).Count - 2, filled);
        Assert.Equal(1, await _db.SeatReservations.CountAsync(r => r.ScreeningId == held.Id, Ct));
        Assert.Equal(0, await _db.Orders.CountAsync(o => o.ScreeningId == held.Id, Ct));
        Assert.Equal(1, await _db.Orders.CountAsync(o => o.ScreeningId == ordered.Id, Ct));
        Assert.Equal(0, await _db.SeatReservations.CountAsync(r => r.ScreeningId == ordered.Id, Ct));
        Assert.Equal(0, await _db.Tickets.CountAsync(t => t.ScreeningId == held.Id || t.ScreeningId == ordered.Id, Ct));
    }

    [Fact]
    public async Task Seeds_reduced_tickets_and_coupon_orders_deterministically()
    {
        await SeedAsync();

        var tickets = await _db.Tickets.AsNoTracking().ToListAsync(Ct);
        var reduced = tickets.Count(t => t.TicketTypeId == DefaultTicketTypes.ReducedId);
        Assert.InRange(reduced, tickets.Count / 10, tickets.Count * 3 / 10);
        Assert.All(tickets, t => Assert.Contains(t.TicketTypeId, new[] { DefaultTicketTypes.GeneralId, DefaultTicketTypes.ReducedId }));

        var coupon = await _db.Coupons.AsNoTracking().SingleAsync(c => c.Code == DemoCatalogSeeder.DemoCouponCode, Ct);
        var withCoupon = await _db.Orders.AsNoTracking().Where(o => o.CouponId == coupon.Id).ToListAsync(Ct);
        Assert.NotEmpty(withCoupon);
        Assert.All(withCoupon, o => Assert.True(o.Discount > 0m));
        Assert.True(withCoupon.Count <= coupon.MaxUses);
        Assert.Equal(withCoupon.Count, withCoupon.Select(o => o.UserId).Distinct().Count());
        Assert.All(
            await _db.Orders.AsNoTracking().Where(o => o.CouponId == null).ToListAsync(Ct),
            o => Assert.Equal(0m, o.Discount));

        var before = await _db.Orders.AsNoTracking().OrderBy(o => o.Id).Select(o => new { o.Id, o.Amount, o.CouponId }).ToListAsync(Ct);
        Assert.Equal(0, await SeedAsync());
        var after = await _db.Orders.AsNoTracking().OrderBy(o => o.Id).Select(o => new { o.Id, o.Amount, o.CouponId }).ToListAsync(Ct);
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Seeded_orders_get_no_coupon_when_the_demo_coupon_is_missing()
    {
        _db.Coupons.RemoveRange(await _db.Coupons.ToListAsync(Ct));
        await _db.SaveChangesAsync(Ct);

        await SeedAsync();

        Assert.NotEmpty(await _db.Orders.AsNoTracking().ToListAsync(Ct));
        Assert.Empty(await _db.Orders.AsNoTracking().Where(o => o.CouponId != null).ToListAsync(Ct));
    }

    [Fact]
    public async Task Seeded_rows_match_a_real_purchase()
    {
        await SeedAsync();

        var orders = await _db.Orders.AsNoTracking().Include(o => o.Seats).ToListAsync(Ct);
        var reservations = (await _db.SeatReservations.AsNoTracking().ToListAsync(Ct)).ToLookup(r => r.HoldId);
        var tickets = (await _db.Tickets.AsNoTracking().ToListAsync(Ct)).ToLookup(t => t.OrderId);
        Assert.NotEmpty(orders);
        var hallOf = (await ScreeningsAsync()).ToDictionary(s => s.Id, s => s.AuditoriumId);
        var hallSeats = DemoHalls.All.SelectMany(h => h.Seats).ToDictionary(s => (s.AuditoriumId, s.Row, s.Number), s => s.Id);

        foreach (var order in orders.Where(o => o.Status == OrderStatus.Paid))
        {
            Assert.Equal(
                order.SoldById is null ? PaymentProviders.Simulated : PaymentProviders.Counter, order.Provider);
            Assert.NotNull(order.PaidAt);
            Assert.True(order.CreatedAt <= order.PaidAt);
            Assert.True(order.PaidAt <= Now);
            Assert.StartsWith(DemoSalesSeeder.PaymentIdPrefix, order.ProviderPaymentId);
            Assert.Equal(order.Seats.Sum(x => x.PaidPrice), order.Amount);
            Assert.Equal(order.Seats.Sum(x => x.ListPrice) - order.Discount, order.Amount);
            Assert.Contains(order.Language, new[] { OrderLanguages.English, OrderLanguages.Spanish });

            var held = reservations[order.HoldId].ToList();
            var issued = tickets[order.Id].ToList();
            Assert.Equal(order.Seats.Count, issued.Count);
            // A partly cancelled order keeps no reservation for its cancelled seat (the dedicated test covers it).
            var gone = issued.Where(t => t.Status == TicketStatus.Cancelled).Select(t => t.SeatId).ToHashSet();
            Assert.Equal(order.Seats.Count - gone.Count, held.Count);
            foreach (var seat in order.Seats)
            {
                Assert.Equal(hallSeats[(hallOf[order.ScreeningId], seat.Row, seat.Number)], seat.SeatId);

                if (gone.Contains(seat.SeatId))
                {
                    Assert.DoesNotContain(held, r => r.SeatId == seat.SeatId);
                    continue;
                }

                var reservation = Assert.Single(held, r => r.SeatId == seat.SeatId);
                Assert.Equal(ReservationStatus.Sold, reservation.Status);
                Assert.Null(reservation.ExpiresAt);
                Assert.Equal(order.UserId ?? order.SoldById, reservation.UserId); // a counter hold is the seller's
                Assert.Equal(order.ScreeningId, reservation.ScreeningId);

                var ticket = Assert.Single(issued, t => t.SeatId == seat.SeatId);
                Assert.Contains(ticket.Status, new[] { TicketStatus.Valid, TicketStatus.Used });
                Assert.Equal(order.ScreeningId, ticket.ScreeningId);
                Assert.Equal((seat.Row, seat.Number), (ticket.Row, ticket.Number));
            }
        }
    }

    [Fact]
    public async Task Seeds_customer_cancelled_orders()
    {
        await SeedAsync();

        var cancelled = await _db.Orders.AsNoTracking().Include(o => o.Seats)
            .Where(o => o.Status == OrderStatus.Refunded).ToListAsync(Ct);
        Assert.Equal(3, cancelled.Count);
        var upcomingIds = (await ScreeningsAsync()).Where(s => s.StartsAt > Now).Select(s => s.Id).ToHashSet();
        foreach (var order in cancelled)
        {
            Assert.Equal(RefundReasons.CustomerCancelled, order.RefundReason);
            Assert.NotNull(order.ClosedAt);
            Assert.True(order.ClosedAt >= order.PaidAt && order.ClosedAt <= Now);
            Assert.Contains(order.ScreeningId, upcomingIds);

            var tickets = await _db.Tickets.AsNoTracking().Where(t => t.OrderId == order.Id).ToListAsync(Ct);
            Assert.Equal(order.Seats.Count, tickets.Count);
            Assert.All(tickets, t => Assert.Equal(TicketStatus.Cancelled, t.Status));
            Assert.Equal(0, await _db.SeatReservations.CountAsync(r => r.HoldId == order.HoldId, Ct));

            var record = Assert.Single(await _db.Refunds.AsNoTracking().Where(r => r.OrderId == order.Id).ToListAsync(Ct));
            Assert.Equal(order.Amount, record.Amount);
            Assert.Equal(RefundReasons.CustomerCancelled, record.Reason);
            Assert.Equal(RefundStatus.Refunded, record.Status);
            Assert.Equal(order.ClosedAt, record.CompletedAt);
            Assert.True(record.ClosesOrder);
            Assert.Equal(Refund.KeyFor(record.Id), record.IdempotencyKey);
            Assert.All(tickets, t => Assert.Equal(record.Id, t.RefundId));

            var emails = await _db.OutgoingEmails.AsNoTracking().Where(e => e.OrderId == order.Id).ToListAsync(Ct);
            Assert.Equal(2, emails.Count);
            Assert.Equal(OutgoingEmailStatus.NotSent, Assert.Single(emails, e => e.Kind == OutgoingEmailKind.Confirmation).Status);
            var cancellation = Assert.Single(emails, e => e.Kind == OutgoingEmailKind.Cancellation);
            Assert.Equal(OutgoingEmailStatus.NotSent, cancellation.Status);
            Assert.False(string.IsNullOrEmpty(cancellation.Subject));
            Assert.Equal(record.Id, cancellation.RefundId);
        }

        // Their seats are free again, and reseeding adds nothing.
        var before = await CountsAsync();
        Assert.Equal(0, await SeedAsync());
        Assert.Equal(before, await CountsAsync());
        Assert.Equal(3, await _db.Orders.CountAsync(o => o.Status == OrderStatus.Refunded, Ct));
    }

    [Fact]
    public async Task Seeds_one_partly_cancelled_order()
    {
        await SeedAsync();

        var upcomingIds = (await ScreeningsAsync()).Where(s => s.StartsAt > Now).Select(s => s.Id).ToHashSet();
        var order = await _db.Orders.AsNoTracking().Include(o => o.Seats).SingleAsync(
            o => o.Status == OrderStatus.Paid
                && _db.Refunds.Any(r => r.OrderId == o.Id && !r.ClosesOrder), Ct);
        Assert.Contains(order.ScreeningId, upcomingIds);
        Assert.Null(order.RefundReason);
        Assert.Null(order.ClosedAt);

        var record = Assert.Single(await _db.Refunds.AsNoTracking().Where(r => r.OrderId == order.Id).ToListAsync(Ct));
        Assert.Equal(RefundReasons.CustomerCancelled, record.Reason);
        Assert.Equal(RefundStatus.Refunded, record.Status);
        Assert.False(record.ClosesOrder);
        Assert.Equal(Refund.KeyFor(record.Id), record.IdempotencyKey);
        Assert.NotNull(record.CompletedAt);
        Assert.True(record.CompletedAt <= Now);

        var tickets = await _db.Tickets.AsNoTracking().Where(t => t.OrderId == order.Id).ToListAsync(Ct);
        var cancelled = Assert.Single(tickets, t => t.Status == TicketStatus.Cancelled);
        Assert.Equal(record.Id, cancelled.RefundId);
        Assert.Equal(cancelled.PaidPrice, record.Amount);
        Assert.Contains(tickets, t => t.Status == TicketStatus.Valid);
        Assert.All(tickets.Where(t => t.Status != TicketStatus.Cancelled), t => Assert.Null(t.RefundId));

        var reservations = await _db.SeatReservations.AsNoTracking().Where(r => r.HoldId == order.HoldId).ToListAsync(Ct);
        Assert.DoesNotContain(reservations, r => r.SeatId == cancelled.SeatId);
        Assert.Equal(tickets.Count - 1, reservations.Count);
        Assert.All(reservations, r => Assert.Equal(ReservationStatus.Sold, r.Status));

        var email = Assert.Single(await _db.OutgoingEmails.AsNoTracking().Where(e => e.OrderId == order.Id).ToListAsync(Ct));
        Assert.Equal(OutgoingEmailKind.Cancellation, email.Kind);
        Assert.Equal(OutgoingEmailStatus.NotSent, email.Status);
        Assert.Equal(record.Id, email.RefundId);

        // Reseeding adds nothing.
        var before = await CountsAsync();
        Assert.Equal(0, await SeedAsync());
        Assert.Equal(before, await CountsAsync());
        Assert.Equal(1, await _db.Refunds.CountAsync(r => !r.ClosesOrder, Ct));
    }

    [Fact]
    public async Task Seeds_four_counter_orders_in_one_upcoming_screening()
    {
        await SeedAsync();

        var adminId = await UserIdAsync("admin@seatline.dev");
        var orders = await _db.Orders.AsNoTracking().Include(o => o.Seats)
            .Where(o => o.Provider == PaymentProviders.Counter).ToListAsync(Ct);
        Assert.Equal(DemoSalesSeeder.CounterOrders, orders.Count);
        Assert.Equal(["card", "card", "cash", "cash"], orders.Select(o => o.PaymentMethod).Order());
        Assert.Equal(2, orders.Count(o => o.CustomerEmail is not null));
        Assert.Equal(1, orders.Count(o => o.PaymentMethod == PaymentMethods.Cash && o.CustomerEmail is not null));
        Assert.Equal(1, orders.Count(o => o.PaymentMethod == PaymentMethods.Card && o.CustomerEmail is not null));
        Assert.All(orders, o =>
        {
            Assert.Null(o.UserId);
            Assert.Equal(adminId, o.SoldById);
            Assert.Equal(OrderStatus.Paid, o.Status);
            Assert.NotNull(o.PaidAt);
            Assert.Equal(o.Seats.Sum(s => s.PaidPrice), o.Amount);
        });

        var screeningId = Assert.Single(orders.Select(o => o.ScreeningId).Distinct());
        Assert.True((await _db.Screenings.AsNoTracking().SingleAsync(s => s.Id == screeningId, Ct)).StartsAt > Now);

        var orderIds = orders.Select(o => o.Id).ToList();
        var tickets = await _db.Tickets.AsNoTracking().Where(t => orderIds.Contains(t.OrderId)).ToListAsync(Ct);
        Assert.Equal(orders.Sum(o => o.Seats.Count), tickets.Count);
        Assert.All(tickets, t => Assert.Equal(TicketStatus.Valid, t.Status));
        var reservations = await _db.SeatReservations.AsNoTracking()
            .Where(r => orders.Select(o => o.HoldId).Contains(r.HoldId)).ToListAsync(Ct);
        Assert.Equal(tickets.Count, reservations.Count);
        Assert.All(reservations, r => Assert.Equal(ReservationStatus.Sold, r.Status));

        // They count in the box office figures as counter sales.
        using var admin = await ClientAsAsync("admin@seatline.dev");
        var startsAt = (await _db.Screenings.AsNoTracking().SingleAsync(s => s.Id == screeningId, Ct)).StartsAt;
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(startsAt, Madrid).DateTime);
        var day = (await admin.GetFromJsonAsync<Seatline.Api.Sales.DaySalesDto>($"/api/admin/sales?date={date:yyyy-MM-dd}", Ct))!;
        Assert.Equal(tickets.Count, day.CounterTicketsSold);
        Assert.Equal(orders.Sum(o => o.Amount), day.CounterRevenue);

        // Reseeding adds nothing.
        var before = await CountsAsync();
        Assert.Equal(0, await SeedAsync());
        Assert.Equal(before, await CountsAsync());
        Assert.Equal(DemoSalesSeeder.CounterOrders, await _db.Orders.CountAsync(o => o.Provider == PaymentProviders.Counter, Ct));
    }

    [Fact]
    public async Task Buyers_are_hidden_audience_accounts_or_the_demo_customer()
    {
        await SeedAsync();

        var audience = new List<Guid>();
        for (var n = 1; n <= DemoSalesSeeder.AudienceCount; n++)
        {
            var user = await _users.FindByEmailAsync(DemoSalesSeeder.AudienceEmail(n));
            Assert.NotNull(user);
            Assert.EndsWith("@seatline.invalid", user.Email);
            Assert.True(await _users.IsInRoleAsync(user, Roles.Customer));
            Assert.False(await _users.CheckPasswordAsync(user, SeatlineApiFactory.DemoPassword));
            audience.Add(user.Id);
        }

        Assert.Equal(12, DemoSalesSeeder.AudienceCount);
        Assert.Equal("audience-3@seatline.invalid", DemoSalesSeeder.AudienceEmail(3));
        var customer = await UserIdAsync("customer@seatline.dev");
        var buyers = await _db.Orders.Where(o => o.UserId != null).Select(o => o.UserId).Distinct().ToListAsync(Ct);
        Assert.All(buyers, b => Assert.True(audience.Contains(b!.Value) || b == customer));
        Assert.True(buyers.Count > DemoSalesSeeder.AudienceCount / 2);
    }

    [Fact]
    public async Task Past_screenings_have_mostly_used_tickets()
    {
        await SeedAsync();

        var validator = await UserIdAsync("validator@seatline.dev");
        var screenings = await ScreeningsAsync();
        var tickets = (await _db.Tickets.AsNoTracking().ToListAsync(Ct)).ToLookup(t => t.ScreeningId);
        var past = screenings.Where(s => s.StartsAt < Now).ToList();
        Assert.NotEmpty(past);

        foreach (var screening in past)
        {
            var all = tickets[screening.Id].ToList();
            var used = all.Where(t => t.Status == TicketStatus.Used).ToList();
            Assert.True(used.Count >= 0.7 * all.Count, $"{used.Count} of {all.Count} used");
            Assert.All(used, t =>
            {
                Assert.InRange(t.UsedAt!.Value, screening.StartsAt.AddMinutes(-45), screening.StartsAt.AddMinutes(15));
                Assert.Equal(validator, t.UsedByUserId);
            });
        }

        // A few never showed up.
        Assert.Contains(past.SelectMany(s => tickets[s.Id]), t => t.Status == TicketStatus.Valid);

        // Nobody is inside a screening that has not started.
        Assert.All(
            screenings.Where(s => s.StartsAt > Now).SelectMany(s => tickets[s.Id]),
            t => Assert.Contains(t.Status, new[] { TicketStatus.Valid, TicketStatus.Cancelled }));
    }

    [Fact]
    public async Task Tickets_of_screenings_that_have_started_since_are_used_on_the_next_run()
    {
        await SeedAsync();
        var upcoming = (await ScreeningsAsync()).Where(s => s.StartsAt > Now).ToList();
        var soon = upcoming.First(
            s => s.StartsAt > Now.AddHours(30) && s.AuditoriumId == HallLayout.AuditoriumId);
        var realOrder = await AddRealOrderAsync(soon);
        var before = (await _db.Tickets.AsNoTracking().ToListAsync(Ct)).ToDictionary(t => t.Id);
        Assert.All(
            before.Values.Where(t => t.Status != TicketStatus.Cancelled && upcoming.Any(s => s.Id == t.ScreeningId)),
            t => Assert.Equal(TicketStatus.Valid, t.Status));

        _clock.Advance(TimeSpan.FromDays(2));
        Assert.Equal(0, await SeedAsync());

        var validator = await UserIdAsync("validator@seatline.dev");
        var after = (await _db.Tickets.AsNoTracking().ToListAsync(Ct)).ToLookup(t => t.ScreeningId);
        var now = _clock.GetUtcNow();
        var passed = upcoming.Where(s => s.StartsAt <= now).ToList();
        var ahead = upcoming.Where(s => s.StartsAt > now).ToList();
        Assert.NotEmpty(passed);
        Assert.NotEmpty(ahead);

        var passedTickets = passed.SelectMany(s => after[s.Id])
            .Where(t => t.OrderId != realOrder && t.Status != TicketStatus.Cancelled).ToList();
        var used = passedTickets.Where(t => t.Status == TicketStatus.Used).ToList();
        Assert.True(used.Count >= 0.8 * passedTickets.Count, $"{used.Count} of {passedTickets.Count} used");
        Assert.True(used.Count < passedTickets.Count, "a few groups never show up");
        foreach (var ticket in used)
        {
            var start = passed.Single(s => s.Id == ticket.ScreeningId).StartsAt;
            Assert.InRange(ticket.UsedAt!.Value, start.AddMinutes(-45), start.AddMinutes(15));
            Assert.Equal(validator, ticket.UsedByUserId);
        }

        // The customer's upcoming order was one of them.
        Assert.All(
            ahead.SelectMany(s => after[s.Id]).Where(t => t.Status != TicketStatus.Cancelled),
            t => Assert.Equal(TicketStatus.Valid, t.Status));
        // A real purchase is never touched, nor is any ticket that was already used.
        var real = await _db.Tickets.AsNoTracking().SingleAsync(t => t.OrderId == realOrder, Ct);
        Assert.Equal(TicketStatus.Valid, real.Status);
        Assert.Null(real.UsedAt);
        Assert.All(
            before.Values.Where(t => t.Status == TicketStatus.Used),
            t => Assert.Equal(t.UsedAt, after[t.ScreeningId].Single(a => a.Id == t.Id).UsedAt));

        // A second run changes nothing.
        var snapshot = (await _db.Tickets.AsNoTracking().ToListAsync(Ct)).ToDictionary(t => t.Id, t => (t.Status, t.UsedAt));
        Assert.Equal(0, await SeedAsync());
        var again = (await _db.Tickets.AsNoTracking().ToListAsync(Ct)).ToDictionary(t => t.Id, t => (t.Status, t.UsedAt));
        Assert.Equal(snapshot, again);
    }

    [Fact]
    public async Task Customer_upcoming_order_is_used_once_its_screening_has_started()
    {
        await SeedAsync();
        var customer = await UserIdAsync("customer@seatline.dev");
        var order = await _db.Orders.AsNoTracking()
            .Where(o => o.UserId == customer)
            .Join(_db.Screenings, o => o.ScreeningId, s => s.Id, (o, s) => new { o.Id, s.StartsAt })
            .SingleAsync(o => o.StartsAt > Now, Ct);

        _clock.SetUtcNow(order.StartsAt.AddHours(1));
        await SeedAsync();

        var tickets = await _db.Tickets.AsNoTracking().Where(t => t.OrderId == order.Id).ToListAsync(Ct);
        Assert.NotEmpty(tickets);
        Assert.All(tickets, t => Assert.Equal(TicketStatus.Used, t.Status));
    }

    /// <summary>A paid order bought through the app (not seeded) with one Valid ticket, on a seat the seeder left free.</summary>
    private async Task<Guid> AddRealOrderAsync(Screening screening)
    {
        var taken = (await _db.Tickets.Where(t => t.ScreeningId == screening.Id).Select(t => t.SeatId).ToListAsync(Ct)).ToHashSet();
        var number = HallLayout.Seats().First(s => s.Row == "A" && !taken.Contains(s.Id)).Number;
        var userId = await NewCustomerAsync();
        var order = new Order
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ScreeningId = screening.Id,
            HoldId = Guid.NewGuid(),
            Amount = screening.Price,
            Status = OrderStatus.Paid,
            Provider = PaymentProviders.Simulated,
            ProviderPaymentId = "sim_pay_real",
            CreatedAt = Now,
            PaidAt = Now,
            Seats = [new OrderSeat
            {
                SeatId = HallLayout.SeatId("A", number),
                Row = "A",
                Number = number,
                TicketTypeId = DefaultTicketTypes.GeneralId,
                ListPrice = screening.Price,
                PaidPrice = screening.Price,
            }],
        };
        _db.Orders.Add(order);
        _db.Tickets.AddRange(Ticket.IssueFor(order, Now));
        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();
        return order.Id;
    }

    [Fact]
    public async Task Never_enqueues_ticket_emails()
    {
        await SeedAsync();

        // Nothing for the sender to deliver: only customer@'s two orders and the cancelled ones get NotSent rows,
        // for the in-app viewer (customer@'s one each, the cancelled ones a confirmation and a cancellation).
        var customer = await UserIdAsync("customer@seatline.dev");
        var emails = await _db.OutgoingEmails.AsNoTracking().ToListAsync(Ct);
        Assert.Equal(2 + 2 * DemoSalesSeeder.CancelledOrders + DemoSalesSeeder.PartlyCancelledOrders, emails.Count);
        Assert.All(emails, e => Assert.Equal(OutgoingEmailStatus.NotSent, e.Status));
        var emailed = await _db.Orders.Where(o => o.UserId == customer || o.Status == OrderStatus.Refunded
                || _db.Refunds.Any(r => r.OrderId == o.Id && !r.ClosesOrder))
            .Select(o => o.Id).ToListAsync(Ct);
        Assert.Equal(emailed.Order(), emails.Select(e => e.OrderId).Distinct().Order());
    }

    [Fact]
    public async Task Customer_sees_the_demo_email_and_its_codes_open_the_door()
    {
        await SeedAsync();

        var customer = await UserIdAsync("customer@seatline.dev");
        var upcoming = await _db.Orders.AsNoTracking()
            .Where(o => o.UserId == customer)
            .Join(_db.Screenings, o => o.ScreeningId, s => s.Id, (o, s) => new { o.Id, o.ScreeningId, s.StartsAt })
            .SingleAsync(o => o.StartsAt > Now, Ct);

        using var client = await ClientAsAsync("customer@seatline.dev");
        var response = await client.GetAsync($"/api/orders/{upcoming.Id}/email", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var email = (await response.Content.ReadFromJsonAsync<OrderEmailDto>(Ct))!;
        Assert.Equal(nameof(OutgoingEmailStatus.NotSent), email.Status);
        Assert.Equal("customer@seatline.dev", email.To);
        Assert.Contains("data:image/png;base64,", email.Html);

        // The codes the email, PDF and QR carry are accepted at the door.
        var document = (await _scope.ServiceProvider.GetRequiredService<TicketDocuments>().LoadAsync(upcoming.Id, Ct))!;
        using var door = await ClientAsAsync("validator@seatline.dev");
        foreach (var line in document.Tickets)
        {
            var scan = await door.PostAsJsonAsync(
                "/api/door/validate", new ValidateTicketRequest(upcoming.ScreeningId, line.Code), Ct);
            Assert.Equal(HttpStatusCode.OK, scan.StatusCode);
            var verdict = (await scan.Content.ReadFromJsonAsync<TicketVerdictDto>(Ct))!;
            Assert.Equal(TicketVerdicts.Valid, verdict.Result);
        }
    }

    [Fact]
    public async Task Ticket_backfill_leaves_seeded_orders_alone()
    {
        await SeedAsync();

        // The backfill runs on every start before the seeders: it must not give seeded orders an email row.
        var backfill = _scope.ServiceProvider.GetRequiredService<TicketBackfill>();
        var result = await backfill.RunAsync(Ct);

        Assert.Equal(new BackfillResult(0, 0), result);
        // customer@'s two, the cancelled orders' pairs and the partly cancelled one's notice, all written by the seeder
        Assert.Equal(2 + 2 * DemoSalesSeeder.CancelledOrders + DemoSalesSeeder.PartlyCancelledOrders, await _db.OutgoingEmails.CountAsync(Ct));
    }

    [Fact]
    public async Task Customer_gets_one_upcoming_and_one_past_order()
    {
        await SeedAsync();
        await SeedAsync();

        var customer = await UserIdAsync("customer@seatline.dev");
        var orders = await _db.Orders.AsNoTracking()
            .Where(o => o.UserId == customer)
            .Join(_db.Screenings, o => o.ScreeningId, s => s.Id, (o, s) => new { o.Id, s.StartsAt })
            .ToListAsync(Ct);
        Assert.Equal(2, orders.Count);
        var upcoming = Assert.Single(orders, o => o.StartsAt > Now);
        var past = Assert.Single(orders, o => o.StartsAt < Now);

        var upcomingTickets = await _db.Tickets.Where(t => t.OrderId == upcoming.Id).ToListAsync(Ct);
        Assert.NotEmpty(upcomingTickets);
        Assert.All(upcomingTickets, t => Assert.Equal(TicketStatus.Valid, t.Status));
        var pastTickets = await _db.Tickets.Where(t => t.OrderId == past.Id).ToListAsync(Ct);
        Assert.NotEmpty(pastTickets);
        Assert.All(pastTickets, t => Assert.Equal(TicketStatus.Used, t.Status));
    }

    [Fact]
    public async Task Upcoming_screenings_keep_free_seats()
    {
        await SeedAsync();

        var sold = await SoldPerScreeningAsync();
        foreach (var screening in (await ScreeningsAsync()).Where(s => s.StartsAt > Now))
        {
            var capacity = Capacity[screening.AuditoriumId];
            Assert.True(
                capacity - sold.GetValueOrDefault(screening.Id) >= DemoSalesSeeder.FreeSeatsUpcoming(capacity));
        }
    }
}
