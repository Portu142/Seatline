using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Seatline.Api.Activity;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Sales;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Reservations;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>
/// The demo failed emails and the activity entries behind the admin Activity tab. Each test runs against a brand-new
/// database with a fake clock in 2041 (Wednesday 12 June): the fortnight and the history are seeded first, as in
/// production, then the activity step.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DemoActivityTests(SeatlineApiFactory factory) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ScreeningOptions Options = new();
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2041-06-12T10:00:00Z");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string _database = $"activity_{Guid.NewGuid():N}";
    private readonly FakeTimeProvider _clock = new(Now);
    private WebApplicationFactory<Program> _host = null!;
    private AsyncServiceScope _scope;
    private AppDbContext _db = null!;
    private Guid _adminId;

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
        _scope = _host.Services.CreateAsyncScope();
        _db = _scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var users = _scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        _adminId = (await users.FindByEmailAsync("admin@seatline.dev"))!.Id;

        await DemoCatalogSeeder.SeedAsync(_db, _clock, Options, Ct);
        _db.ChangeTracker.Clear();
        await DemoSalesSeeder.SeedAsync(
            _db,
            users,
            _scope.ServiceProvider.GetRequiredService<TicketDocuments>(),
            _scope.ServiceProvider.GetRequiredService<TicketEmailComposer>(),
            _clock,
            Options,
            Ct);
        await DemoCatalogSeeder.SeedHistoryAsync(_db, _clock, Options, Ct);
        await DemoSalesSeeder.SeedHistoryAsync(_db, users, _clock, Options, Ct);
        _db.ChangeTracker.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _host.DisposeAsync();
    }

    private async Task<int> SeedAsync()
    {
        var written = await DemoActivitySeeder.SeedAsync(
            _db,
            _scope.ServiceProvider.GetRequiredService<TicketDocuments>(),
            _scope.ServiceProvider.GetRequiredService<TicketEmailComposer>(),
            Now,
            Ct);
        _db.ChangeTracker.Clear();
        return written;
    }

    private Task<List<ActivityEntry>> EntriesAsync(string action) =>
        _db.ActivityEntries.AsNoTracking().Where(e => e.Action == action).OrderBy(e => e.At).ToListAsync(Ct);

    [Fact]
    public async Task Seeds_one_failed_confirmation_with_its_refunded_order()
    {
        await SeedAsync();

        var email = await _db.OutgoingEmails.AsNoTracking().SingleAsync(
            e => e.Status == OutgoingEmailStatus.Failed && e.Kind == OutgoingEmailKind.Confirmation, Ct);
        Assert.Equal(EmailRetry.MaxAttempts, email.Attempts);
        Assert.StartsWith("550", email.LastError);
        Assert.Null(email.RefundId);

        var order = await _db.Orders.AsNoTracking().SingleAsync(o => o.Id == email.OrderId, Ct);
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal(RefundReasons.EmailUndeliverable, order.RefundReason);
        Assert.Equal(PaymentProviders.Simulated, order.Provider);
        Assert.Null(order.CouponId);
        Assert.NotEqual("customer@seatline.dev", (await _db.Users.SingleAsync(u => u.Id == order.UserId, Ct)).Email);
        var startsAt = await _db.Screenings.Where(s => s.Id == order.ScreeningId).Select(s => s.StartsAt).SingleAsync(Ct);
        Assert.True(startsAt <= Now.AddDays(-2));

        var refund = await _db.Refunds.AsNoTracking().SingleAsync(r => r.OrderId == order.Id, Ct);
        Assert.Equal(RefundStatus.Refunded, refund.Status);
        Assert.Equal(RefundReasons.EmailUndeliverable, refund.Reason);
        Assert.Equal(order.Amount, refund.Amount);
        Assert.True(refund.ClosesOrder);

        var tickets = await _db.Tickets.AsNoTracking().Where(t => t.OrderId == order.Id).ToListAsync(Ct);
        Assert.NotEmpty(tickets);
        Assert.All(tickets, t =>
        {
            Assert.Equal(TicketStatus.Cancelled, t.Status);
            Assert.Equal(refund.Id, t.RefundId);
        });

        // The failure came before the screening started: the seats went back on sale, like the live release does.
        Assert.Equal(0, await _db.SeatReservations.CountAsync(r => r.HoldId == order.HoldId, Ct));
        Assert.NotNull(email.Subject);
        Assert.NotNull(email.HtmlBody);

        var entry = Assert.Single(await EntriesAsync(ActivityActions.OrderAutoCancelled));
        Assert.Equal(order.Id, entry.SubjectId);
        Assert.Equal(OrderCode.For(order.Id), entry.SubjectLabel);
        Assert.Null(entry.ActorId);
        Assert.Equal("", entry.ActorName);
        Assert.Equal(refund.CreatedAt, entry.At);
        Assert.Equal(order.ClosedAt, entry.At);
        Assert.Equal(order.Amount, JsonDocument.Parse(entry.Data).RootElement.GetProperty("amount").GetDecimal());
    }

    [Fact]
    public async Task The_failed_confirmation_can_be_viewed_by_the_admin()
    {
        await SeedAsync();
        var id = await _db.OutgoingEmails.Where(e => e.Status == OutgoingEmailStatus.Failed && e.Kind == OutgoingEmailKind.Confirmation)
            .Select(e => e.Id).SingleAsync(Ct);

        var view = await _scope.ServiceProvider.GetRequiredService<AdminEmailQueries>().ViewAsync(
            id,
            _scope.ServiceProvider.GetRequiredService<TicketDocuments>(),
            _scope.ServiceProvider.GetRequiredService<QrImages>(),
            Ct);

        Assert.NotNull(view);
        Assert.False(string.IsNullOrWhiteSpace(view.Subject));
        Assert.Contains("<img", view.Html);
    }

    [Fact]
    public async Task Seeds_one_failed_cancellation_notice_on_a_customer_cancelled_order()
    {
        await SeedAsync();

        var email = await _db.OutgoingEmails.AsNoTracking().SingleAsync(
            e => e.Status == OutgoingEmailStatus.Failed && e.Kind == OutgoingEmailKind.Cancellation, Ct);
        Assert.Equal(EmailRetry.MaxAttempts, email.Attempts);
        Assert.StartsWith("550", email.LastError);
        Assert.NotNull(email.RefundId);
        var order = await _db.Orders.AsNoTracking().SingleAsync(o => o.Id == email.OrderId, Ct);
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal(RefundReasons.CustomerCancelled, order.RefundReason);
        Assert.Equal(
            2,
            await _db.OutgoingEmails.CountAsync(e => e.Status == OutgoingEmailStatus.Failed, Ct));
    }

    [Fact]
    public async Task Every_seeded_entry_matches_a_row()
    {
        var written = await SeedAsync();

        var entries = await _db.ActivityEntries.AsNoTracking().ToListAsync(Ct);
        Assert.Equal(written, entries.Count);
        var since = Now.AddDays(-14);
        var orderIds = entries.Where(e => e.Action.StartsWith("order.") || e.Action == ActivityActions.CounterSold)
            .Select(e => e.SubjectId!.Value).ToList();
        var orders = await _db.Orders.AsNoTracking().Include(o => o.Seats)
            .Where(o => orderIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, Ct);

        var counter = entries.Where(e => e.Action == ActivityActions.CounterSold).ToList();
        Assert.NotEmpty(counter);
        Assert.Equal(
            await _db.Orders.CountAsync(o => o.Provider == PaymentProviders.Counter && o.PaidAt >= since && o.PaidAt <= Now, Ct),
            counter.Count);
        foreach (var entry in counter)
        {
            var order = orders[entry.SubjectId!.Value];
            Assert.Equal(PaymentProviders.Counter, order.Provider);
            Assert.Equal(OrderCode.For(order.Id), entry.SubjectLabel);
            Assert.Equal(order.PaidAt, entry.At);
            Assert.Equal(_adminId, entry.ActorId);
            Assert.Equal(order.SoldById, entry.ActorId);
            Assert.Equal("Daniel Ruiz", entry.ActorName);
            var data = JsonDocument.Parse(entry.Data).RootElement;
            Assert.Equal(order.Seats.Count, data.GetProperty("seats").GetInt32());
            Assert.Equal(order.Amount, data.GetProperty("amount").GetDecimal());
            Assert.Equal(order.PaymentMethod, data.GetProperty("method").GetString());
        }

        var auto = Assert.Single(entries, e => e.Action == ActivityActions.OrderAutoCancelled);
        Assert.True(auto.At >= since);
        Assert.True(orders.ContainsKey(auto.SubjectId!.Value));

        var tariffs = entries.Where(e => e.Action == ActivityActions.TariffCreated).ToList();
        Assert.Equal(await _db.TicketTypes.CountAsync(Ct), tariffs.Count);
        Assert.All(tariffs, e => Assert.Contains(e.SubjectLabel, _db.TicketTypes.Select(t => t.Name)));
        var coupons = entries.Where(e => e.Action == ActivityActions.CouponCreated).ToList();
        Assert.Equal(await _db.Coupons.CountAsync(Ct), coupons.Count);
        Assert.NotEmpty(coupons);
        Assert.All(coupons, e => Assert.Contains(e.SubjectLabel, _db.Coupons.Select(c => c.Code)));
        Assert.All(tariffs.Concat(coupons), e =>
        {
            Assert.Equal(_adminId, e.ActorId);
            Assert.Equal("Daniel Ruiz", e.ActorName);
            Assert.Equal(Now, e.At);
            Assert.Equal("{}", e.Data);
        });

        // Hall 1 comes with the database, so only the other two were created by someone (DemoHallTests has their data).
        var halls = entries.Where(e => e.Action == ActivityActions.HallCreated).ToList();
        Assert.Equal(DemoHalls.Ids.Skip(1).Cast<Guid?>(), halls.Select(e => e.SubjectId).Order());

        // Nothing else: no seeded edits, no cancelled screenings or box office cancels exist to match.
        Assert.Equal(
            counter.Count + 1 + halls.Count + tariffs.Count + coupons.Count,
            entries.Count);
    }

    [Fact]
    public async Task Box_office_cancels_found_in_the_last_14_days_get_their_entry()
    {
        // The demo seeds none, so make one the way the box office leaves it: a Refunded record of that reason.
        var order = await _db.Orders.Include(o => o.Seats).FirstAsync(
            o => o.Status == OrderStatus.Paid && o.Provider == PaymentProviders.Simulated && o.PaidAt >= Now.AddDays(-5)
                && o.CouponId == null && !_db.Refunds.Any(r => r.OrderId == o.Id), Ct);
        var at = Now.AddDays(-1);
        var refund = new Refund
        {
            Id = Guid.CreateVersion7(at),
            OrderId = order.Id,
            Amount = order.Amount,
            Reason = RefundReasons.BoxOfficeCancelled,
            Status = RefundStatus.Refunded,
            ClosesOrder = true,
            CreatedAt = at,
            CompletedAt = at,
        };
        refund.IdempotencyKey = Refund.KeyFor(refund.Id);
        _db.Refunds.Add(refund);
        await _db.SaveChangesAsync(Ct);
        await _db.Tickets.Where(t => t.OrderId == order.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TicketStatus.Cancelled).SetProperty(t => t.RefundId, refund.Id), Ct);
        await _db.Orders.Where(o => o.Id == order.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Refunded)
                .SetProperty(o => o.RefundReason, RefundReasons.BoxOfficeCancelled).SetProperty(o => o.ClosedAt, at), Ct);
        _db.ChangeTracker.Clear();

        await SeedAsync();

        var entry = Assert.Single(await EntriesAsync(ActivityActions.OrderCancelled));
        Assert.Equal(order.Id, entry.SubjectId);
        Assert.Equal(at, entry.At);
        Assert.Equal(_adminId, entry.ActorId);
        var data = JsonDocument.Parse(entry.Data).RootElement;
        Assert.Equal(order.Seats.Count, data.GetProperty("seats").GetInt32());
        Assert.Equal(order.Amount, data.GetProperty("amount").GetDecimal());
        Assert.True(data.GetProperty("whole").GetBoolean());
    }

    [Fact]
    public async Task Seeding_twice_writes_nothing_new()
    {
        Assert.True(await SeedAsync() > 0);
        var entries = await _db.ActivityEntries.CountAsync(Ct);
        var emails = await _db.OutgoingEmails.CountAsync(Ct);
        var refunds = await _db.Refunds.CountAsync(Ct);

        Assert.Equal(0, await SeedAsync());

        Assert.Equal(entries, await _db.ActivityEntries.CountAsync(Ct));
        Assert.Equal(emails, await _db.OutgoingEmails.CountAsync(Ct));
        Assert.Equal(refunds, await _db.Refunds.CountAsync(Ct));
    }

    [Fact]
    public async Task Existing_failed_emails_are_not_duplicated()
    {
        await SeedAsync();
        await _db.ActivityEntries.ExecuteDeleteAsync(Ct); // as if only the entries were missing
        var failed = await _db.OutgoingEmails.CountAsync(e => e.Status == OutgoingEmailStatus.Failed, Ct);
        var refunds = await _db.Refunds.CountAsync(Ct);

        await SeedAsync();

        Assert.Equal(failed, await _db.OutgoingEmails.CountAsync(e => e.Status == OutgoingEmailStatus.Failed, Ct));
        Assert.Equal(refunds, await _db.Refunds.CountAsync(Ct));
        Assert.Empty(await EntriesAsync(ActivityActions.OrderAutoCancelled));
    }

    [Fact]
    public async Task Overview_figures_are_unchanged_except_that_order()
    {
        var screenings = await _db.Screenings.Select(s => s.Id).ToListAsync(Ct);
        var before = await SaleRows.SoldByScreeningAsync(_db, screenings, Ct);

        await SeedAsync();

        var after = await SaleRows.SoldByScreeningAsync(_db, screenings, Ct);
        var cancelled = await _db.Orders.AsNoTracking().SingleAsync(o => o.RefundReason == RefundReasons.EmailUndeliverable, Ct);
        var seats = await _db.Tickets.CountAsync(t => t.OrderId == cancelled.Id, Ct);
        foreach (var (id, was) in before)
        {
            var now = after.GetValueOrDefault(id);
            if (id == cancelled.ScreeningId)
            {
                Assert.Equal(was.Revenue - cancelled.Amount, now?.Revenue ?? 0m);
                Assert.Equal(was.Sold - seats, now?.Sold ?? 0);
            }
            else
            {
                Assert.Equal(was, now);
            }
        }
    }

    [Fact]
    public async Task The_background_service_seeds_the_activity_after_the_history()
    {
        using var service = new DemoHistoryService(
            _host.Services.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["Seed:DemoCatalog"] = "true" }).Build(),
            _clock,
            Microsoft.Extensions.Options.Options.Create(Options),
            NullLogger<DemoHistoryService>.Instance);

        await service.SeedAsync(Ct);

        Assert.NotEmpty(await _db.ActivityEntries.ToListAsync(Ct));
        Assert.Equal(2, await _db.OutgoingEmails.CountAsync(e => e.Status == OutgoingEmailStatus.Failed, Ct));
    }
}
