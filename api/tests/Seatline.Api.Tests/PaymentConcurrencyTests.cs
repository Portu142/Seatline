using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Seatline.Api.Catalog;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

/// <summary>Late payments racing for the same seats: exactly one is honoured, every other one is refunded once.</summary>
[Collection(ApiCollection.Name)]
public sealed class PaymentConcurrencyTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Late_payments_for_the_same_seats_sell_exactly_once()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
        var gateway = new RecordingPaymentGateway();
        using var host = factory.WithPayments(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(gateway);
        });
        var users = await TestUsers.CreateCustomersAsync(factory, 20);
        Guid[] seats = [HallLayout.SeatId("J", 19), HallLayout.SeatId("J", 20)];

        // Each customer in turn holds the same two seats, opens a payment page and lets the hold run out.
        var orders = new List<(Guid OrderId, Guid HoldId)>();
        foreach (var user in users)
        {
            using var client = host.CreateClient();
            client.DefaultRequestHeaders.Authorization = user.Client.DefaultRequestHeaders.Authorization;
            var held = await client.PostAsJsonAsync(
                $"/api/screenings/{screening.Id}/holds", new CreateHoldRequest(seats), Ct);
            Assert.Equal(HttpStatusCode.Created, held.StatusCode);
            var hold = (await held.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
            var checkout = await client.PostAsync($"/api/holds/{hold.HoldId}/checkout", null, Ct);
            Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
            var orderId = (await checkout.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;
            orders.Add((orderId, hold.HoldId));
            await factory.WithDbAsync(db => db.SeatReservations
                .Where(r => r.HoldId == hold.HoldId)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)), Ct));
        }

        // Then every payment completes at once.
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = orders.Select(async order =>
        {
            await barrier.Task;
            await using var scope = host.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandlePaidAsync(order.OrderId, $"pi_{order.OrderId:N}", Ct);
        }).ToList();
        barrier.SetResult();
        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, results.Count(s => s == OrderStatus.Paid));
        Assert.Equal(19, results.Count(s => s == OrderStatus.Refunded));

        var ids = orders.Select(o => o.OrderId).ToList();
        var stored = await factory.WithDbAsync(db =>
            db.Orders.AsNoTracking().Where(o => ids.Contains(o.Id)).ToListAsync(Ct));
        var winner = Assert.Single(stored, o => o.Status == OrderStatus.Paid);
        var losers = stored.Where(o => o.Id != winner.Id).ToList();
        Assert.Equal(19, losers.Count);
        Assert.All(losers, o =>
        {
            Assert.Equal(OrderStatus.Refunded, o.Status);
            Assert.Equal(RefundReasons.SeatsTaken, o.RefundReason);
        });

        Assert.Equal(19, gateway.Refunds.Count);
        var loserIds = losers.Select(o => o.Id).ToList();
        var keys = await factory.WithDbAsync(db => db.Refunds.AsNoTracking()
            .Where(r => loserIds.Contains(r.OrderId)).Select(r => r.IdempotencyKey).ToListAsync(Ct));
        Assert.Equal(keys.Order(), gateway.Refunds.Select(r => r.IdempotencyKey).Order());

        var rows = await factory.WithDbAsync(db => db.SeatReservations.AsNoTracking()
            .Where(r => r.ScreeningId == screening.Id).ToListAsync(Ct));
        Assert.Equal(seats.Order(), rows.Select(r => r.SeatId).Order());
        Assert.All(rows, r =>
        {
            Assert.Equal(ReservationStatus.Sold, r.Status);
            Assert.Equal(winner.HoldId, r.HoldId);
            Assert.Equal(winner.UserId, r.UserId);
        });
    }

    [Fact]
    public async Task Parallel_payments_of_several_orders_for_one_hold_leave_exactly_one_paid()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
        var gateway = new RecordingPaymentGateway();
        using var host = factory.WithPayments(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(gateway);
            // Seat notifications run after the sale commits and before the handler commits Paid. Slowing them down
            // widens that window, so a sibling order that is not serialized behind the winner would be caught.
            services.RemoveAll<ISeatChangeNotifier>();
            services.AddSingleton<ISeatChangeNotifier, SlowNotifier>();
        });
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = user.Client.DefaultRequestHeaders.Authorization;
        var held = await client.PostAsJsonAsync(
            $"/api/screenings/{screening.Id}/holds", new CreateHoldRequest([HallLayout.SeatId("A", 1)]), Ct);
        var hold = (await held.Content.ReadFromJsonAsync<HoldDto>(Ct))!;

        // Five payment pages for one live hold: each one expires before the next checkout opens a new order.
        var orderIds = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            var checkout = await client.PostAsync($"/api/holds/{hold.HoldId}/checkout", null, Ct);
            Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
            var orderId = (await checkout.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;
            orderIds.Add(orderId);
            if (i < 4)
            {
                await using var scope = host.Services.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>().HandleExpiredAsync(orderId, Ct);
            }
        }

        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = orderIds.Select(async orderId =>
        {
            await barrier.Task;
            await using var scope = host.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct);
        }).ToList();
        barrier.SetResult();
        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, results.Count(s => s == OrderStatus.Paid));
        Assert.Equal(4, results.Count(s => s == OrderStatus.Refunded));
        var stored = await factory.WithDbAsync(db =>
            db.Orders.AsNoTracking().Where(o => orderIds.Contains(o.Id)).ToListAsync(Ct));
        Assert.All(
            stored.Where(o => o.Status != OrderStatus.Paid),
            o => Assert.Equal(RefundReasons.DuplicatePayment, o.RefundReason));
        Assert.Equal(4, gateway.Refunds.Count);
    }

    private sealed class SlowNotifier : ISeatChangeNotifier
    {
        public Task NotifyAsync(Guid screeningId, IReadOnlyList<SeatStateChange> changes, CancellationToken ct) =>
            Task.Delay(TimeSpan.FromMilliseconds(300), ct);
    }
}
