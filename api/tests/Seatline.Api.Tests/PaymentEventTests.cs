using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Seatline.Api.Catalog;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class PaymentEventTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private async Task<ScreeningDto> NewScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
    }

    private (WebApplicationFactory<Program> Host, RecordingPaymentGateway Gateway) NewHost()
    {
        var gateway = new RecordingPaymentGateway();
        var host = factory.WithPayments(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(gateway);
        });
        return (host, gateway);
    }

    private static HttpClient ClientOf(WebApplicationFactory<Program> host, HttpClient signedIn)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = signedIn.DefaultRequestHeaders.Authorization;
        return client;
    }

    private static async Task<HoldDto> HoldOkAsync(HttpClient client, Guid screeningId, params string[] labels)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
    }

    private static async Task<Guid> CheckoutOkAsync(HttpClient client, Guid holdId)
    {
        var response = await client.PostAsync($"/api/holds/{holdId}/checkout", null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;
    }

    private Task ExpireHoldAsync(Guid holdId) =>
        factory.WithDbAsync(db => db.SeatReservations
            .Where(r => r.HoldId == holdId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)), Ct));

    private static async Task<OrderStatus> PaidAsync(WebApplicationFactory<Program> host, Guid orderId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct);
    }

    private static async Task ExpiredAsync(WebApplicationFactory<Program> host, Guid orderId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>().HandleExpiredAsync(orderId, Ct);
    }

    private static async Task ResumeRefundAsync(WebApplicationFactory<Program> host, Guid orderId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>().ResumeRefundAsync(orderId, Ct);
    }

    private Task<Order> OrderAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, Ct));

    private Task<List<SeatReservation>> RowsAsync(Guid screeningId) =>
        factory.WithDbAsync(db => db.SeatReservations.AsNoTracking()
            .Where(r => r.ScreeningId == screeningId).ToListAsync(Ct));

    private static async Task<Dictionary<Guid, string>> SeatStatesAsync(HttpClient client, Guid screeningId)
    {
        var map = await client.GetFromJsonAsync<SeatMapDto>($"/api/screenings/{screeningId}/seats", Ct);
        return map!.Seats.ToDictionary(s => s.Id, s => s.State);
    }

    [Fact]
    public async Task Paid_with_a_live_hold_sells_the_seats()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "A1", "A2");
        var orderId = await CheckoutOkAsync(client, hold.HoldId);

        var status = await PaidAsync(host, orderId);

        Assert.Equal(OrderStatus.Paid, status);
        var order = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Paid, order.Status);
        Assert.NotNull(order.PaidAt);
        Assert.Equal($"pi_{orderId:N}", order.ProviderPaymentId);
        Assert.Null(order.RefundReason);
        var states = await SeatStatesAsync(client, screening.Id);
        Assert.Equal(SeatStates.Sold, states[S("A1")]);
        Assert.Equal(SeatStates.Sold, states[S("A2")]);
        Assert.Empty(gateway.Refunds);
    }

    [Fact]
    public async Task Paid_twice_changes_nothing_the_second_time()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "A5");
        var orderId = await CheckoutOkAsync(client, hold.HoldId);
        await PaidAsync(host, orderId);
        var first = await OrderAsync(orderId);

        var status = await PaidAsync(host, orderId);

        Assert.Equal(OrderStatus.Paid, status);
        var second = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Paid, second.Status);
        Assert.Equal(first.PaidAt, second.PaidAt);
        Assert.Empty(gateway.Refunds);
        var rows = await RowsAsync(screening.Id);
        var row = Assert.Single(rows);
        Assert.Equal(ReservationStatus.Sold, row.Status);
    }

    [Fact]
    public async Task Paid_for_an_unknown_order_changes_nothing()
    {
        var (host, gateway) = NewHost();

        var status = await PaidAsync(host, Guid.NewGuid());

        Assert.Equal(OrderStatus.Expired, status);
        Assert.Empty(gateway.Refunds);
    }

    [Fact]
    public async Task Paid_after_expiry_with_free_seats_sells_them()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "B1", "B2");
        var orderId = await CheckoutOkAsync(client, hold.HoldId);
        await ExpireHoldAsync(hold.HoldId);
        await ExpiredAsync(host, orderId); // the payment page was closed, yet the payment went through

        var status = await PaidAsync(host, orderId);

        Assert.Equal(OrderStatus.Paid, status);
        var order = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Paid, order.Status);
        Assert.NotNull(order.PaidAt);
        var rows = await RowsAsync(screening.Id);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal(ReservationStatus.Sold, r.Status);
            Assert.Equal(hold.HoldId, r.HoldId);
            Assert.Equal(users[0].UserId, r.UserId);
            Assert.Null(r.ExpiresAt);
        });
        Assert.Empty(gateway.Refunds);
    }

    [Theory]
    [InlineData(false)] // live hold: ConfirmHoldAsync sells it
    [InlineData(true)] // expired hold: SellDirectAsync sells the seats
    public async Task Paid_still_settles_when_the_caller_cancels_after_the_sale(bool expireFirst)
    {
        var screening = await NewScreeningAsync();
        var gateway = new RecordingPaymentGateway();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        // The sale's seat notification runs right after the child connection commits the sale: the caller (e.g. a
        // disconnecting client) gives up exactly there.
        var notifier = new CancelOnSoldNotifier(screening.Id, cts);
        using var host = factory.WithPayments(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(gateway);
            services.RemoveAll<ISeatChangeNotifier>();
            services.AddSingleton<ISeatChangeNotifier>(notifier);
        });
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "J1", "J2");
        var orderId = await CheckoutOkAsync(client, hold.HoldId);
        if (expireFirst)
        {
            await ExpireHoldAsync(hold.HoldId);
        }

        await using var scope = host.Services.CreateAsyncScope();
        var status = await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            .HandlePaidAsync(orderId, $"pi_{orderId:N}", cts.Token);

        Assert.True(cts.IsCancellationRequested);
        Assert.Equal(OrderStatus.Paid, status);
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(orderId)).Status);
        var rows = await RowsAsync(screening.Id);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(ReservationStatus.Sold, r.Status));
        Assert.Empty(gateway.Refunds);
    }

    [Fact]
    public async Task Paid_after_a_sweep_with_free_seats_sells_them()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "B5", "B6");
        var orderId = await CheckoutOkAsync(client, hold.HoldId);
        await factory.WithDbAsync(db => db.SeatReservations.Where(r => r.HoldId == hold.HoldId).ExecuteDeleteAsync(Ct));

        var status = await PaidAsync(host, orderId);

        Assert.Equal(OrderStatus.Paid, status);
        var rows = await RowsAsync(screening.Id);
        Assert.Equal([S("B5"), S("B6")], rows.Select(r => r.SeatId).Order());
        Assert.All(rows, r => Assert.Equal(ReservationStatus.Sold, r.Status));
        Assert.Empty(gateway.Refunds);
    }

    [Fact]
    public async Task Paid_after_expiry_with_taken_seats_refunds_once()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var payer = ClientOf(host, users[0].Client);
        using var other = ClientOf(host, users[1].Client);
        var hold = await HoldOkAsync(payer, screening.Id, "C1", "C2");
        var orderId = await CheckoutOkAsync(payer, hold.HoldId);
        await ExpireHoldAsync(hold.HoldId);
        var otherHold = await HoldOkAsync(other, screening.Id, "C2", "C3");

        var first = await PaidAsync(host, orderId);
        var second = await PaidAsync(host, orderId);

        Assert.Equal(OrderStatus.Refunded, first);
        Assert.Equal(OrderStatus.Refunded, second);
        var order = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal(RefundReasons.SeatsTaken, order.RefundReason);
        Assert.NotNull(order.ClosedAt);
        Assert.Null(order.PaidAt);
        var refund = Assert.Single(gateway.Refunds);
        Assert.Equal(Assert.Single(await factory.RefundsOfAsync(orderId)).IdempotencyKey, refund.IdempotencyKey);
        Assert.Equal($"pi_{orderId:N}", refund.PaymentId);

        // All or nothing: C1 was free but is not sold either; the other customer keeps their hold.
        var rows = await RowsAsync(screening.Id);
        Assert.DoesNotContain(rows, r => r.Status == ReservationStatus.Sold);
        Assert.Equal([S("C2"), S("C3")], rows.Where(r => r.HoldId == otherHold.HoldId).Select(r => r.SeatId).Order());
    }

    [Fact]
    public async Task Paid_after_the_screening_was_cancelled_refunds()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "D1");
        var orderId = await CheckoutOkAsync(client, hold.HoldId);
        using (var admin = await factory.CreateClientAsAsync("admin@seatline.dev"))
        {
            var cancel = await admin.PostAsync($"/api/admin/screenings/{screening.Id}/cancel", null, Ct);
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        }

        var status = await PaidAsync(host, orderId);

        Assert.Equal(OrderStatus.Refunded, status);
        var order = await OrderAsync(orderId);
        Assert.Equal(RefundReasons.ScreeningCancelled, order.RefundReason);
        Assert.Single(gateway.Refunds);
        Assert.Empty(await RowsAsync(screening.Id));
    }

    [Fact]
    public async Task Paid_after_the_screening_started_refunds()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "D5");
        var orderId = await CheckoutOkAsync(client, hold.HoldId);
        var started = factory.NextSlot().AddYears(-20);
        await factory.WithDbAsync(db => db.Screenings
            .Where(s => s.Id == screening.Id)
            .ExecuteUpdateAsync(
                s => s.SetProperty(x => x.StartsAt, started).SetProperty(x => x.EndsAt, started.AddHours(2)), Ct));

        var status = await PaidAsync(host, orderId);

        Assert.Equal(OrderStatus.Refunded, status);
        var order = await OrderAsync(orderId);
        Assert.Equal(RefundReasons.ScreeningStarted, order.RefundReason);
        Assert.Single(gateway.Refunds);
        Assert.DoesNotContain(await RowsAsync(screening.Id), r => r.Status == ReservationStatus.Sold);
    }

    [Fact]
    public async Task Paid_while_the_payer_holds_the_same_seats_again_sells_to_the_payer()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "E1", "E2");
        var orderId = await CheckoutOkAsync(client, hold.HoldId);
        await ExpireHoldAsync(hold.HoldId);
        var again = await HoldOkAsync(client, screening.Id, "E1", "E2", "E3");

        var status = await PaidAsync(host, orderId);

        Assert.Equal(OrderStatus.Paid, status);
        Assert.Empty(gateway.Refunds);
        var rows = await RowsAsync(screening.Id);
        Assert.DoesNotContain(rows, r => r.HoldId == again.HoldId);
        Assert.Equal([S("E1"), S("E2")], rows.Select(r => r.SeatId).Order());
        Assert.All(rows, r =>
        {
            Assert.Equal(ReservationStatus.Sold, r.Status);
            Assert.Equal(hold.HoldId, r.HoldId);
        });
        var states = await SeatStatesAsync(client, screening.Id);
        Assert.Equal(SeatStates.Available, states[S("E3")]);
    }

    [Fact]
    public async Task Paid_does_not_take_another_customers_live_hold()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var payer = ClientOf(host, users[0].Client);
        using var other = ClientOf(host, users[1].Client);
        var hold = await HoldOkAsync(payer, screening.Id, "E8");
        var orderId = await CheckoutOkAsync(payer, hold.HoldId);
        await ExpireHoldAsync(hold.HoldId);
        var otherHold = await HoldOkAsync(other, screening.Id, "E8");

        var status = await PaidAsync(host, orderId);

        Assert.Equal(OrderStatus.Refunded, status);
        Assert.Single(gateway.Refunds);
        var row = Assert.Single(await RowsAsync(screening.Id));
        Assert.Equal(otherHold.HoldId, row.HoldId);
        Assert.Equal(ReservationStatus.Held, row.Status);
    }

    [Fact]
    public async Task Two_paid_orders_for_one_hold_refund_the_second()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "F1", "F2");
        var firstOrder = await CheckoutOkAsync(client, hold.HoldId);
        await ExpiredAsync(host, firstOrder);
        var secondOrder = await CheckoutOkAsync(client, hold.HoldId);
        Assert.NotEqual(firstOrder, secondOrder);

        var second = await PaidAsync(host, secondOrder);
        var first = await PaidAsync(host, firstOrder);

        Assert.Equal(OrderStatus.Paid, second);
        Assert.Equal(OrderStatus.Refunded, first);
        Assert.Equal(RefundReasons.DuplicatePayment, (await OrderAsync(firstOrder)).RefundReason);
        var refund = Assert.Single(gateway.Refunds);
        Assert.Equal(Assert.Single(await factory.RefundsOfAsync(firstOrder)).IdempotencyKey, refund.IdempotencyKey);
        Assert.Equal(OrderStatus.Paid, await PaidAsync(host, secondOrder));
        Assert.Single(gateway.Refunds);
    }

    [Fact]
    public async Task A_failed_refund_stays_Refunding_and_resumes()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var payer = ClientOf(host, users[0].Client);
        using var other = ClientOf(host, users[1].Client);
        var hold = await HoldOkAsync(payer, screening.Id, "G1");
        var orderId = await CheckoutOkAsync(payer, hold.HoldId);
        await ExpireHoldAsync(hold.HoldId);
        await HoldOkAsync(other, screening.Id, "G1");
        gateway.FailNextRefund = true;

        var status = await PaidAsync(host, orderId);

        Assert.Equal(OrderStatus.Refunding, status);
        var refunding = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Refunding, refunding.Status);
        Assert.Equal(RefundReasons.SeatsTaken, refunding.RefundReason);
        Assert.Null(refunding.ClosedAt);

        await ResumeRefundAsync(host, orderId);

        var refunded = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Refunded, refunded.Status);
        Assert.Equal(RefundReasons.SeatsTaken, refunded.RefundReason);
        Assert.NotNull(refunded.ClosedAt);
        Assert.Equal(2, gateway.Refunds.Count);
        var key = Assert.Single(await factory.RefundsOfAsync(orderId)).IdempotencyKey;
        Assert.All(gateway.Refunds, r => Assert.Equal(key, r.IdempotencyKey));

        await ResumeRefundAsync(host, orderId); // nothing left to resume
        Assert.Equal(OrderStatus.Refunded, await PaidAsync(host, orderId));
        Assert.Equal(2, gateway.Refunds.Count);
    }

    [Fact]
    public async Task A_repeated_Paid_event_resumes_a_failed_refund()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var payer = ClientOf(host, users[0].Client);
        using var other = ClientOf(host, users[1].Client);
        var hold = await HoldOkAsync(payer, screening.Id, "G5");
        var orderId = await CheckoutOkAsync(payer, hold.HoldId);
        await ExpireHoldAsync(hold.HoldId);
        await HoldOkAsync(other, screening.Id, "G5");
        gateway.FailNextRefund = true;
        Assert.Equal(OrderStatus.Refunding, await PaidAsync(host, orderId));

        var status = await PaidAsync(host, orderId);

        Assert.Equal(OrderStatus.Refunded, status);
        Assert.Equal(2, gateway.Refunds.Count);
        var key = Assert.Single(await factory.RefundsOfAsync(orderId)).IdempotencyKey;
        Assert.All(gateway.Refunds, r => Assert.Equal(key, r.IdempotencyKey));
    }

    [Fact]
    public async Task Expired_event_marks_a_pending_order_expired_but_keeps_the_hold()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "H1", "H2");
        var orderId = await CheckoutOkAsync(client, hold.HoldId);

        await ExpiredAsync(host, orderId);

        var order = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Expired, order.Status);
        Assert.NotNull(order.ClosedAt);
        var myHold = await client.GetFromJsonAsync<MyHoldDto>($"/api/screenings/{screening.Id}/my-hold", Ct);
        Assert.NotNull(myHold);
        Assert.Equal(hold.HoldId, myHold.HoldId);
        Assert.Null(myHold.PendingOrderId);
        Assert.Empty(gateway.Refunds);

        // Expired on a final state is a no-op.
        var paidHold = await HoldOkAsync(client, screening.Id, "H5");
        var paidOrder = await CheckoutOkAsync(client, paidHold.HoldId);
        await PaidAsync(host, paidOrder);
        await ExpiredAsync(host, paidOrder);
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(paidOrder)).Status);
        await ExpiredAsync(host, Guid.NewGuid());
    }

    [Fact]
    public async Task Simulated_pay_settles_the_order_and_cancel_keeps_it_pending()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var owner = ClientOf(host, users[0].Client);
        using var other = ClientOf(host, users[1].Client);
        var hold = await HoldOkAsync(owner, screening.Id, "J1", "J2");
        var orderId = await CheckoutOkAsync(owner, hold.HoldId);

        var cancel = await owner.PostAsync($"/api/payments/simulated/{orderId}/cancel", null, Ct);
        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        Assert.Equal(OrderStatus.Pending, (await OrderAsync(orderId)).Status);
        Assert.Equal(orderId, await CheckoutOkAsync(owner, hold.HoldId)); // paying again reuses the order

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await other.PostAsync($"/api/payments/simulated/{orderId}/pay", null, Ct)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await other.PostAsync($"/api/payments/simulated/{orderId}/cancel", null, Ct)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.PostAsync($"/api/payments/simulated/{Guid.NewGuid()}/pay", null, Ct)).StatusCode);
        using (var anonymous = host.CreateClient())
        {
            Assert.Equal(
                HttpStatusCode.Unauthorized,
                (await anonymous.PostAsync($"/api/payments/simulated/{orderId}/pay", null, Ct)).StatusCode);
        }

        Assert.Equal(OrderStatus.Pending, (await OrderAsync(orderId)).Status);

        var pay = await owner.PostAsync($"/api/payments/simulated/{orderId}/pay", null, Ct);

        Assert.Equal(HttpStatusCode.OK, pay.StatusCode);
        var dto = (await pay.Content.ReadFromJsonAsync<OrderDto>(Ct))!;
        Assert.Equal(orderId, dto.Id);
        Assert.Equal("Paid", dto.Status);
        Assert.Equal(["J1", "J2"], dto.Seats.Select(s => s.ToLabel()));
        Assert.Equal(screening.Id, dto.Screening.Id);
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(orderId)).Status);
        var states = await SeatStatesAsync(owner, screening.Id);
        Assert.Equal(SeatStates.Sold, states[S("J1")]);
        Assert.Empty(gateway.Refunds);
    }

    [Fact]
    public void Simulated_endpoints_are_not_mapped_when_Stripe_is_configured()
    {
        using var stripe = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Stripe:SecretKey", "sk_test_not_a_real_key");
            builder.UseSetting("Stripe:WebhookSecret", "whsec_not_a_real_secret");
        });

        Assert.Empty(SimulatedRoutes(stripe));
        Assert.Equal(2, SimulatedRoutes(factory).Count);
    }

    /// <summary>Cancels the caller's token when a sale of the screening is broadcast, i.e. just after it commits.</summary>
    private sealed class CancelOnSoldNotifier(Guid screeningId, CancellationTokenSource cts) : ISeatChangeNotifier
    {
        public Task NotifyAsync(Guid screening, IReadOnlyList<SeatStateChange> changes, CancellationToken ct)
        {
            if (screening == screeningId && changes.Any(c => c.State == SeatStates.Sold))
            {
                cts.Cancel();
            }

            return Task.CompletedTask;
        }
    }

    private static List<string> SimulatedRoutes(WebApplicationFactory<Program> host) =>
        [.. host.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText ?? "")
            .Where(route => route.Contains("payments/simulated", StringComparison.Ordinal))];
}
