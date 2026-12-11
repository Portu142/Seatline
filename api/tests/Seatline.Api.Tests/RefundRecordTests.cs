using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Seatline.Api.Catalog;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>Every refund runs through a refund record: the gateway gets the record's stored key and amount.</summary>
[Collection(ApiCollection.Name)]
public sealed class RefundRecordTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private (WebApplicationFactory<Program> App, RecordingPaymentGateway Gateway) NewHost()
    {
        var gateway = new RecordingPaymentGateway();
        var app = factory.WithPayments(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(gateway);
        });
        return (app, gateway);
    }

    private async Task<ScreeningDto> NewScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
    }

    private async Task<(Guid HoldId, Guid OrderId, Guid UserId)> CheckoutAsync(
        Guid screeningId, string[] labels)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = users[0].Client;
        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var body = new CheckoutRequest(
            "en", [.. labels.Select(l => new SeatTypeChoice(S(l), DefaultTicketTypes.GeneralId))], null);
        var checkout = await client.PostAsJsonAsync($"/api/holds/{hold.HoldId}/checkout", body, Ct);
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        return (hold.HoldId, (await checkout.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId, users[0].UserId);
    }

    private async Task<(Guid OrderId, Guid UserId)> BuyAsync(
        WebApplicationFactory<Program> host, Guid screeningId, params string[] labels)
    {
        var (_, orderId, userId) = await CheckoutAsync(screeningId, labels);
        Assert.Equal(OrderStatus.Paid, await PaidAsync(host, orderId));
        await factory.WithDbAsync(db => db.OutgoingEmails
            .Where(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Confirmation)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, OutgoingEmailStatus.Sent), Ct));
        return (orderId, userId);
    }

    private static async Task<OrderStatus> PaidAsync(WebApplicationFactory<Program> host, Guid orderId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct);
    }

    private static async Task<string?> CustomerCancelAsync(WebApplicationFactory<Program> host, Guid orderId, Guid userId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            .CancelByCustomerAsync(orderId, userId, Ct);
    }

    private static async Task<OrderStatus> CompleteAsync(WebApplicationFactory<Program> host, Guid refundId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>().CompleteRefundAsync(refundId, Ct);
    }

    private static List<RecordingPaymentGateway.RecordedRefund> RefundsOf(RecordingPaymentGateway gateway, Guid orderId) =>
        [.. gateway.Refunds.Where(r => r.PaymentId == $"pi_{orderId:N}")];

    private Task<Order> OrderAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, Ct));

    /// <summary>Turns a Paid order into a Refunding one with the given Pending records, as a backfill or crash leaves it.</summary>
    private async Task<List<Refund>> MakeRefundingAsync(Guid orderId, params (decimal Amount, string Key)[] records)
    {
        var now = DateTimeOffset.UtcNow;
        var made = records.Select((r, i) => new Refund
        {
            Id = Guid.CreateVersion7(now.AddMilliseconds(i)),
            OrderId = orderId,
            Amount = r.Amount,
            Reason = RefundReasons.BoxOfficeCancelled,
            Status = RefundStatus.Pending,
            IdempotencyKey = r.Key,
            ClosesOrder = true,
            CreatedAt = now.AddMilliseconds(i),
        }).ToList();
        await factory.WithDbAsync(async db =>
        {
            db.Refunds.AddRange(made);
            await db.SaveChangesAsync(Ct);
            await db.Orders.Where(o => o.Id == orderId).ExecuteUpdateAsync(
                s => s.SetProperty(o => o.Status, OrderStatus.Refunding)
                    .SetProperty(o => o.RefundReason, RefundReasons.BoxOfficeCancelled), Ct);
        });
        return made;
    }

    [Fact]
    public async Task Customer_cancel_creates_one_record_with_its_own_key()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var (orderId, userId) = await BuyAsync(host, screening.Id, "A1", "A2");

        Assert.Null(await CustomerCancelAsync(host, orderId, userId));

        var order = await OrderAsync(orderId);
        var record = Assert.Single(await factory.RefundsOfAsync(orderId));
        Assert.Equal(order.Amount, record.Amount);
        Assert.Equal(RefundReasons.CustomerCancelled, record.Reason);
        Assert.Equal(RefundStatus.Refunded, record.Status);
        Assert.NotNull(record.CompletedAt);
        Assert.True(record.ClosesOrder);
        Assert.Equal(Refund.KeyFor(record.Id), record.IdempotencyKey);
        var tickets = await factory.WithDbAsync(db => db.Tickets.AsNoTracking().Where(t => t.OrderId == orderId).ToListAsync(Ct));
        Assert.Equal(2, tickets.Count);
        Assert.All(tickets, t => Assert.Equal(record.Id, t.RefundId));
        var sent = Assert.Single(RefundsOf(gateway, orderId));
        Assert.Equal(record.IdempotencyKey, sent.IdempotencyKey);
        Assert.Equal(record.Amount, sent.Amount);
        var email = await factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking()
            .SingleAsync(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Cancellation, Ct));
        Assert.Equal(record.Id, email.RefundId);
        Assert.Equal(OrderStatus.Refunded, order.Status);
    }

    [Fact]
    public async Task Payment_time_refund_creates_a_record_without_tickets()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var (holdId, orderId, _) = await CheckoutAsync(screening.Id, ["C1", "C2"]);
        await factory.WithDbAsync(db => db.SeatReservations.Where(r => r.HoldId == holdId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)), Ct));
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using (var other = users[0].Client)
        {
            var take = await other.PostAsJsonAsync(
                $"/api/screenings/{screening.Id}/holds", new CreateHoldRequest([S("C2"), S("C3")]), Ct);
            Assert.Equal(HttpStatusCode.Created, take.StatusCode);
        }

        Assert.Equal(OrderStatus.Refunded, await PaidAsync(host, orderId));
        Assert.Equal(OrderStatus.Refunded, await PaidAsync(host, orderId));

        var order = await OrderAsync(orderId);
        var record = Assert.Single(await factory.RefundsOfAsync(orderId));
        Assert.Equal(RefundReasons.SeatsTaken, record.Reason);
        Assert.Equal(order.Amount, record.Amount);
        Assert.Equal(RefundStatus.Refunded, record.Status);
        Assert.False(await factory.WithDbAsync(db => db.Tickets.AnyAsync(t => t.RefundId == record.Id, Ct)));
        var sent = Assert.Single(RefundsOf(gateway, orderId));
        Assert.Equal(record.IdempotencyKey, sent.IdempotencyKey);
        Assert.Equal(record.Amount, sent.Amount);
    }

    [Fact]
    public async Task Pending_record_is_resumed_with_the_same_key_and_amount()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var (orderId, userId) = await BuyAsync(host, screening.Id, "A3");
        gateway.FailNextRefund = true;

        Assert.Null(await CustomerCancelAsync(host, orderId, userId));

        Assert.Equal(OrderStatus.Refunding, (await OrderAsync(orderId)).Status);
        Assert.Equal(RefundStatus.Pending, Assert.Single(await factory.RefundsOfAsync(orderId)).Status);

        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<OrderLifecycle>().ResumeRefundsAsync(Ct);
        }

        var record = Assert.Single(await factory.RefundsOfAsync(orderId));
        Assert.Equal(RefundStatus.Refunded, record.Status);
        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(orderId)).Status);
        var calls = RefundsOf(gateway, orderId);
        Assert.Equal(2, calls.Count);
        Assert.All(calls, c =>
        {
            Assert.Equal(record.IdempotencyKey, c.IdempotencyKey);
            Assert.Equal(record.Amount, c.Amount);
        });
    }

    [Fact]
    public async Task A_stored_key_is_sent_as_is()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var (orderId, _) = await BuyAsync(host, screening.Id, "A4");
        var order = await OrderAsync(orderId);
        await MakeRefundingAsync(orderId, (order.Amount, $"refund-{orderId}"));

        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>().ResumeRefundAsync(orderId, Ct);
        }

        var sent = Assert.Single(RefundsOf(gateway, orderId));
        Assert.Equal($"refund-{orderId}", sent.IdempotencyKey);
        Assert.Equal(order.Amount, sent.Amount);
        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(orderId)).Status);
    }

    [Fact]
    public async Task Order_closes_only_when_no_record_is_pending()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var (orderId, _) = await BuyAsync(host, screening.Id, "A5", "A6");
        var order = await OrderAsync(orderId);
        var half = order.Amount / 2;
        var records = await MakeRefundingAsync(
            orderId, (half, $"refund-{Guid.NewGuid()}"), (order.Amount - half, $"refund-{Guid.NewGuid()}"));

        Assert.Equal(OrderStatus.Refunding, await CompleteAsync(host, records[0].Id));
        var mid = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Refunding, mid.Status);
        Assert.Null(mid.ClosedAt);

        Assert.Equal(OrderStatus.Refunded, await CompleteAsync(host, records[1].Id));
        var done = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Refunded, done.Status);
        Assert.NotNull(done.ClosedAt);
        Assert.Equal(2, RefundsOf(gateway, orderId).Count);
    }

    [Fact]
    public async Task A_repeated_Paid_event_completes_only_the_payment_time_record()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var (orderId, _) = await BuyAsync(host, screening.Id, "B1", "B2", "B3");
        var order = await OrderAsync(orderId);
        var half = order.Amount / 2;
        var records = await MakeRefundingAsync(
            orderId, (half, $"refund-{Guid.NewGuid()}"), (order.Amount - half, $"refund-{Guid.NewGuid()}"));
        var cancelRecord = records[0];
        var paymentTimeRecord = records[1];
        // The first record is a cancel's: a ticket of the order points at it.
        await factory.WithDbAsync(db => db.Tickets
            .Where(t => t.OrderId == orderId && t.Row == "B" && t.Number == 1)
            .ExecuteUpdateAsync(
                s => s.SetProperty(t => t.Status, TicketStatus.Cancelled).SetProperty(t => t.RefundId, cancelRecord.Id), Ct));

        Assert.Equal(OrderStatus.Refunding, await PaidAsync(host, orderId));

        var sent = Assert.Single(RefundsOf(gateway, orderId));
        Assert.Equal(paymentTimeRecord.IdempotencyKey, sent.IdempotencyKey);
        var after = await factory.RefundsOfAsync(orderId);
        Assert.Equal(RefundStatus.Pending, after.Single(r => r.Id == cancelRecord.Id).Status);
        Assert.Equal(RefundStatus.Refunded, after.Single(r => r.Id == paymentTimeRecord.Id).Status);
        Assert.Equal(OrderStatus.Refunding, (await OrderAsync(orderId)).Status);

        // The sweeper's path still completes the cancel's record.
        Assert.Equal(OrderStatus.Refunded, await CompleteAsync(host, cancelRecord.Id));
        Assert.Equal(2, RefundsOf(gateway, orderId).Count);
    }

    [Fact]
    public async Task Zero_amount_record_completes_without_the_gateway()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var (orderId, _) = await BuyAsync(host, screening.Id, "A7");
        var records = await MakeRefundingAsync(orderId, (0m, $"refund-{Guid.NewGuid()}"));

        Assert.Equal(OrderStatus.Refunded, await CompleteAsync(host, records[0].Id));

        Assert.Equal(RefundStatus.Refunded, Assert.Single(await factory.RefundsOfAsync(orderId)).Status);
        Assert.Empty(RefundsOf(gateway, orderId));
    }
}
