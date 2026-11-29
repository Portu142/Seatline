using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Seatline.Api.Catalog;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

/// <summary>Payment pages are closed when the hold or the screening behind them ends.</summary>
[Collection(ApiCollection.Name)]
public sealed class OrderLifecycleTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private async Task<ScreeningDto> NewScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
    }

    private (WebApplicationFactory<Program> Host, RecordingPaymentGateway Gateway, RecordingNotifier Notifier) NewHost()
    {
        var gateway = new RecordingPaymentGateway();
        var notifier = new RecordingNotifier();
        var host = factory.WithPayments(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(gateway);
            services.RemoveAll<ISeatChangeNotifier>();
            services.AddSingleton<ISeatChangeNotifier>(notifier);
        });
        return (host, gateway, notifier);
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

    /// <summary>One full sweeper tick of the given host (holds, then pending orders, then refunds).</summary>
    private static Task SweepAsync(WebApplicationFactory<Program> host) =>
        host.Services.GetServices<IHostedService>().OfType<ExpiredHoldsSweeper>().Single().RunOnceAsync(Ct);

    private Task<Order> OrderAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, Ct));

    private async Task<string> SessionOfAsync(Guid orderId) => (await OrderAsync(orderId)).ProviderSessionId!;

    [Fact]
    public async Task Sweep_expires_pending_orders_of_expired_holds()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway, _) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var late = ClientOf(host, users[0].Client);
        using var onTime = ClientOf(host, users[1].Client);
        var expiredHold = await HoldOkAsync(late, screening.Id, "A1", "A2");
        var expiredOrder = await CheckoutOkAsync(late, expiredHold.HoldId);
        var liveHold = await HoldOkAsync(onTime, screening.Id, "A5");
        var liveOrder = await CheckoutOkAsync(onTime, liveHold.HoldId);
        await ExpireHoldAsync(expiredHold.HoldId);

        await SweepAsync(host);

        var order = await OrderAsync(expiredOrder);
        Assert.Equal(OrderStatus.Expired, order.Status);
        Assert.NotNull(order.ClosedAt);
        Assert.Contains(order.ProviderSessionId, gateway.Expired);
        Assert.Equal(OrderStatus.Pending, (await OrderAsync(liveOrder)).Status);
        Assert.DoesNotContain(await SessionOfAsync(liveOrder), gateway.Expired);
    }

    [Fact]
    public async Task Sweep_leaves_an_order_alone_when_the_session_already_completed()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway, _) = NewHost();
        gateway.ExpireReturnsAlreadyCompleted = true;
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "B1");
        var orderId = await CheckoutOkAsync(client, hold.HoldId);
        await ExpireHoldAsync(hold.HoldId);

        await SweepAsync(host);

        var order = await OrderAsync(orderId);
        Assert.Contains(order.ProviderSessionId, gateway.Expired);
        Assert.Equal(OrderStatus.Pending, order.Status);
        Assert.Null(order.ClosedAt);
    }

    [Fact]
    public async Task Replacing_a_hold_expires_its_pending_order()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway, _) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var first = await HoldOkAsync(client, screening.Id, "C1", "C2");
        var orderId = await CheckoutOkAsync(client, first.HoldId);

        var second = await HoldOkAsync(client, screening.Id, "C2", "C3");

        var order = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Expired, order.Status);
        Assert.Equal([order.ProviderSessionId!], gateway.Expired);

        // The new hold can be paid for: a fresh order, not the expired one.
        var newOrder = await CheckoutOkAsync(client, second.HoldId);
        Assert.NotEqual(orderId, newOrder);
        Assert.Equal(OrderStatus.Pending, (await OrderAsync(newOrder)).Status);
    }

    [Fact]
    public async Task Releasing_a_hold_expires_its_pending_order()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway, _) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var owner = ClientOf(host, users[0].Client);
        using var other = ClientOf(host, users[1].Client);
        var hold = await HoldOkAsync(owner, screening.Id, "D1");
        var orderId = await CheckoutOkAsync(owner, hold.HoldId);

        // Someone else's release attempt changes nothing.
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/holds/{hold.HoldId}", Ct)).StatusCode);
        Assert.Equal(OrderStatus.Pending, (await OrderAsync(orderId)).Status);
        Assert.Empty(gateway.Expired);

        var release = await owner.DeleteAsync($"/api/holds/{hold.HoldId}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, release.StatusCode);
        var order = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Expired, order.Status);
        Assert.Equal([order.ProviderSessionId!], gateway.Expired);
    }

    [Fact]
    public async Task Cancelling_a_screening_expires_its_pending_orders_and_notifies_freed_seats()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway, notifier) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var first = ClientOf(host, users[0].Client);
        using var second = ClientOf(host, users[1].Client);
        var firstHold = await HoldOkAsync(first, screening.Id, "E1", "E2");
        var firstOrder = await CheckoutOkAsync(first, firstHold.HoldId);
        var secondHold = await HoldOkAsync(second, screening.Id, "E5");
        var secondOrder = await CheckoutOkAsync(second, secondHold.HoldId);
        using var signedInAdmin = await factory.CreateClientAsAsync("admin@seatline.dev");
        using var admin = ClientOf(host, signedInAdmin);
        var before = notifier.CallsFor(screening.Id).Count;

        var cancel = await admin.PostAsync($"/api/admin/screenings/{screening.Id}/cancel", null, Ct);

        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        foreach (var orderId in new[] { firstOrder, secondOrder })
        {
            var order = await OrderAsync(orderId);
            Assert.Equal(OrderStatus.Expired, order.Status);
            Assert.Contains(order.ProviderSessionId, gateway.Expired);
        }

        var freed = notifier.CallsFor(screening.Id).Skip(before).SelectMany(c => c).ToList();
        Assert.All(freed, c => Assert.Equal(SeatStates.Available, c.State));
        Assert.Equal([S("E1"), S("E2"), S("E5")], freed.Select(c => c.Id).Order());

        // Cancelling again frees nothing more.
        var again = await admin.PostAsync($"/api/admin/screenings/{screening.Id}/cancel", null, Ct);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(3, notifier.CallsFor(screening.Id).Skip(before).SelectMany(c => c).Count());
    }

    [Fact]
    public async Task Sweep_resumes_refunds_left_in_Refunding()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway, _) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var payer = ClientOf(host, users[0].Client);
        using var other = ClientOf(host, users[1].Client);
        var hold = await HoldOkAsync(payer, screening.Id, "F1");
        var orderId = await CheckoutOkAsync(payer, hold.HoldId);
        await ExpireHoldAsync(hold.HoldId);
        await HoldOkAsync(other, screening.Id, "F1");
        gateway.FailNextRefund = true;
        Assert.Equal(OrderStatus.Refunding, await PaidAsync(host, orderId));

        await SweepAsync(host);

        var order = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal(RefundReasons.SeatsTaken, order.RefundReason);
        var refunds = gateway.Refunds.Where(r => r.IdempotencyKey == $"refund-{orderId}").ToList();
        Assert.Equal(2, refunds.Count);

        await SweepAsync(host); // nothing left to resume
        Assert.Equal(2, gateway.Refunds.Count(r => r.IdempotencyKey == $"refund-{orderId}"));
    }

    [Fact]
    public async Task Sweep_expires_the_pending_order_of_a_hold_a_late_payment_converted()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway, _) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var first = await HoldOkAsync(client, screening.Id, "G1", "G2");
        var paidOrder = await CheckoutOkAsync(client, first.HoldId);
        await ExpireHoldAsync(first.HoldId);
        var again = await HoldOkAsync(client, screening.Id, "G1", "G2", "G3");
        var newOrder = await CheckoutOkAsync(client, again.HoldId);

        // The first payment completes late and converts the payer's new hold, which loses its rows.
        Assert.Equal(OrderStatus.Paid, await PaidAsync(host, paidOrder));
        Assert.Equal(OrderStatus.Pending, (await OrderAsync(newOrder)).Status);

        await SweepAsync(host);

        var order = await OrderAsync(newOrder);
        Assert.Equal(OrderStatus.Expired, order.Status);
        Assert.Contains(order.ProviderSessionId, gateway.Expired);
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(paidOrder)).Status);
        Assert.DoesNotContain(gateway.Refunds, r => r.IdempotencyKey == $"refund-{paidOrder}");
    }

    [Fact]
    public async Task Sweep_never_touches_an_order_whose_hold_was_sold_to_it()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway, _) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "H1", "H2");
        var orderId = await CheckoutOkAsync(client, hold.HoldId);

        // The seats are sold for this order, but its Paid decision has not marked it yet (in progress, or it died).
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var reservations = scope.ServiceProvider.GetRequiredService<SeatReservationService>();
            Assert.Equal(ConfirmOutcome.Sold, await reservations.ConfirmHoldAsync(hold.HoldId, Ct));
        }

        await SweepAsync(host);

        var order = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Pending, order.Status);
        Assert.DoesNotContain(order.ProviderSessionId, gateway.Expired);
        Assert.Equal(OrderStatus.Paid, await PaidAsync(host, orderId));
        Assert.DoesNotContain(gateway.Refunds, r => r.IdempotencyKey == $"refund-{orderId}");
    }

    [Fact]
    public async Task Sweep_expires_a_pending_order_whose_hold_another_order_bought()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway, _) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "H5");
        var firstOrder = await CheckoutOkAsync(client, hold.HoldId);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>().HandleExpiredAsync(firstOrder, Ct);
        }

        var secondOrder = await CheckoutOkAsync(client, hold.HoldId);
        Assert.Equal(OrderStatus.Paid, await PaidAsync(host, firstOrder)); // the closed page was paid after all

        await SweepAsync(host);

        var order = await OrderAsync(secondOrder);
        Assert.Equal(OrderStatus.Expired, order.Status);
        Assert.Contains(order.ProviderSessionId, gateway.Expired);
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(firstOrder)).Status);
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
