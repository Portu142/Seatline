using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Seatline.Api.Catalog;
using Seatline.Api.Door;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>"No email, no charge": a confirmation email that cannot be delivered cancels and refunds the purchase.</summary>
[Collection(ApiCollection.Name)]
public sealed class EmailUndeliverableTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private sealed record Host(
        WebApplicationFactory<Program> App, RecordingPaymentGateway Gateway, RecordingNotifier Notifier);

    private Host NewHost(Action<IServiceCollection>? configure = null)
    {
        var gateway = new RecordingPaymentGateway();
        var notifier = new RecordingNotifier();
        var app = factory.WithPayments(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(gateway);
            services.RemoveAll<ISeatChangeNotifier>();
            services.AddSingleton<ISeatChangeNotifier>(notifier);
            configure?.Invoke(services);
        });
        return new Host(app, gateway, notifier);
    }

    private async Task<ScreeningDto> NewScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
    }

    /// <summary>A new customer holds the seats, checks out and (unless <paramref name="pay"/> is false) pays.</summary>
    private async Task<Guid> BuyAsync(Host host, Guid screeningId, bool pay, params string[] labels)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = host.App.CreateClient();
        client.DefaultRequestHeaders.Authorization = users[0].Client.DefaultRequestHeaders.Authorization;
        users[0].Client.Dispose();

        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var checkoutResponse = await client.PostAsync($"/api/holds/{hold.HoldId}/checkout", null, Ct);
        Assert.Equal(HttpStatusCode.OK, checkoutResponse.StatusCode);
        var orderId = (await checkoutResponse.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;

        if (pay)
        {
            await using var scope = host.App.Services.CreateAsyncScope();
            var status = await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct);
            Assert.Equal(OrderStatus.Paid, status);
        }

        return orderId;
    }

    private static async Task UndeliverableAsync(Host host, Guid orderId)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            .HandleEmailUndeliverableAsync(orderId, Ct);
    }

    private static Task SweepAsync(Host host) =>
        host.App.Services.GetServices<IHostedService>().OfType<ExpiredHoldsSweeper>().Single().RunOnceAsync(Ct);

    private Task<Order> OrderAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, Ct));

    private Task<List<Ticket>> TicketsAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Tickets.AsNoTracking().Where(t => t.OrderId == orderId).ToListAsync(Ct));

    private Task<List<SeatReservation>> RowsAsync(Guid screeningId) =>
        factory.WithDbAsync(db => db.SeatReservations.AsNoTracking()
            .Where(r => r.ScreeningId == screeningId).ToListAsync(Ct));

    private static int RefundsOf(Host host, Guid orderId) =>
        host.Gateway.Refunds.Count(r => r.PaymentId == $"pi_{orderId:N}");

    /// <summary>
    /// Makes every delete of this hold's reservation rows fail (a real database error inside the release) until the
    /// returned handle is disposed. Scoped to the hold, so other tests sharing the database are unaffected.
    /// </summary>
    private async Task<IAsyncDisposable> FailReleaseOfHoldAsync(Guid holdId)
    {
        // Identifiers and a Guid literal from the test itself (DDL cannot take parameters).
        var name = $"test_fail_release_{holdId:N}";
        var arm = $"""
            CREATE FUNCTION {name}() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF OLD."HoldId" = '{holdId}' THEN RAISE EXCEPTION 'release failed (test)'; END IF;
                RETURN OLD;
            END $$;
            CREATE TRIGGER {name} BEFORE DELETE ON "SeatReservations" FOR EACH ROW EXECUTE FUNCTION {name}();
            """;
        await factory.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(arm, Ct));
        return new Disarm(factory, name);
    }

    private sealed class Disarm(SeatlineApiFactory factory, string name) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            var disarm = $"""DROP TRIGGER IF EXISTS {name} ON "SeatReservations"; DROP FUNCTION IF EXISTS {name}();""";
            await factory.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(disarm));
        }
    }

    private static async Task<OrderStatus> PaidAsync(Host host, Guid orderId)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct);
    }

    private Task StartScreeningAsync(Guid screeningId)
    {
        var started = factory.NextSlot().AddYears(-20);
        return factory.WithDbAsync(db => db.Screenings
            .Where(s => s.Id == screeningId)
            .ExecuteUpdateAsync(
                s => s.SetProperty(x => x.StartsAt, started).SetProperty(x => x.EndsAt, started.AddHours(2)), Ct));
    }

    [Fact]
    public async Task Undeliverable_email_cancels_tickets_frees_seats_and_refunds_once()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var orderId = await BuyAsync(host, screening.Id, pay: true, "C3", "C4");
        var neighbour = await BuyAsync(host, screening.Id, pay: true, "C5");

        await UndeliverableAsync(host, orderId);

        var order = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal("email_undeliverable", order.RefundReason);
        Assert.Equal(RefundReasons.EmailUndeliverable, order.RefundReason);
        Assert.NotNull(order.ClosedAt);
        Assert.Equal(1, RefundsOf(host, orderId));

        var tickets = await TicketsAsync(orderId);
        Assert.Equal(2, tickets.Count);
        Assert.All(tickets, t => Assert.Equal(TicketStatus.Cancelled, t.Status));

        // Only this order's seats go back on sale; the neighbour keeps theirs.
        var rows = await RowsAsync(screening.Id);
        Assert.DoesNotContain(rows, r => r.SeatId == S("C3") || r.SeatId == S("C4"));
        Assert.Contains(rows, r => r.SeatId == S("C5") && r.Status == ReservationStatus.Sold);
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(neighbour)).Status);
        Assert.All(await TicketsAsync(neighbour), t => Assert.Equal(TicketStatus.Valid, t.Status));
    }

    [Fact]
    public async Task Repeating_undeliverable_changes_nothing()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var orderId = await BuyAsync(host, screening.Id, pay: true, "D1");
        await UndeliverableAsync(host, orderId);
        var first = await OrderAsync(orderId);
        var callsBefore = host.Notifier.CallsFor(screening.Id).Count;

        await UndeliverableAsync(host, orderId);
        await SweepAsync(host);

        var again = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Refunded, again.Status);
        Assert.Equal(first.ClosedAt, again.ClosedAt);
        Assert.Equal(1, RefundsOf(host, orderId));
        Assert.Equal(callsBefore, host.Notifier.CallsFor(screening.Id).Count);
    }

    [Fact]
    public async Task Concurrent_undeliverable_reports_refund_exactly_once()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var orderId = await BuyAsync(host, screening.Id, pay: true, "D3", "D4");

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => UndeliverableAsync(host, orderId), Ct)));

        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(orderId)).Status);
        Assert.Equal(1, RefundsOf(host, orderId));
        Assert.All(await TicketsAsync(orderId), t => Assert.Equal(TicketStatus.Cancelled, t.Status));
        Assert.Empty(await RowsAsync(screening.Id));
    }

    [Fact]
    public async Task Undeliverable_after_the_screening_started_keeps_seats_sold()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var orderId = await BuyAsync(host, screening.Id, pay: true, "E1", "E2");
        await StartScreeningAsync(screening.Id);
        var callsBefore = host.Notifier.CallsFor(screening.Id).Count;

        await UndeliverableAsync(host, orderId);

        var order = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal(RefundReasons.EmailUndeliverable, order.RefundReason);
        Assert.Equal(1, RefundsOf(host, orderId));
        Assert.All(await TicketsAsync(orderId), t => Assert.Equal(TicketStatus.Cancelled, t.Status));

        // Only the money goes back: the seats stay sold and nobody is told they are free.
        var rows = await RowsAsync(screening.Id);
        Assert.Equal(2, rows.Count(r => r.Status == ReservationStatus.Sold));
        Assert.Equal(callsBefore, host.Notifier.CallsFor(screening.Id).Count);
    }

    [Fact]
    public async Task Undeliverable_for_a_non_paid_order_is_a_no_op()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var pendingId = await BuyAsync(host, screening.Id, pay: false, "F1");

        await UndeliverableAsync(host, pendingId);
        await UndeliverableAsync(host, Guid.NewGuid()); // unknown order

        var pending = await OrderAsync(pendingId);
        Assert.Equal(OrderStatus.Pending, pending.Status);
        Assert.Null(pending.RefundReason);
        Assert.Equal(0, RefundsOf(host, pendingId));
        var row = Assert.Single(await RowsAsync(screening.Id));
        Assert.Equal(ReservationStatus.Held, row.Status);

        // A refund that already belongs to another reason is not touched either.
        var refundingId = await BuyAsync(host, screening.Id, pay: true, "F3");
        await factory.WithDbAsync(db => db.Orders.Where(o => o.Id == refundingId).ExecuteUpdateAsync(
            s => s.SetProperty(o => o.Status, OrderStatus.Refunding)
                .SetProperty(o => o.RefundReason, RefundReasons.SeatsTaken), Ct));

        await UndeliverableAsync(host, refundingId);

        var refunding = await OrderAsync(refundingId);
        Assert.Equal(OrderStatus.Refunding, refunding.Status);
        Assert.Equal(RefundReasons.SeatsTaken, refunding.RefundReason);
        Assert.Equal(0, RefundsOf(host, refundingId));
        Assert.All(await TicketsAsync(refundingId), t => Assert.Equal(TicketStatus.Valid, t.Status));
    }

    [Fact]
    public async Task Failed_refund_resumes_through_the_sweeper()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var orderId = await BuyAsync(host, screening.Id, pay: true, "G1");
        host.Gateway.FailNextRefund = true;

        await UndeliverableAsync(host, orderId);

        var refunding = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Refunding, refunding.Status);
        Assert.Equal(RefundReasons.EmailUndeliverable, refunding.RefundReason);
        Assert.All(await TicketsAsync(orderId), t => Assert.Equal(TicketStatus.Cancelled, t.Status));
        Assert.Empty(await RowsAsync(screening.Id));

        await SweepAsync(host);

        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(orderId)).Status);
        Assert.Equal(2, RefundsOf(host, orderId)); // the failed call and its retry, both with the same key

        await SweepAsync(host);
        Assert.Equal(2, RefundsOf(host, orderId));
    }

    [Fact]
    public async Task Freed_seats_are_broadcast_available()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var orderId = await BuyAsync(host, screening.Id, pay: true, "H1", "H2");
        var callsBefore = host.Notifier.CallsFor(screening.Id).Count;

        await UndeliverableAsync(host, orderId);

        var call = Assert.Single(host.Notifier.CallsFor(screening.Id).Skip(callsBefore));
        Assert.Equal(
            new[] { S("H1"), S("H2") }.Order(),
            call.Select(c => c.Id).Order());
        Assert.All(call, c => Assert.Equal(SeatStates.Available, c.State));
    }

    [Fact]
    public async Task Freed_seat_can_be_bought_again_with_a_new_ticket()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var firstId = await BuyAsync(host, screening.Id, pay: true, "J1");
        await UndeliverableAsync(host, firstId);

        var secondId = await BuyAsync(host, screening.Id, pay: true, "J1");

        Assert.Equal(TicketStatus.Cancelled, Assert.Single(await TicketsAsync(firstId)).Status);
        var ticket = Assert.Single(await TicketsAsync(secondId));
        Assert.Equal(TicketStatus.Valid, ticket.Status);
        Assert.Equal(S("J1"), ticket.SeatId);

        // Still one live ticket per seat: a second Valid ticket for J1 is refused by the database.
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => factory.WithDbAsync(async db =>
        {
            db.Tickets.Add(new Ticket
            {
                Id = Guid.NewGuid(),
                OrderId = secondId,
                ScreeningId = screening.Id,
                SeatId = S("J1"),
                Row = "J",
                Number = 1,
                TicketTypeId = DefaultTicketTypes.GeneralId,
                PaidPrice = screening.Price,
                Status = TicketStatus.Valid,
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
        }));
    }

    [Fact]
    public async Task Sweep_leaves_a_counter_order_with_a_failed_email_alone()
    {
        // A counter customer paid at the desk: a mistyped email must not make every sweep select the order again.
        var logs = new CapturingLoggerProvider();
        var host = NewHost(services => services.AddSingleton<ILoggerProvider>(logs));
        var screening = await NewScreeningAsync();
        using var staff = await factory.CreateClientAsAsync("admin@seatline.dev");
        using var admin = host.App.CreateClient();
        admin.DefaultRequestHeaders.Authorization = staff.DefaultRequestHeaders.Authorization;
        var orderId = await CounterOrders.SellAsync(admin, screening.Id, PaymentMethods.Cash, "typo@mail.test", "C1");
        await factory.WithDbAsync(db => db.OutgoingEmails.Where(e => e.OrderId == orderId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, OutgoingEmailStatus.Failed), Ct));

        await SweepAsync(host);
        await SweepAsync(host);

        Assert.Equal(OrderStatus.Paid, (await OrderAsync(orderId)).Status);
        Assert.Equal(0, RefundsOf(host, orderId));
        Assert.DoesNotContain(logs.Messages, m => m.Contains("the sale stands")); // never re-selected
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Capture(Messages);

        public void Dispose()
        {
        }

        private sealed class Capture(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => messages.Enqueue(formatter(state, exception));
        }
    }

    [Fact]
    public async Task Sweep_cancels_paid_orders_whose_email_failed()
    {
        // The sender marked the row Failed, then reporting it threw: nothing else would ever call the handler again.
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var orderId = await BuyAsync(host, screening.Id, pay: true, "B1", "B2");
        var deliveredId = await BuyAsync(host, screening.Id, pay: true, "B5");
        await factory.WithDbAsync(db => db.OutgoingEmails.Where(e => e.OrderId == orderId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, OutgoingEmailStatus.Failed), Ct));

        await SweepAsync(host);

        var order = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal(RefundReasons.EmailUndeliverable, order.RefundReason);
        Assert.Equal(1, RefundsOf(host, orderId));
        Assert.All(await TicketsAsync(orderId), t => Assert.Equal(TicketStatus.Cancelled, t.Status));
        var rows = await RowsAsync(screening.Id);
        Assert.DoesNotContain(rows, r => r.SeatId == S("B1") || r.SeatId == S("B2"));

        // An order whose email did not fail is left alone, and a second sweep refunds nothing more.
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(deliveredId)).Status);
        await SweepAsync(host);
        Assert.Equal(1, RefundsOf(host, orderId));
        Assert.Equal(0, RefundsOf(host, deliveredId));
    }

    [Fact]
    public async Task Failed_release_refunds_with_tickets_cancelled_and_the_sweep_frees_the_seats_later()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var orderId = await BuyAsync(host, screening.Id, pay: true, "A7", "A8");
        var holdId = (await OrderAsync(orderId)).HoldId;

        await using (await FailReleaseOfHoldAsync(holdId))
        {
            await UndeliverableAsync(host, orderId);

            // The cancellation committed before the release was tried: no live ticket, money back, seats still sold.
            var order = await OrderAsync(orderId);
            Assert.Equal(OrderStatus.Refunded, order.Status);
            Assert.Equal(RefundReasons.EmailUndeliverable, order.RefundReason);
            Assert.Equal(1, RefundsOf(host, orderId));
            Assert.All(await TicketsAsync(orderId), t => Assert.Equal(TicketStatus.Cancelled, t.Status));
            Assert.Equal(2, (await RowsAsync(screening.Id)).Count(r => r.Status == ReservationStatus.Sold));
            Assert.False(await factory.WithDbAsync(db => db.Tickets.AnyAsync(
                t => t.ScreeningId == screening.Id && t.Status == TicketStatus.Valid, Ct)));

            await SweepAsync(host); // still failing: retried, nothing breaks
            Assert.Equal(2, (await RowsAsync(screening.Id)).Count(r => r.Status == ReservationStatus.Sold));
        }

        var callsBefore = host.Notifier.CallsFor(screening.Id).Count;
        await SweepAsync(host);

        Assert.Empty(await RowsAsync(screening.Id));
        var call = Assert.Single(host.Notifier.CallsFor(screening.Id).Skip(callsBefore));
        Assert.All(call, c => Assert.Equal(SeatStates.Available, c.State));
        Assert.Equal(1, RefundsOf(host, orderId));

        var resold = await BuyAsync(host, screening.Id, pay: true, "A7");
        Assert.Equal(TicketStatus.Valid, Assert.Single(await TicketsAsync(resold)).Status);
    }

    [Fact]
    public async Task Sibling_paid_during_the_release_gap_keeps_the_seats()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = host.App.CreateClient();
        client.DefaultRequestHeaders.Authorization = users[0].Client.DefaultRequestHeaders.Authorization;
        users[0].Client.Dispose();
        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screening.Id}/holds", new CreateHoldRequest([S("B7"), S("B8")]), Ct);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        async Task<Guid> CheckoutAsync()
        {
            var response = await client.PostAsync($"/api/holds/{hold.HoldId}/checkout", null, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;
        }

        // Two orders of one hold: the first page was closed, the second one paid and its email then failed.
        var sibling = await CheckoutAsync();
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>().HandleExpiredAsync(sibling, Ct);
        }

        var cancelled = await CheckoutAsync();
        Assert.Equal(OrderStatus.Paid, await PaidAsync(host, cancelled));

        await using (await FailReleaseOfHoldAsync(hold.HoldId))
        {
            await UndeliverableAsync(host, cancelled);

            // In the gap (cancelled order refunded, seats still sold) the sibling's payment arrives and keeps them.
            Assert.Equal(OrderStatus.Paid, await PaidAsync(host, sibling));
        }

        await SweepAsync(host);
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .ReleaseUndeliverableSeatsAsync(cancelled, Ct);
        }

        // No double sale: the seats stay sold to the sibling, whose tickets are the only live ones.
        Assert.Equal(2, (await RowsAsync(screening.Id)).Count(r => r.Status == ReservationStatus.Sold));
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(sibling)).Status);
        Assert.Equal(0, RefundsOf(host, sibling));
        var live = await factory.WithDbAsync(db => db.Tickets.AsNoTracking()
            .Where(t => t.ScreeningId == screening.Id && t.Status == TicketStatus.Valid).ToListAsync(Ct));
        Assert.Equal(2, live.Count);
        Assert.All(live, t => Assert.Equal(sibling, t.OrderId));
        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(cancelled)).Status);
        Assert.Equal(1, RefundsOf(host, cancelled));
    }

    [Fact]
    public async Task Late_paid_event_for_a_cancelled_order_changes_nothing()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var orderId = await BuyAsync(host, screening.Id, pay: true, "C7");
        await UndeliverableAsync(host, orderId);
        var before = await OrderAsync(orderId);

        Assert.Equal(OrderStatus.Refunded, await PaidAsync(host, orderId));

        var after = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Refunded, after.Status);
        Assert.Equal(before.ClosedAt, after.ClosedAt);
        Assert.Equal(TicketStatus.Cancelled, Assert.Single(await TicketsAsync(orderId)).Status);
        Assert.Empty(await RowsAsync(screening.Id));
        Assert.Equal(1, RefundsOf(host, orderId));
    }

    private async Task<TicketVerdictDto> ScanAsync(Host host, Guid screeningId, Guid ticketId, Guid staffId)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        var code = scope.ServiceProvider.GetRequiredService<TicketCodes>().Create(ticketId);
        var verdict = await scope.ServiceProvider.GetRequiredService<DoorValidation>()
            .ValidateAsync(screeningId, code, staffId, Ct);
        return verdict ?? throw new InvalidOperationException("The screening was not found.");
    }

    [Fact]
    public async Task Undeliverable_on_a_cancelled_screening_takes_the_screening_cancel_path()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var orderId = await BuyAsync(host, screening.Id, pay: true, "J1", "J2");
        await factory.WithDbAsync(db => db.OutgoingEmails.Where(e => e.OrderId == orderId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, OutgoingEmailStatus.Failed), Ct));
        await factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screening.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Cancelled), Ct));
        try
        {
            await UndeliverableAsync(host, orderId);

            var order = await OrderAsync(orderId);
            Assert.Equal(OrderStatus.Refunded, order.Status);
            Assert.Equal(RefundReasons.ScreeningCancelled, order.RefundReason);
            Assert.Equal(1, RefundsOf(host, orderId));
            Assert.All(await TicketsAsync(orderId), t => Assert.Equal(TicketStatus.Cancelled, t.Status));

            // The seats stay sold: nothing can be bought for a cancelled screening.
            Assert.Equal(2, (await RowsAsync(screening.Id)).Count(r => r.Status == ReservationStatus.Sold));

            var emails = await factory.WithDbAsync(db =>
                db.OutgoingEmails.AsNoTracking().Where(e => e.OrderId == orderId).ToListAsync(Ct));
            Assert.Contains(emails, e => e.Kind == OutgoingEmailKind.Cancellation);
            Assert.Equal(
                OutgoingEmailStatus.Withdrawn, emails.Single(e => e.Kind == OutgoingEmailKind.Confirmation).Status);
        }
        finally
        {
            // Never leave a Paid order on a Cancelled screening in the shared database.
            await factory.WithDbAsync(db => db.Orders.Where(o => o.Id == orderId && o.Status == OrderStatus.Paid)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Refunded), Ct));
        }
    }

    [Fact]
    public async Task Order_with_a_used_ticket_is_not_cancelled_or_refunded()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var orderId = await BuyAsync(host, screening.Id, pay: true, "I1", "I2");
        var validator = await factory.LoginAsync("validator@seatline.dev");
        var tickets = (await TicketsAsync(orderId)).OrderBy(t => t.Number).ToList();
        Assert.Equal("Valid", (await ScanAsync(host, screening.Id, tickets[0].Id, validator.User.Id)).Result);
        var callsBefore = host.Notifier.CallsFor(screening.Id).Count;

        await UndeliverableAsync(host, orderId);
        await factory.WithDbAsync(db => db.OutgoingEmails.Where(e => e.OrderId == orderId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, OutgoingEmailStatus.Failed), Ct));
        await SweepAsync(host); // the sweeper leaves it alone too

        var order = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Paid, order.Status);
        Assert.Null(order.RefundReason);
        Assert.Null(order.ClosedAt);
        Assert.Equal(0, RefundsOf(host, orderId));
        var after = (await TicketsAsync(orderId)).OrderBy(t => t.Number).ToList();
        Assert.Equal(TicketStatus.Used, after[0].Status);
        Assert.Equal(TicketStatus.Valid, after[1].Status); // the rolled-back cancel left the other ticket live
        Assert.Equal(2, (await RowsAsync(screening.Id)).Count(r => r.Status == ReservationStatus.Sold));
        Assert.Equal(callsBefore, host.Notifier.CallsFor(screening.Id).Count);
        Assert.Contains(factory.Logs.Entries, e => e.Level == LogLevel.Error && e.Message.Contains(orderId.ToString()));
    }

    [Fact]
    public async Task Sweep_skips_paid_orders_with_a_used_ticket()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var orderId = await BuyAsync(host, screening.Id, pay: true, "I3", "I4");
        var validator = await factory.LoginAsync("validator@seatline.dev");
        var tickets = (await TicketsAsync(orderId)).OrderBy(t => t.Number).ToList();
        Assert.Equal("Valid", (await ScanAsync(host, screening.Id, tickets[0].Id, validator.User.Id)).Result);
        await factory.WithDbAsync(db => db.OutgoingEmails.Where(e => e.OrderId == orderId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, OutgoingEmailStatus.Failed), Ct));
        int MentionsOfOrder() => factory.Logs.Entries.Count(e => e.Message.Contains(orderId.ToString()));
        var mentionsBefore = MentionsOfOrder();

        await SweepAsync(host);
        await SweepAsync(host);

        // Not handed to the undeliverable handler at all: no back-off error is logged for it, sweep after sweep.
        Assert.Equal(mentionsBefore, MentionsOfOrder());
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(orderId)).Status);
        Assert.Equal(0, RefundsOf(host, orderId));
        Assert.Equal(TicketStatus.Valid, (await TicketsAsync(orderId)).Single(t => t.Number == 4).Status);
    }

    [Fact]
    public async Task Scan_racing_the_cancel_never_admits_and_refunds()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var validator = await factory.LoginAsync("validator@seatline.dev");
        var admitted = 0;
        var refused = 0;

        for (var i = 1; i <= 12; i++)
        {
            var orderId = await BuyAsync(host, screening.Id, pay: true, $"I{i}");
            var ticket = Assert.Single(await TicketsAsync(orderId));

            var scan = Task.Run(() => ScanAsync(host, screening.Id, ticket.Id, validator.User.Id), Ct);
            var cancel = Task.Run(() => UndeliverableAsync(host, orderId), Ct);
            await Task.WhenAll(scan, cancel);

            var verdict = await scan;
            var order = await OrderAsync(orderId);
            var stored = Assert.Single(await TicketsAsync(orderId));
            if (verdict.Result == "Valid")
            {
                // Admitted: the cancel backed off, nobody is refunded.
                admitted++;
                Assert.Equal(TicketStatus.Used, stored.Status);
                Assert.Equal(OrderStatus.Paid, order.Status);
                Assert.Equal(0, RefundsOf(host, orderId));
            }
            else
            {
                // Refused at the door: the cancel won.
                refused++;
                Assert.Equal("NotValid", verdict.Result);
                Assert.Equal("cancelled", verdict.Reason);
                Assert.Equal(TicketStatus.Cancelled, stored.Status);
                Assert.Equal(OrderStatus.Refunded, order.Status);
                Assert.Equal(1, RefundsOf(host, orderId));
            }
        }

        Assert.Equal(12, admitted + refused);
    }

    [Fact]
    public async Task The_outbox_sender_reports_to_the_payment_handler()
    {
        var host = NewHost();
        await using var scope = host.App.Services.CreateAsyncScope();

        Assert.IsType<PaymentEventHandler>(scope.ServiceProvider.GetRequiredService<IEmailUndeliverableHandler>());
    }

    private sealed class RecordingNotifier : ISeatChangeNotifier
    {
        private readonly ConcurrentQueue<(Guid ScreeningId, IReadOnlyList<SeatStateChange> Changes)> _calls = new();

        public IReadOnlyList<IReadOnlyList<SeatStateChange>> CallsFor(Guid screeningId) =>
            [.. _calls.Where(c => c.ScreeningId == screeningId).Select(c => c.Changes)];

        public Task NotifyAsync(Guid screeningId, IReadOnlyList<SeatStateChange> changes, CancellationToken ct)
        {
            _calls.Enqueue((screeningId, changes));
            return Task.CompletedTask;
        }
    }
}
