using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Seatline.Api.Activity;
using Seatline.Api.Catalog;
using Seatline.Api.Door;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>
/// Cancelling some tickets of a Paid order: the selection and its refusals, the per-seat refund with the remainder
/// rule, closing the order only when no ticket is left outside a refund record, the per-record seat release, and the
/// races with other cancels and door scans.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PartialCancellationTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    /// <summary>A payments host with a recording gateway; each test disposes it (hosts hold file watchers).</summary>
    private sealed record Host(WebApplicationFactory<Program> App, RecordingPaymentGateway Gateway) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => App.DisposeAsync();
    }

    private sealed record Purchase(Guid OrderId, Guid UserId);

    private Host NewHost()
    {
        var gateway = new RecordingPaymentGateway();
        var app = factory.WithPayments(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(gateway);
        });
        return new Host(app, gateway);
    }

    private async Task<ScreeningDto> NewScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
    }

    /// <summary>A new customer buys the seats (with <paramref name="coupon"/> if given); confirmation Sent.</summary>
    private async Task<Purchase> BuyWithCouponAsync(
        Host host, Guid screeningId, string? coupon, params string[] labels)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = users[0].Client;

        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var body = new CheckoutRequest(
            "en", [.. labels.Select(l => new SeatTypeChoice(S(l), DefaultTicketTypes.GeneralId))], coupon);
        var checkoutResponse = await client.PostAsJsonAsync($"/api/holds/{hold.HoldId}/checkout", body, Ct);
        Assert.Equal(HttpStatusCode.OK, checkoutResponse.StatusCode);
        var orderId = (await checkoutResponse.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;

        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var status = await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct);
            Assert.Equal(OrderStatus.Paid, status);
        }

        await factory.WithDbAsync(db => db.OutgoingEmails
            .Where(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Confirmation)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, OutgoingEmailStatus.Sent), Ct));
        return new Purchase(orderId, users[0].UserId);
    }

    private Task<Purchase> BuyAsync(Host host, Guid screeningId, params string[] labels) =>
        BuyWithCouponAsync(host, screeningId, null, labels);

    private static async Task<string?> CancelAsync(Host host, Purchase purchase, params Guid[] ticketIds)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            .CancelByCustomerAsync(purchase.OrderId, purchase.UserId, ticketIds.Length == 0 ? null : ticketIds, Ct);
    }

    private static async Task<string?> BoxOfficeCancelAsync(Host host, Guid orderId, Guid[]? ticketIds)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            .CancelByBoxOfficeAsync(orderId, ticketIds, ActivityActor.System, Ct);
    }

    private static async Task ResumeRefundsAsync(Host host)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OrderLifecycle>().ResumeRefundsAsync(Ct);
    }

    private Task<Order> OrderAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, Ct));

    private Task<List<Ticket>> TicketsAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Tickets.AsNoTracking()
            .Where(t => t.OrderId == orderId).OrderBy(t => t.Row).ThenBy(t => t.Number).ToListAsync(Ct));

    /// <summary>The ticket of that seat in the order.</summary>
    private async Task<Ticket> TicketAsync(Purchase purchase, string label) =>
        Assert.Single(await TicketsAsync(purchase.OrderId), t => t.SeatId == S(label));

    private async Task<Guid> T(Purchase purchase, string label) => (await TicketAsync(purchase, label)).Id;

    private Task<List<OutgoingEmail>> CancellationsAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking()
            .Where(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Cancellation).ToListAsync(Ct));

    private Task<List<SeatReservation>> RowsAsync(Guid screeningId) =>
        factory.WithDbAsync(db => db.SeatReservations.AsNoTracking()
            .Where(r => r.ScreeningId == screeningId).ToListAsync(Ct));

    private static List<RecordingPaymentGateway.RecordedRefund> GatewayRefunds(Host host, Guid orderId) =>
        [.. host.Gateway.Refunds.Where(r => r.PaymentId == $"pi_{orderId:N}")];

    private async Task<TicketVerdictDto> ScanAsync(Host host, Guid screeningId, Guid ticketId, Guid staffId)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        var code = scope.ServiceProvider.GetRequiredService<TicketCodes>().Create(ticketId);
        var verdict = await scope.ServiceProvider.GetRequiredService<DoorValidation>()
            .ValidateAsync(screeningId, code, staffId, Ct);
        return verdict ?? throw new InvalidOperationException("The screening was not found.");
    }

    private async Task<HttpStatusCode> HoldByAnotherCustomerAsync(Guid screeningId, params string[] labels)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = users[0].Client;
        var response = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        return response.StatusCode;
    }

    private async Task<Coupon> AddCouponAsync()
    {
        var coupon = new Coupon
        {
            Id = Guid.NewGuid(),
            Code = "P" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(),
            Kind = CouponKind.Percent,
            Value = 10,
            MaxUses = 10,
            Active = true,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        await factory.WithDbAsync(async db =>
        {
            db.Coupons.Add(coupon);
            await db.SaveChangesAsync(Ct);
        });
        return coupon;
    }

    private Task<int> ActiveUsesAsync(Guid couponId) => factory.WithDbAsync(db => new CouponRules(
        db, TimeProvider.System, Options.Create(new ScreeningOptions())).ActiveUses(couponId).CountAsync(Ct));

    /// <summary>Makes every delete of this hold's reservation rows fail until the handle is disposed.</summary>
    private async Task<IAsyncDisposable> FailReleaseOfHoldAsync(Guid holdId)
    {
        // Identifiers and a Guid literal from the test itself (DDL cannot take parameters).
        var name = $"test_fail_partial_release_{holdId:N}";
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

    [Fact]
    public async Task Customer_cancels_one_of_two_seats()
    {
        await using var host = NewHost();
        var screening = await NewScreeningAsync();
        var coupon = await AddCouponAsync();
        var purchase = await BuyWithCouponAsync(host, screening.Id, coupon.Code, "J14", "J15");
        var j15 = await TicketAsync(purchase, "J15");

        Assert.Null(await CancelAsync(host, purchase, j15.Id));

        var order = await OrderAsync(purchase.OrderId);
        Assert.Equal(OrderStatus.Paid, order.Status);
        Assert.Null(order.RefundReason);
        Assert.Null(order.ClosedAt);
        var record = Assert.Single(await factory.RefundsOfAsync(purchase.OrderId));
        Assert.Equal(j15.PaidPrice, record.Amount);
        Assert.Equal(RefundReasons.CustomerCancelled, record.Reason);
        Assert.Equal(RefundStatus.Refunded, record.Status);
        Assert.False(record.ClosesOrder);
        var cancelled = await TicketAsync(purchase, "J15");
        Assert.Equal(TicketStatus.Cancelled, cancelled.Status);
        Assert.Equal(record.Id, cancelled.RefundId);
        var kept = await TicketAsync(purchase, "J14");
        Assert.Equal(TicketStatus.Valid, kept.Status);
        Assert.Null(kept.RefundId);

        var refund = Assert.Single(GatewayRefunds(host, purchase.OrderId));
        Assert.Equal(j15.PaidPrice, refund.Amount);
        Assert.Equal(record.IdempotencyKey, refund.IdempotencyKey);

        var rows = await RowsAsync(screening.Id);
        Assert.DoesNotContain(rows, r => r.SeatId == S("J15"));
        Assert.Equal(ReservationStatus.Sold, Assert.Single(rows, r => r.SeatId == S("J14")).Status);
        Assert.Equal(HttpStatusCode.Created, await HoldByAnotherCustomerAsync(screening.Id, "J15"));
        Assert.Equal(HttpStatusCode.Conflict, await HoldByAnotherCustomerAsync(screening.Id, "J14"));

        Assert.Equal(record.Id, Assert.Single(await CancellationsAsync(purchase.OrderId)).RefundId);
        Assert.Equal(1, await ActiveUsesAsync(coupon.Id));
    }

    [Fact]
    public async Task Second_cancel_takes_the_rest_and_closes_the_order()
    {
        await using var host = NewHost();
        var screening = await NewScreeningAsync();
        var coupon = await AddCouponAsync();
        var purchase = await BuyWithCouponAsync(host, screening.Id, coupon.Code, "J14", "J15");
        Assert.Null(await CancelAsync(host, purchase, await T(purchase, "J15")));

        Assert.Null(await CancelAsync(host, purchase));

        var order = await OrderAsync(purchase.OrderId);
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal(RefundReasons.CustomerCancelled, order.RefundReason);
        Assert.NotNull(order.ClosedAt);
        var records = await factory.RefundsOfAsync(purchase.OrderId);
        Assert.Equal(2, records.Count);
        Assert.False(records[0].ClosesOrder);
        Assert.True(records[1].ClosesOrder);
        Assert.Equal(order.Amount - records[0].Amount, records[1].Amount);
        Assert.Equal(order.Amount, records.Sum(r => r.Amount));
        Assert.All(records, r => Assert.Equal(RefundStatus.Refunded, r.Status));
        var j14 = await TicketAsync(purchase, "J14");
        Assert.Equal(TicketStatus.Cancelled, j14.Status);
        Assert.Equal(records[1].Id, j14.RefundId);
        Assert.Equal(0, await ActiveUsesAsync(coupon.Id));
        var cancellations = await CancellationsAsync(purchase.OrderId);
        Assert.Equal(2, cancellations.Count);
        Assert.Equal(records.Select(r => (Guid?)r.Id).Order(), cancellations.Select(e => e.RefundId).Order());
        Assert.Empty(await RowsAsync(screening.Id));
        Assert.Equal(order.Amount, GatewayRefunds(host, purchase.OrderId).Sum(r => r.Amount));

        Assert.Equal(CancelRefusals.NotPaid, await CancelAsync(host, purchase));
    }

    [Fact]
    public async Task Last_cancel_refunds_the_remainder_to_the_cent()
    {
        await using var host = NewHost();
        var screening = await NewScreeningAsync();
        var coupon = await AddCouponAsync();
        var purchase = await BuyWithCouponAsync(host, screening.Id, coupon.Code, "F1", "F2", "F3");

        foreach (var label in new[] { "F1", "F2", "F3" })
        {
            Assert.Null(await CancelAsync(host, purchase, await T(purchase, label)));
        }

        var order = await OrderAsync(purchase.OrderId);
        Assert.Equal(OrderStatus.Refunded, order.Status);
        var sent = GatewayRefunds(host, purchase.OrderId);
        Assert.Equal(3, sent.Count);
        Assert.Equal(order.Amount, sent.Sum(r => r.Amount));
        Assert.Equal(order.Amount - sent[0].Amount - sent[1].Amount, sent[2].Amount);
        var tickets = await TicketsAsync(purchase.OrderId);
        Assert.Equal(tickets.Single(t => t.SeatId == S("F1")).PaidPrice, sent[0].Amount);
        Assert.Equal(tickets.Single(t => t.SeatId == S("F2")).PaidPrice, sent[1].Amount);
    }

    [Fact]
    public async Task Selected_ticket_refusals()
    {
        await using var host = NewHost();
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(host, screening.Id, "G1", "G2", "G3");
        var validator = await factory.LoginAsync("validator@seatline.dev");
        var used = await T(purchase, "G1");
        var cancelled = await T(purchase, "G2");
        var valid = await T(purchase, "G3");
        Assert.Equal("Valid", (await ScanAsync(host, screening.Id, used, validator.User.Id)).Result);
        Assert.Null(await CancelAsync(host, purchase, cancelled));
        var records = await factory.RefundsOfAsync(purchase.OrderId);
        var calls = host.Gateway.Refunds.Count;

        Assert.Equal(CancelRefusals.TicketUsed, await CancelAsync(host, purchase, used));
        Assert.Equal(CancelRefusals.AlreadyCancelled, await CancelAsync(host, purchase, cancelled));
        Assert.Equal(CancelRefusals.UnknownTicket, await CancelAsync(host, purchase, Guid.NewGuid()));
        Assert.Equal(CancelRefusals.UnknownTicket, await CancelAsync(host, purchase, valid, Guid.NewGuid()));
        Assert.Equal(CancelRefusals.TicketUsed, await CancelAsync(host, purchase, valid, used));
        Assert.Equal(CancelRefusals.AlreadyCancelled, await CancelAsync(host, purchase, valid, cancelled));

        Assert.Equal(TicketStatus.Valid, (await TicketAsync(purchase, "G3")).Status);
        Assert.Null((await TicketAsync(purchase, "G3")).RefundId);
        Assert.Equal(TicketStatus.Used, (await TicketAsync(purchase, "G1")).Status);
        Assert.Equal(records.Count, (await factory.RefundsOfAsync(purchase.OrderId)).Count);
        Assert.Equal(calls, host.Gateway.Refunds.Count);
        Assert.Single(await CancellationsAsync(purchase.OrderId));
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(purchase.OrderId)).Status);

        // A ticket of another order is unknown to this one, and neither order changes.
        var other = await BuyAsync(host, screening.Id, "G5");
        Assert.Equal(CancelRefusals.UnknownTicket, await CancelAsync(host, purchase, await T(other, "G5")));
        Assert.Equal(TicketStatus.Valid, (await TicketAsync(other, "G5")).Status);
    }

    [Fact]
    public async Task Used_tickets_do_not_block_cancelling_the_valid_ones()
    {
        await using var host = NewHost();
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(host, screening.Id, "H1", "H2", "H3", "H4");
        var validator = await factory.LoginAsync("validator@seatline.dev");
        foreach (var label in new[] { "H1", "H2", "H3" })
        {
            Assert.Equal(
                "Valid", (await ScanAsync(host, screening.Id, await T(purchase, label), validator.User.Id)).Result);
        }

        Assert.Null(await BoxOfficeCancelAsync(host, purchase.OrderId, null));

        var h4 = await TicketAsync(purchase, "H4");
        Assert.Equal(TicketStatus.Cancelled, h4.Status);
        var record = Assert.Single(await factory.RefundsOfAsync(purchase.OrderId));
        Assert.Equal(h4.PaidPrice, record.Amount);
        Assert.Equal(RefundReasons.BoxOfficeCancelled, record.Reason);
        Assert.False(record.ClosesOrder);
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(purchase.OrderId)).Status);
        var rows = await RowsAsync(screening.Id);
        Assert.DoesNotContain(rows, r => r.SeatId == S("H4"));
        Assert.Equal(3, rows.Count(r => r.Status == ReservationStatus.Sold));

        // Only Used tickets are left: nothing to cancel.
        Assert.Equal(CancelRefusals.TicketUsed, await BoxOfficeCancelAsync(host, purchase.OrderId, null));
    }

    [Fact]
    public async Task Duplicate_ids_count_once()
    {
        await using var host = NewHost();
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(host, screening.Id, "J14", "J15");
        var j15 = await TicketAsync(purchase, "J15");

        Assert.Null(await CancelAsync(host, purchase, j15.Id, j15.Id));

        var record = Assert.Single(await factory.RefundsOfAsync(purchase.OrderId));
        Assert.Equal(j15.PaidPrice, record.Amount);
        Assert.False(record.ClosesOrder);
        Assert.Single(await TicketsAsync(purchase.OrderId), t => t.RefundId == record.Id);
        Assert.Equal(j15.PaidPrice, Assert.Single(GatewayRefunds(host, purchase.OrderId)).Amount);
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(purchase.OrderId)).Status);
    }

    [Fact]
    public async Task Parallel_cancels_of_the_same_seat_refund_once()
    {
        await using var host = NewHost();
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(host, screening.Id, "J14", "J15");
        var j15 = await T(purchase, "J15");

        var results = await Task.WhenAll(
            Enumerable.Range(0, 10).Select(_ => Task.Run(() => CancelAsync(host, purchase, j15), Ct)));

        Assert.Single(results, r => r is null);
        Assert.All(results.Where(r => r is not null), r => Assert.Equal(CancelRefusals.AlreadyCancelled, r));
        Assert.Single(await factory.RefundsOfAsync(purchase.OrderId));
        Assert.Single(GatewayRefunds(host, purchase.OrderId));
        Assert.Single(await CancellationsAsync(purchase.OrderId));
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(purchase.OrderId)).Status);
    }

    [Fact]
    public async Task Parallel_cancels_of_different_seats_both_refund()
    {
        await using var host = NewHost();
        var screening = await NewScreeningAsync();
        var coupon = await AddCouponAsync();
        var purchase = await BuyWithCouponAsync(host, screening.Id, coupon.Code, "J14", "J15");
        var j14 = await T(purchase, "J14");
        var j15 = await T(purchase, "J15");

        var results = await Task.WhenAll(
            Task.Run(() => CancelAsync(host, purchase, j14), Ct),
            Task.Run(() => CancelAsync(host, purchase, j15), Ct));

        Assert.All(results, Assert.Null);
        var order = await OrderAsync(purchase.OrderId);
        var records = await factory.RefundsOfAsync(purchase.OrderId);
        Assert.Equal(2, records.Count);
        Assert.Single(records, r => r.ClosesOrder);
        Assert.Equal(order.Amount, records.Sum(r => r.Amount));
        Assert.Equal(order.Amount, GatewayRefunds(host, purchase.OrderId).Sum(r => r.Amount));
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Empty(await RowsAsync(screening.Id));
    }

    [Fact]
    public async Task Cancel_racing_a_door_scan_on_the_selected_seat()
    {
        await using var host = NewHost();
        var screening = await NewScreeningAsync();
        var validator = await factory.LoginAsync("validator@seatline.dev");
        var cancelled = 0;
        var admitted = 0;

        for (var i = 1; i <= 20; i++)
        {
            var purchase = await BuyAsync(host, screening.Id, $"A{i}", $"B{i}");
            var a = await T(purchase, $"A{i}");

            var scan = Task.Run(() => ScanAsync(host, screening.Id, a, validator.User.Id), Ct);
            var cancel = Task.Run(() => CancelAsync(host, purchase, a), Ct);
            await Task.WhenAll(scan, cancel);

            var verdict = await scan;
            var refusal = await cancel;
            var records = await factory.RefundsOfAsync(purchase.OrderId);
            var stored = await TicketAsync(purchase, $"A{i}");
            if (refusal is null)
            {
                cancelled++;
                Assert.Equal("NotValid", verdict.Result);
                Assert.Equal("cancelled", verdict.Reason);
                Assert.Equal(TicketStatus.Cancelled, stored.Status);
                Assert.Single(records);
                Assert.Single(GatewayRefunds(host, purchase.OrderId));
            }
            else
            {
                admitted++;
                Assert.Equal(CancelRefusals.TicketUsed, refusal);
                Assert.Equal("Valid", verdict.Result);
                Assert.Equal(TicketStatus.Used, stored.Status);
                Assert.Empty(records);
                Assert.Empty(GatewayRefunds(host, purchase.OrderId));
            }

            Assert.Equal(TicketStatus.Valid, (await TicketAsync(purchase, $"B{i}")).Status);
            Assert.Equal(OrderStatus.Paid, (await OrderAsync(purchase.OrderId)).Status);
        }

        Assert.Equal(20, cancelled + admitted);
    }

    [Fact]
    public async Task New_cancel_while_an_earlier_refund_is_pending()
    {
        await using var host = NewHost();
        var screening = await NewScreeningAsync();
        var coupon = await AddCouponAsync();
        var purchase = await BuyWithCouponAsync(host, screening.Id, coupon.Code, "C1", "C2");
        host.Gateway.FailNextRefund = true;

        Assert.Null(await CancelAsync(host, purchase, await T(purchase, "C1")));
        var first = Assert.Single(await factory.RefundsOfAsync(purchase.OrderId));
        Assert.Equal(RefundStatus.Pending, first.Status);
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(purchase.OrderId)).Status);

        Assert.Null(await CancelAsync(host, purchase, await T(purchase, "C2")));
        var order = await OrderAsync(purchase.OrderId);
        Assert.Equal(OrderStatus.Refunding, order.Status);
        var records = await factory.RefundsOfAsync(purchase.OrderId);
        Assert.Equal(2, records.Count);
        Assert.Equal(order.Amount - first.Amount, records[1].Amount);
        Assert.True(records[1].ClosesOrder);

        await ResumeRefundsAsync(host);

        Assert.All(await factory.RefundsOfAsync(purchase.OrderId), r => Assert.Equal(RefundStatus.Refunded, r.Status));
        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(purchase.OrderId)).Status);
        var sent = GatewayRefunds(host, purchase.OrderId);
        Assert.Equal(2, sent.Count(r => r.IdempotencyKey == first.IdempotencyKey));
        Assert.Equal(1, sent.Count(r => r.IdempotencyKey == records[1].IdempotencyKey));
    }

    [Fact]
    public async Task Transient_gateway_failure_leaves_the_record_pending_until_resumed()
    {
        await using var host = NewHost();
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(host, screening.Id, "C5", "C6");
        host.Gateway.FailNextRefundTransiently = true;

        Assert.Null(await CancelAsync(host, purchase));

        var record = Assert.Single(await factory.RefundsOfAsync(purchase.OrderId));
        Assert.Equal(RefundStatus.Pending, record.Status);
        Assert.Equal(OrderStatus.Refunding, (await OrderAsync(purchase.OrderId)).Status);

        await ResumeRefundsAsync(host);

        Assert.Equal(RefundStatus.Refunded, Assert.Single(await factory.RefundsOfAsync(purchase.OrderId)).Status);
        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(purchase.OrderId)).Status);
        var sent = GatewayRefunds(host, purchase.OrderId);
        Assert.Equal(2, sent.Count);
        Assert.All(sent, r => Assert.Equal(record.IdempotencyKey, r.IdempotencyKey));
    }

    [Fact]
    public async Task Sweeper_closes_a_refunding_order_left_without_a_pending_record()
    {
        await using var host = NewHost();
        var screening = await NewScreeningAsync();
        var closable = await BuyAsync(host, screening.Id, "D1", "D2");
        Assert.Null(await CancelAsync(host, closable));
        await factory.WithDbAsync(db => db.Orders.Where(o => o.Id == closable.OrderId).ExecuteUpdateAsync(
            s => s.SetProperty(o => o.Status, OrderStatus.Refunding)
                .SetProperty(o => o.ClosedAt, (DateTimeOffset?)null),
            Ct));

        // Refunding with a ticket outside any refund record: cannot be closed by the rule, so staff are told.
        var stuck = await BuyAsync(host, screening.Id, "D4");
        await factory.WithDbAsync(db => db.Orders.Where(o => o.Id == stuck.OrderId).ExecuteUpdateAsync(
            s => s.SetProperty(o => o.Status, OrderStatus.Refunding)
                .SetProperty(o => o.RefundReason, RefundReasons.CustomerCancelled),
            Ct));
        try
        {
            await ResumeRefundsAsync(host);

            var closed = await OrderAsync(closable.OrderId);
            Assert.Equal(OrderStatus.Refunded, closed.Status);
            Assert.NotNull(closed.ClosedAt);
            Assert.Equal(OrderStatus.Refunding, (await OrderAsync(stuck.OrderId)).Status);
            // Reported once, not on every sweep.
            await ResumeRefundsAsync(host);
            Assert.Single(
                factory.Logs.Entries,
                e => e.Level == LogLevel.Error
                    && e.Message.Contains(stuck.OrderId.ToString(), StringComparison.Ordinal));
            Assert.Single(GatewayRefunds(host, closable.OrderId));
            Assert.Empty(GatewayRefunds(host, stuck.OrderId));
        }
        finally
        {
            // Leave no Refunding order without a record behind in the shared database.
            await factory.WithDbAsync(db => db.Orders.Where(o => o.Id == stuck.OrderId).ExecuteUpdateAsync(
                s => s.SetProperty(o => o.Status, OrderStatus.Paid)
                    .SetProperty(o => o.RefundReason, (string?)null)));
        }
    }

    [Fact]
    public async Task Screening_cancel_after_a_partial_cancel_refunds_the_rest()
    {
        await using var host = NewHost();
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(host, screening.Id, "E1", "E2", "E3");
        var validator = await factory.LoginAsync("validator@seatline.dev");
        Assert.Null(await CancelAsync(host, purchase, await T(purchase, "E1")));
        var first = Assert.Single(await factory.RefundsOfAsync(purchase.OrderId));
        Assert.Equal(
            "Valid", (await ScanAsync(host, screening.Id, await T(purchase, "E2"), validator.User.Id)).Result);

        await factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screening.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Cancelled), Ct));
        try
        {
            await using (var scope = host.App.Services.CreateAsyncScope())
            {
                Assert.True(await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                    .CancelForScreeningAsync(purchase.OrderId, Ct));
            }

            var order = await OrderAsync(purchase.OrderId);
            Assert.Equal(OrderStatus.Refunded, order.Status);
            Assert.Equal(RefundReasons.ScreeningCancelled, order.RefundReason);
            var records = await factory.RefundsOfAsync(purchase.OrderId);
            Assert.Equal(2, records.Count);
            var second = records[1];
            Assert.Equal(RefundReasons.ScreeningCancelled, second.Reason);
            Assert.Equal(order.Amount - first.Amount, second.Amount);
            Assert.True(second.ClosesOrder);
            var e2 = await TicketAsync(purchase, "E2");
            var e3 = await TicketAsync(purchase, "E3");
            Assert.Equal(TicketStatus.Used, e2.Status);
            Assert.Equal(second.Id, e2.RefundId);
            Assert.Equal(TicketStatus.Cancelled, e3.Status);
            Assert.Equal(second.Id, e3.RefundId);
            Assert.Equal(first.Id, (await TicketAsync(purchase, "E1")).RefundId);

            var rows = await RowsAsync(screening.Id);
            Assert.DoesNotContain(rows, r => r.SeatId == S("E1"));
            Assert.Equal(ReservationStatus.Sold, Assert.Single(rows, r => r.SeatId == S("E2")).Status);
            Assert.Equal(ReservationStatus.Sold, Assert.Single(rows, r => r.SeatId == S("E3")).Status);
            Assert.Equal(order.Amount, GatewayRefunds(host, purchase.OrderId).Sum(r => r.Amount));
        }
        finally
        {
            await factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screening.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Scheduled)));
        }
    }

    [Fact]
    public async Task Sweeper_releases_only_the_cancelled_seats()
    {
        await using var host = NewHost();
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(host, screening.Id, "J14", "J15");
        var holdId = (await OrderAsync(purchase.OrderId)).HoldId;

        await using (await FailReleaseOfHoldAsync(holdId))
        {
            Assert.Null(await CancelAsync(host, purchase, await T(purchase, "J15")));
            Assert.Equal(2, (await RowsAsync(screening.Id)).Count(r => r.Status == ReservationStatus.Sold));
        }

        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<OrderLifecycle>().ReleaseCancelledSeatsAsync(Ct);
        }

        var rows = await RowsAsync(screening.Id);
        Assert.DoesNotContain(rows, r => r.SeatId == S("J15"));
        Assert.Equal(ReservationStatus.Sold, Assert.Single(rows, r => r.SeatId == S("J14")).Status);
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(purchase.OrderId)).Status);
        Assert.Equal(TicketStatus.Valid, (await TicketAsync(purchase, "J14")).Status);
        Assert.Equal(RefundStatus.Refunded, Assert.Single(await factory.RefundsOfAsync(purchase.OrderId)).Status);
    }

    [Fact]
    public async Task The_cap_on_the_refund_amount_is_logged_as_a_warning()
    {
        await using var host = NewHost();
        var purchase = await BuyAsync(host, (await NewScreeningAsync()).Id, "H1", "H2");
        var order = await OrderAsync(purchase.OrderId);
        var first = await TicketAsync(purchase, "H1");
        // A corrupt price, higher than the whole order: the record may never exceed what is left to refund.
        await factory.WithDbAsync(db => db.Tickets.Where(t => t.Id == first.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.PaidPrice, order.Amount + 5m), Ct));

        Assert.Null(await CancelAsync(host, purchase, first.Id));

        var record = Assert.Single(await factory.RefundsOfAsync(purchase.OrderId));
        Assert.Equal(order.Amount, record.Amount);
        Assert.Contains(
            factory.Logs.Entries,
            e => e.Level == LogLevel.Warning
                && e.Message.Contains(purchase.OrderId.ToString(), StringComparison.Ordinal));
        // Close the order again (the remainder is 0).
        Assert.Null(await CancelAsync(host, purchase));
        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(purchase.OrderId)).Status);
    }
}
