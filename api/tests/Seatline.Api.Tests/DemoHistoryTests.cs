using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>
/// The sixteen weeks of past sales behind the admin Overview. Each test runs against a brand-new database with a fake
/// clock in 2041 (Wednesday 12 June, 12:00 in Madrid): the demo fortnight is seeded first, then the history.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DemoHistoryTests(SeatlineApiFactory factory) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ScreeningOptions Options = new();
    private static readonly TimeZoneInfo Madrid = TimeZoneInfo.FindSystemTimeZoneById(Options.TimeZone);
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2041-06-12T10:00:00Z");
    private static readonly DateOnly Today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Now, Madrid).DateTime);

    private static readonly DateTimeOffset HistoryStart =
        MidnightUtc(Today.AddDays(-7 * DemoCatalogSeeder.HistoryWeeks));

    private static readonly DateTimeOffset FortnightStart =
        MidnightUtc(Today.AddDays(-DemoCatalogSeeder.DaysBack));

    private static DateTimeOffset MidnightUtc(DateOnly day) => new(
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(day.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified), Madrid),
        TimeSpan.Zero);

    private readonly string _database = $"history_{Guid.NewGuid():N}";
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

    private Task<int> SeedFortnightAsync() => DemoSalesSeeder.SeedAsync(
        _db,
        _users,
        _scope.ServiceProvider.GetRequiredService<TicketDocuments>(),
        _scope.ServiceProvider.GetRequiredService<TicketEmailComposer>(),
        _clock,
        Options,
        Ct);

    private async Task<(int Created, int Filled)> SeedHistoryAsync()
    {
        var created = await DemoCatalogSeeder.SeedHistoryAsync(_db, _clock, Options, Ct);
        var filled = await DemoSalesSeeder.SeedHistoryAsync(
            _db,
            _users,
            _clock,
            Options,
            Ct);
        _db.ChangeTracker.Clear();
        return (created, filled);
    }

    private Task<List<Screening>> HistoryScreeningsAsync() => _db.Screenings.AsNoTracking()
        .Where(s => s.StartsAt >= HistoryStart && s.StartsAt < FortnightStart)
        .OrderBy(s => s.StartsAt)
        .ToListAsync(Ct);

    private Task<List<Order>> HistoryOrdersAsync() => _db.Orders.AsNoTracking().Include(o => o.Seats)
        .Where(o => _db.Screenings.Any(s => s.Id == o.ScreeningId && s.StartsAt >= HistoryStart && s.StartsAt < FortnightStart))
        .ToListAsync(Ct);

    private async Task<Dictionary<string, int>> CountsAsync() => new()
    {
        ["screenings"] = await _db.Screenings.CountAsync(Ct),
        ["orders"] = await _db.Orders.CountAsync(Ct),
        ["seats"] = await _db.OrderSeats.CountAsync(Ct),
        ["tickets"] = await _db.Tickets.CountAsync(Ct),
        ["reservations"] = await _db.SeatReservations.CountAsync(Ct),
        ["emails"] = await _db.OutgoingEmails.CountAsync(Ct),
        ["refunds"] = await _db.Refunds.CountAsync(Ct),
    };

    [Fact]
    public async Task History_has_screenings_every_day_of_the_last_16_weeks()
    {
        await SeedFortnightAsync();
        var (created, _) = await SeedHistoryAsync();

        var screenings = await HistoryScreeningsAsync();
        Assert.Equal(created, screenings.Count);
        var perDay = screenings
            .GroupBy(s => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(s.StartsAt, Madrid).DateTime))
            .ToDictionary(g => g.Key, g => g.Count());
        for (var offset = -7 * DemoCatalogSeeder.HistoryWeeks; offset <= -DemoCatalogSeeder.DaysBack - 1; offset++)
        {
            Assert.Equal(8, perDay.GetValueOrDefault(Today.AddDays(offset))); // 4, 2 and 2 in the three halls
        }

        Assert.Equal(7 * DemoCatalogSeeder.HistoryWeeks - DemoCatalogSeeder.DaysBack, perDay.Count);
        Assert.All(screenings, s => Assert.Equal(ScreeningStatus.Scheduled, s.Status));
    }

    [Fact]
    public async Task History_tickets_are_used_and_follow_the_fill_model()
    {
        await SeedFortnightAsync();
        var (_, filled) = await SeedHistoryAsync();

        var screenings = await HistoryScreeningsAsync();
        Assert.Equal(screenings.Count, filled);
        var ids = screenings.Select(s => s.Id).ToList();
        var tickets = await _db.Tickets.AsNoTracking().Where(t => ids.Contains(t.ScreeningId)).ToListAsync(Ct);
        Assert.NotEmpty(tickets);
        Assert.All(tickets, t => Assert.Equal(TicketStatus.Used, t.Status));

        var sold = tickets.GroupBy(t => t.ScreeningId).ToDictionary(g => g.Key, g => g.Count());
        static bool IsWeekend(DayOfWeek d) => d is DayOfWeek.Friday or DayOfWeek.Saturday or DayOfWeek.Sunday;
        double Average(bool weekend) => screenings
            .Where(s => IsWeekend(TimeZoneInfo.ConvertTime(s.StartsAt, Madrid).DayOfWeek) == weekend)
            .Average(s => sold.GetValueOrDefault(s.Id) / (double)DemoHalls.All.Single(h => h.Id == s.AuditoriumId).Plan.Capacity);
        Assert.True(Average(weekend: true) > Average(weekend: false));

        // The demo coupon keeps all its uses for the upcoming week.
        var orders = await HistoryOrdersAsync();
        Assert.All(orders, o => Assert.Null(o.CouponId));
        Assert.All(orders, o => Assert.Equal(OrderStatus.Paid, o.Status));
    }

    [Fact]
    public async Task About_15_percent_of_history_tickets_are_counter_sales()
    {
        await SeedFortnightAsync();
        await SeedHistoryAsync();

        var adminId = (await _users.FindByEmailAsync("admin@seatline.dev"))!.Id;
        var orders = await HistoryOrdersAsync();
        var counter = orders.Where(o => o.Provider == PaymentProviders.Counter).ToList();
        var share = (double)counter.Sum(o => o.Seats.Count) / orders.Sum(o => o.Seats.Count);
        Assert.InRange(share, 0.10, 0.20);

        Assert.All(counter, o =>
        {
            Assert.Equal(adminId, o.SoldById);
            Assert.Null(o.UserId);
            Assert.Null(o.CustomerEmail);
            Assert.Equal(OrderStatus.Paid, o.Status);
        });
        Assert.Contains(counter, o => o.PaymentMethod == PaymentMethods.Cash);
        Assert.Contains(counter, o => o.PaymentMethod == PaymentMethods.Card);

        var counterIds = counter.Select(o => o.Id).ToList();
        var tickets = await _db.Tickets.AsNoTracking().Where(t => counterIds.Contains(t.OrderId)).ToListAsync(Ct);
        Assert.All(tickets, t => Assert.Equal(TicketStatus.Used, t.Status));
        Assert.False(await _db.OutgoingEmails.AnyAsync(e => counterIds.Contains(e.OrderId), Ct));

        // The backfill that runs on every start still leaves them without an email row.
        var result = await _scope.ServiceProvider.GetRequiredService<TicketBackfill>().RunAsync(Ct);
        Assert.Equal(new BackfillResult(0, 0), result);
        Assert.False(await _db.OutgoingEmails.AnyAsync(e => counterIds.Contains(e.OrderId), Ct));
    }

    [Fact]
    public async Task Seeding_history_twice_adds_nothing()
    {
        await SeedFortnightAsync();
        await SeedHistoryAsync();
        var before = await CountsAsync();

        var (created, filled) = await SeedHistoryAsync();

        Assert.Equal(0, created);
        Assert.Equal(0, filled);
        Assert.Equal(before, await CountsAsync());
    }

    [Fact]
    public async Task The_existing_demo_fortnight_is_unchanged()
    {
        await SeedFortnightAsync();
        var fortnight = await _db.Screenings.AsNoTracking().OrderBy(s => s.StartsAt).Select(s => s.Id).ToListAsync(Ct);
        var soldBefore = await _db.SeatReservations.AsNoTracking()
            .GroupBy(r => r.ScreeningId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.N, Ct);
        var emailsBefore = await _db.OutgoingEmails.CountAsync(Ct);

        await SeedHistoryAsync();

        var after = await _db.Screenings.AsNoTracking()
            .Where(s => s.StartsAt >= FortnightStart).OrderBy(s => s.StartsAt).Select(s => s.Id).ToListAsync(Ct);
        Assert.Equal(fortnight, after);
        var soldAfter = await _db.SeatReservations.AsNoTracking().Where(r => after.Contains(r.ScreeningId))
            .GroupBy(r => r.ScreeningId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.N, Ct);
        Assert.Equal(soldBefore, soldAfter);

        // The counts the fortnight tests pin: the history adds no email, refund, cancelled or extra fortnight counter order.
        Assert.Equal(emailsBefore, await _db.OutgoingEmails.CountAsync(Ct));
        Assert.Equal(DemoSalesSeeder.CancelledOrders, await _db.Orders.CountAsync(o => o.Status == OrderStatus.Refunded, Ct));
        Assert.Equal(DemoSalesSeeder.CancelledOrders + DemoSalesSeeder.PartlyCancelledOrders, await _db.Refunds.CountAsync(Ct));
        Assert.Equal(DemoSalesSeeder.CounterOrders, await _db.Orders.CountAsync(
            o => o.Provider == PaymentProviders.Counter
                && _db.Screenings.Any(s => s.Id == o.ScreeningId && s.StartsAt > Now),
            Ct));
    }

    [Fact]
    public async Task After_the_history_step_every_past_day_of_the_window_has_counter_tickets()
    {
        await SeedFortnightAsync();
        await SeedHistoryAsync();

        var days = await _db.Tickets.AsNoTracking()
            .Where(t => _db.Screenings.Any(s => s.Id == t.ScreeningId && s.StartsAt >= HistoryStart && s.StartsAt < Now))
            .Join(_db.Orders, t => t.OrderId, o => o.Id, (t, o) => new { t.ScreeningId, o.Provider })
            .Join(_db.Screenings, x => x.ScreeningId, s => s.Id, (x, s) => new { s.StartsAt, x.Provider })
            .ToListAsync(Ct);
        var byDay = days
            .GroupBy(x => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(x.StartsAt, Madrid).DateTime))
            .ToDictionary(g => g.Key, g => g.Count(x => x.Provider == PaymentProviders.Counter));
        for (var day = Today.AddDays(-7 * DemoCatalogSeeder.HistoryWeeks); day < Today; day = day.AddDays(1))
        {
            Assert.True(byDay.GetValueOrDefault(day) > 0, $"no counter tickets on {day}");
        }
    }

    [Fact]
    public async Task Converted_orders_are_whole_counter_orders_that_keep_seats_and_revenue()
    {
        await SeedFortnightAsync();
        var customer = (await _users.FindByEmailAsync("customer@seatline.dev"))!.Id;
        await SeedHistoryAsync();

        var counter = await _db.Orders.AsNoTracking().Include(o => o.Seats)
            .Where(o => o.Provider == PaymentProviders.Counter
                && _db.Screenings.Any(s => s.Id == o.ScreeningId && s.StartsAt >= FortnightStart && s.StartsAt < Now))
            .ToListAsync(Ct);
        Assert.NotEmpty(counter);
        Assert.All(counter, o =>
        {
            Assert.Equal(OrderStatus.Paid, o.Status);
            Assert.NotNull(o.SoldById);
            Assert.Null(o.UserId);
            Assert.Null(o.CustomerEmail);
            Assert.Null(o.CouponId);
            Assert.Null(o.ProviderSessionId);
            Assert.Contains(o.PaymentMethod, new[] { PaymentMethods.Cash, PaymentMethods.Card });
            Assert.NotEqual(customer, o.SoldById);
        });
        var ids = counter.Select(o => o.Id).ToList();
        Assert.Equal(0, await _db.OutgoingEmails.CountAsync(e => ids.Contains(e.OrderId), Ct));
        Assert.Equal(0, await _db.Refunds.CountAsync(r => ids.Contains(r.OrderId), Ct));
        var reservationOwners = await _db.SeatReservations.AsNoTracking()
            .Where(r => counter.Select(o => o.HoldId).Contains(r.HoldId)).Select(r => r.UserId).Distinct().ToListAsync(Ct);
        Assert.Equal(counter.Select(o => o.SoldById!.Value).Distinct().Order(), reservationOwners.Order());
    }

    [Fact]
    public async Task Counter_sales_are_paid_shortly_before_their_screening_and_never_in_the_future()
    {
        await SeedFortnightAsync();
        await SeedHistoryAsync();
        var counter = await _db.Orders.AsNoTracking()
            .Where(o => o.Provider == PaymentProviders.Counter)
            .Join(_db.Screenings, o => o.ScreeningId, s => s.Id, (o, s) => new { Order = o, s.StartsAt })
            .ToListAsync(Ct);
        Assert.NotEmpty(counter);
        Assert.Contains(counter, c => c.StartsAt < Now);
        Assert.All(counter, c =>
        {
            var paidAt = c.Order.PaidAt!.Value;
            Assert.True(paidAt <= Now, $"counter order {c.Order.Id} paid in the future");
            if (c.StartsAt < Now)
            {
                Assert.InRange(paidAt, c.StartsAt.AddHours(-2), c.StartsAt.AddTicks(-1));
            }
            Assert.True(c.Order.CreatedAt <= paidAt);
        });
        var ids = counter.Select(c => c.Order.Id).ToList();
        var paidById = counter.ToDictionary(c => c.Order.Id, c => c.Order.PaidAt!.Value);
        var tickets = await _db.Tickets.AsNoTracking().Where(t => ids.Contains(t.OrderId)).ToListAsync(Ct);
        Assert.All(tickets, t => Assert.Equal(paidById[t.OrderId], t.CreatedAt));
    }
    [Fact]
    public async Task A_second_history_run_converts_nothing()
    {
        await SeedFortnightAsync();
        await SeedHistoryAsync();
        var before = await _db.Orders.AsNoTracking().Where(o => o.Provider == PaymentProviders.Counter)
            .Select(o => o.Id).OrderBy(i => i).ToListAsync(Ct);

        await SeedHistoryAsync();

        var after = await _db.Orders.AsNoTracking().Where(o => o.Provider == PaymentProviders.Counter)
            .Select(o => o.Id).OrderBy(i => i).ToListAsync(Ct);
        Assert.Equal(before, after);
    }

    private DemoHistoryService Service(bool demoCatalog) => new(
        _host.Services.GetRequiredService<IServiceScopeFactory>(),
        new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Seed:DemoCatalog"] = demoCatalog.ToString() }).Build(),
        _clock,
        Microsoft.Extensions.Options.Options.Create(Options),
        NullLogger<DemoHistoryService>.Instance);

    [Fact]
    public async Task The_background_service_survives_any_failure_while_seeding()
    {
        using var service = new DemoHistoryService(
            new ThrowingScopeFactory(),
            new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["Seed:DemoCatalog"] = "true" }).Build(),
            _clock,
            Microsoft.Extensions.Options.Options.Create(Options),
            NullLogger<DemoHistoryService>.Instance);

        await service.StartAsync(Ct);
        await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(TaskStatus.RanToCompletion, service.ExecuteTask.Status);
    }

    private sealed class ThrowingScopeFactory : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new TimeoutException("the database is unreachable");
    }

    [Fact]
    public async Task The_background_service_returns_from_start_at_once_and_seeds_the_history_after()
    {
        await SeedFortnightAsync();
        using var service = Service(demoCatalog: true);

        await service.StartAsync(Ct);

        // Starting does not wait for the seeding (hundreds of screenings); it is still running in the background.
        Assert.False(service.ExecuteTask!.IsCompleted);
        await service.ExecuteTask;
        await service.StopAsync(Ct);
        Assert.Equal(8 * (7 * DemoCatalogSeeder.HistoryWeeks - DemoCatalogSeeder.DaysBack), (await HistoryScreeningsAsync()).Count);
        Assert.NotEmpty(await HistoryOrdersAsync());
    }

    [Fact]
    public async Task The_background_service_does_nothing_without_the_demo_catalog_setting()
    {
        await SeedFortnightAsync();
        using var service = Service(demoCatalog: false);

        await service.StartAsync(Ct);
        await service.ExecuteTask!;

        Assert.Empty(await HistoryScreeningsAsync());
    }
}
