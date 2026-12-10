using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

/// <summary>Checkout prices the hold on the server by ticket type and coupon, and sets coupon uses aside.</summary>
[Collection(ApiCollection.Name)]
public sealed class CheckoutPricingTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private async Task<ScreeningDto> NewScreeningAsync(decimal price = 8.50m)
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot(), price);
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

    private static CheckoutRequest Body(string? coupon, params (string Seat, Guid Type)[] seats) =>
        new("en", [.. seats.Select(s => new SeatTypeChoice(S(s.Seat), s.Type))], coupon);

    private static Task<HttpResponseMessage> CheckoutAsync(HttpClient client, Guid holdId, CheckoutRequest body) =>
        client.PostAsJsonAsync($"/api/holds/{holdId}/checkout", body, Ct);

    private static async Task<CheckoutDto> CheckoutOkAsync(HttpClient client, Guid holdId, CheckoutRequest body)
    {
        var response = await CheckoutAsync(client, holdId, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!;
    }

    /// <summary>Asserts a 409 "Coupon not accepted." and returns its <c>reason</c> extension.</summary>
    private static async Task<string?> CouponRefusalAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("Coupon not accepted.", problem.RootElement.GetProperty("title").GetString());
        return problem.RootElement.GetProperty("reason").GetString();
    }

    private async Task<Coupon> AddCouponAsync(int maxUses = 10, int percent = 10)
    {
        var coupon = new Coupon
        {
            Id = Guid.NewGuid(),
            Code = "C" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(),
            Kind = CouponKind.Percent,
            Value = percent,
            MaxUses = maxUses,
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

    private Task<Order> OrderAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Orders.AsNoTracking().Include(o => o.Seats).SingleAsync(o => o.Id == orderId, Ct));

    private Task<int> OrdersOfHoldAsync(Guid holdId) =>
        factory.WithDbAsync(db => db.Orders.CountAsync(o => o.HoldId == holdId, Ct));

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

    [Fact]
    public async Task Checkout_charges_the_server_price_per_type()
    {
        var screening = await NewScreeningAsync(8.50m);
        var (host, gateway) = NewHost();
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        using var client = ClientOf(host, user.Client);
        var hold = await HoldOkAsync(client, screening.Id, "D3", "D4");

        var checkout = await CheckoutOkAsync(client, hold.HoldId,
            Body(null, ("D3", DefaultTicketTypes.GeneralId), ("D4", DefaultTicketTypes.ReducedId)));

        var order = await OrderAsync(checkout.OrderId);
        Assert.Equal(14.88m, order.Amount);
        Assert.Equal(0m, order.Discount);
        Assert.Null(order.CouponId);
        var seats = order.Seats.OrderBy(s => s.Number).ToList();
        Assert.Equal([DefaultTicketTypes.GeneralId, DefaultTicketTypes.ReducedId], seats.Select(s => s.TicketTypeId));
        Assert.Equal([8.50m, 6.38m], seats.Select(s => s.ListPrice));
        Assert.Equal([8.50m, 6.38m], seats.Select(s => s.PaidPrice));
        Assert.Equal(14.88m, Assert.Single(gateway.Created).Amount);

        Assert.Equal(OrderStatus.Paid, await PaidAsync(host, checkout.OrderId));
        var tickets = await factory.WithDbAsync(db => db.Tickets.AsNoTracking()
            .Where(t => t.OrderId == checkout.OrderId).OrderBy(t => t.Number).ToListAsync(Ct));
        Assert.Equal([DefaultTicketTypes.GeneralId, DefaultTicketTypes.ReducedId], tickets.Select(t => t.TicketTypeId));
        Assert.Equal([8.50m, 6.38m], tickets.Select(t => t.PaidPrice));
    }

    [Fact]
    public async Task Checkout_without_seats_uses_the_default_type()
    {
        var screening = await NewScreeningAsync(8.50m);
        var (host, _) = NewHost();
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        using var client = ClientOf(host, user.Client);
        var hold = await HoldOkAsync(client, screening.Id, "D6", "D7");

        // The body older clients send: only the language.
        using var content = new StringContent("""{ "language": "es" }""", Encoding.UTF8, "application/json");
        var response = await client.PostAsync($"/api/holds/{hold.HoldId}/checkout", content, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var order = await OrderAsync((await response.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId);
        Assert.Equal(17.00m, order.Amount);
        Assert.Equal("es", order.Language);
        Assert.All(order.Seats, s =>
        {
            Assert.Equal(DefaultTicketTypes.GeneralId, s.TicketTypeId);
            Assert.Equal(8.50m, s.ListPrice);
            Assert.Equal(8.50m, s.PaidPrice);
        });
    }

    [Fact]
    public async Task Checkout_prices_from_current_tariffs_not_from_an_earlier_quote()
    {
        var screening = await NewScreeningAsync(8.50m);
        var (host, _) = NewHost();
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        using var client = ClientOf(host, user.Client);
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        // A tariff of this test's own (the seeded Reduced is shared by every test): created at 25 %, like Reduced.
        var created = await admin.PostAsJsonAsync(
            "/api/admin/ticket-types", new TicketTypeRequest("Student " + Guid.NewGuid().ToString("N")[..6], "Estudiante", 25, true, 50), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var type = (await created.Content.ReadFromJsonAsync<AdminTicketTypeDto>(Ct))!;
        var hold = await HoldOkAsync(client, screening.Id, "D8", "D9");
        var quote = await client.PostAsJsonAsync($"/api/holds/{hold.HoldId}/quote",
            new PricingRequest([new SeatTypeChoice(S("D9"), type.Id)], null), Ct);
        Assert.Equal(14.88m, (await quote.Content.ReadFromJsonAsync<QuoteDto>(Ct))!.Total);

        var edited = await admin.PutAsJsonAsync(
            $"/api/admin/ticket-types/{type.Id}", new TicketTypeRequest(type.Name, type.NameEs, 50, true, 50), Ct);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var checkout = await CheckoutOkAsync(client, hold.HoldId, Body(null, ("D9", type.Id)));

        var order = await OrderAsync(checkout.OrderId);
        Assert.Equal(12.75m, order.Amount); // 8.50 + 4.25, not the quoted 14.88
        Assert.Equal(4.25m, order.Seats.Single(s => s.SeatId == S("D9")).PaidPrice);
    }

    [Fact]
    public async Task Checkout_applies_the_coupon_and_stores_the_split()
    {
        var screening = await NewScreeningAsync(8.50m);
        var (host, gateway) = NewHost();
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        using var client = ClientOf(host, user.Client);
        var coupon = await AddCouponAsync();
        var hold = await HoldOkAsync(client, screening.Id, "C3", "C4");

        var checkout = await CheckoutOkAsync(client, hold.HoldId,
            Body(coupon.Code.ToLowerInvariant(), ("C3", DefaultTicketTypes.GeneralId), ("C4", DefaultTicketTypes.ReducedId)));

        var order = await OrderAsync(checkout.OrderId);
        Assert.Equal(coupon.Id, order.CouponId);
        Assert.Equal(1.49m, order.Discount);
        Assert.Equal(13.39m, order.Amount);
        Assert.Equal(order.Amount, order.Seats.Sum(s => s.PaidPrice));
        Assert.Equal(order.Amount, order.Seats.Sum(s => s.ListPrice) - order.Discount);
        Assert.Equal(13.39m, Assert.Single(gateway.Created).Amount);
        Assert.Equal(1, await ActiveUsesAsync(coupon.Id));
    }

    [Fact]
    public async Task Checkout_refuses_a_seat_not_in_the_hold_or_an_unavailable_type()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        using var client = ClientOf(host, user.Client);
        var hold = await HoldOkAsync(client, screening.Id, "C6");

        var seat = await CheckoutAsync(client, hold.HoldId, Body(null, ("C7", DefaultTicketTypes.GeneralId)));
        var type = await CheckoutAsync(client, hold.HoldId, Body(null, ("C6", Guid.NewGuid())));

        Assert.Equal(HttpStatusCode.BadRequest, seat.StatusCode);
        Assert.Equal("Seat not in hold.",
            (await seat.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>(Ct))!.Title);
        Assert.Equal(HttpStatusCode.Conflict, type.StatusCode);
        Assert.Equal("Ticket type not available.",
            (await type.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>(Ct))!.Title);
        Assert.Equal(0, await OrdersOfHoldAsync(hold.HoldId));
        Assert.Empty(gateway.Created);
    }

    [Fact]
    public async Task Checkout_refuses_a_coupon_deactivated_after_the_quote()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        using var client = ClientOf(host, user.Client);
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var coupon = await AddCouponAsync();
        var hold = await HoldOkAsync(client, screening.Id, "C9");
        var quote = await client.PostAsJsonAsync(
            $"/api/holds/{hold.HoldId}/quote", new PricingRequest(null, coupon.Code), Ct);
        Assert.Null((await quote.Content.ReadFromJsonAsync<QuoteDto>(Ct))!.CouponRejection);

        Assert.Equal(HttpStatusCode.OK,
            (await admin.PostAsync($"/api/admin/coupons/{coupon.Id}/deactivate", null, Ct)).StatusCode);
        var response = await CheckoutAsync(client, hold.HoldId, Body(coupon.Code));

        Assert.Equal(CouponRejections.Inactive, await CouponRefusalAsync(response));
        Assert.Equal(0, await OrdersOfHoldAsync(hold.HoldId));
        Assert.Empty(gateway.Created);
    }

    [Fact]
    public async Task Changing_a_type_replaces_the_pending_order()
    {
        var screening = await NewScreeningAsync(8.50m);
        var (host, gateway) = NewHost();
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        using var client = ClientOf(host, user.Client);
        var hold = await HoldOkAsync(client, screening.Id, "E3", "E4");

        var first = await CheckoutOkAsync(client, hold.HoldId, Body(null));
        var second = await CheckoutOkAsync(client, hold.HoldId, Body(null, ("E4", DefaultTicketTypes.ReducedId)));
        var again = await CheckoutOkAsync(client, hold.HoldId,
            Body(null, ("E3", DefaultTicketTypes.GeneralId), ("E4", DefaultTicketTypes.ReducedId)));

        Assert.NotEqual(first.OrderId, second.OrderId);
        var old = await OrderAsync(first.OrderId);
        Assert.Equal(OrderStatus.Expired, old.Status);
        Assert.NotNull(old.ClosedAt);
        Assert.Contains($"sim_{first.OrderId:N}", gateway.Expired);
        var current = await OrderAsync(second.OrderId);
        Assert.Equal(OrderStatus.Pending, current.Status);
        Assert.Equal(14.88m, current.Amount);
        Assert.Equal(second, again); // same selection: same order and payment page
        Assert.Equal(2, gateway.Created.Count);
        Assert.Equal(2, await OrdersOfHoldAsync(hold.HoldId));
    }

    [Fact]
    public async Task Changing_the_coupon_replaces_the_pending_order_and_releases_its_use()
    {
        var screening = await NewScreeningAsync(8.50m);
        var (host, _) = NewHost();
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        using var client = ClientOf(host, user.Client);
        var coupon = await AddCouponAsync();
        var hold = await HoldOkAsync(client, screening.Id, "E6");

        var with = await CheckoutOkAsync(client, hold.HoldId, Body(coupon.Code));
        Assert.Equal(1, await ActiveUsesAsync(coupon.Id));
        var without = await CheckoutOkAsync(client, hold.HoldId, Body(null));

        Assert.NotEqual(with.OrderId, without.OrderId);
        Assert.Equal(OrderStatus.Expired, (await OrderAsync(with.OrderId)).Status);
        Assert.Equal(8.50m, (await OrderAsync(without.OrderId)).Amount);
        Assert.Equal(0, await ActiveUsesAsync(coupon.Id));
    }

    [Fact]
    public async Task An_expired_order_releases_its_coupon_use()
    {
        var screening = await NewScreeningAsync();
        var (host, _) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var a = ClientOf(host, users[0].Client);
        using var b = ClientOf(host, users[1].Client);
        var coupon = await AddCouponAsync(maxUses: 1);
        var holdA = await HoldOkAsync(a, screening.Id, "F3");
        var holdB = await HoldOkAsync(b, screening.Id, "F4");
        var orderA = await CheckoutOkAsync(a, holdA.HoldId, Body(coupon.Code));
        Assert.Equal(CouponRejections.Exhausted,
            await CouponRefusalAsync(await CheckoutAsync(b, holdB.HoldId, Body(coupon.Code))));

        await ExpireHoldAsync(holdA.HoldId);
        await host.Services.GetServices<IHostedService>().OfType<ExpiredHoldsSweeper>().Single().RunOnceAsync(Ct);
        Assert.Equal(OrderStatus.Expired, (await OrderAsync(orderA.OrderId)).Status);
        var orderB = await CheckoutOkAsync(b, holdB.HoldId, Body(coupon.Code));

        Assert.Equal(coupon.Id, (await OrderAsync(orderB.OrderId)).CouponId);
        Assert.Equal(1, await ActiveUsesAsync(coupon.Id));
    }

    [Fact]
    public async Task A_refunded_order_releases_its_coupon_use()
    {
        var screening = await NewScreeningAsync();
        var (host, _) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var a = ClientOf(host, users[0].Client);
        using var b = ClientOf(host, users[1].Client);
        var coupon = await AddCouponAsync(maxUses: 1);
        var holdA = await HoldOkAsync(a, screening.Id, "F6");
        var holdB = await HoldOkAsync(b, screening.Id, "F7");
        var orderA = await CheckoutOkAsync(a, holdA.HoldId, Body(coupon.Code));
        Assert.Equal(OrderStatus.Paid, await PaidAsync(host, orderA.OrderId));
        Assert.Equal(CouponRejections.Exhausted,
            await CouponRefusalAsync(await CheckoutAsync(b, holdB.HoldId, Body(coupon.Code))));

        // "No email, no charge": the paid order is cancelled and refunded.
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandleEmailUndeliverableAsync(orderA.OrderId, Ct);
        }

        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(orderA.OrderId)).Status);
        var orderB = await CheckoutOkAsync(b, holdB.HoldId, Body(coupon.Code));
        Assert.Equal(coupon.Id, (await OrderAsync(orderB.OrderId)).CouponId);
    }

    [Fact]
    public async Task One_use_per_customer_across_holds()
    {
        var first = await NewScreeningAsync();
        var second = await NewScreeningAsync();
        var (host, _) = NewHost();
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        using var client = ClientOf(host, user.Client);
        var coupon = await AddCouponAsync(maxUses: 10);
        var holdOne = await HoldOkAsync(client, first.Id, "G3");
        var holdTwo = await HoldOkAsync(client, second.Id, "G3");
        await CheckoutOkAsync(client, holdOne.HoldId, Body(coupon.Code));

        var response = await CheckoutAsync(client, holdTwo.HoldId, Body(coupon.Code));

        Assert.Equal(CouponRejections.AlreadyUsed, await CouponRefusalAsync(response));
        Assert.Equal(0, await OrdersOfHoldAsync(holdTwo.HoldId));
        // The same hold again is not a second use.
        await CheckoutOkAsync(client, holdOne.HoldId, Body(coupon.Code));
        Assert.Equal(1, await ActiveUsesAsync(coupon.Id));
    }

    [Fact]
    public async Task Late_payment_with_a_coupon_is_honoured_past_its_limit()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var a = ClientOf(host, users[0].Client);
        using var b = ClientOf(host, users[1].Client);
        var coupon = await AddCouponAsync(maxUses: 1);
        var holdA = await HoldOkAsync(a, screening.Id, "H3");
        var orderA = await CheckoutOkAsync(a, holdA.HoldId, Body(coupon.Code));
        await ExpireHoldAsync(holdA.HoldId);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>().HandleExpiredAsync(orderA.OrderId, Ct);
        }

        // A's use was released, so B takes the only one.
        var holdB = await HoldOkAsync(b, screening.Id, "H4");
        await CheckoutOkAsync(b, holdB.HoldId, Body(coupon.Code));

        // A paid on the page that was closing: honoured, coupon included, though that is two uses of one.
        var status = await PaidAsync(host, orderA.OrderId);

        Assert.Equal(OrderStatus.Paid, status);
        var order = await OrderAsync(orderA.OrderId);
        Assert.Equal(coupon.Id, order.CouponId);
        Assert.Equal(0.85m, order.Discount);
        Assert.Equal(7.65m, order.Amount);
        Assert.Empty(gateway.Refunds);
        Assert.Equal(2, await ActiveUsesAsync(coupon.Id));
        Assert.Contains(factory.Logs.Entries, e =>
            e.Level == LogLevel.Warning
            && e.Message == $"Coupon {coupon.Code} used past its limits by late payment of order {orderA.OrderId}");
    }

    [Fact]
    public async Task Late_payment_of_a_replaced_order_wins_the_live_hold_and_the_new_order_is_refunded_as_a_duplicate()
    {
        var screening = await NewScreeningAsync(8.50m);
        var (host, gateway) = NewHost();
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        using var client = ClientOf(host, user.Client);
        var coupon = await AddCouponAsync();
        var hold = await HoldOkAsync(client, screening.Id, "J3", "J4");
        var replaced = await CheckoutOkAsync(client, hold.HoldId, Body(coupon.Code));
        var current = await CheckoutOkAsync(client, hold.HoldId, Body(null, ("J4", DefaultTicketTypes.ReducedId)));
        Assert.Equal(OrderStatus.Expired, (await OrderAsync(replaced.OrderId)).Status);
        Assert.Equal(0, await ActiveUsesAsync(coupon.Id));

        // The replaced order's page was paid while it was closing, and the hold is still live: it wins the hold.
        Assert.Equal(OrderStatus.Paid, await PaidAsync(host, replaced.OrderId));
        var paid = await OrderAsync(replaced.OrderId);
        Assert.Equal(15.30m, paid.Amount); // 17.00 with its 10 % coupon, as shown on its page
        Assert.Equal(coupon.Id, paid.CouponId);
        Assert.Equal(1, await ActiveUsesAsync(coupon.Id));
        Assert.Empty(gateway.Refunds);

        // The new Pending order lost its hold to a Paid sibling: the sweep closes it and expires its page.
        await host.Services.GetServices<IHostedService>().OfType<ExpiredHoldsSweeper>().Single().RunOnceAsync(Ct);
        var closed = await OrderAsync(current.OrderId);
        Assert.Equal(OrderStatus.Expired, closed.Status);
        Assert.Contains(closed.ProviderSessionId, gateway.Expired);

        // Its page was paid as well: refunded in full as a duplicate, the sale stays with the first order.
        Assert.Equal(OrderStatus.Refunded, await PaidAsync(host, current.OrderId));
        var refunded = await OrderAsync(current.OrderId);
        Assert.Equal(RefundReasons.DuplicatePayment, refunded.RefundReason);
        Assert.Single(gateway.Refunds, r => r.IdempotencyKey == $"refund-{current.OrderId}");
        Assert.DoesNotContain(gateway.Refunds, r => r.IdempotencyKey == $"refund-{replaced.OrderId}");
        var tickets = await factory.WithDbAsync(db => db.Tickets.AsNoTracking()
            .Where(t => t.OrderId == replaced.OrderId || t.OrderId == current.OrderId).ToListAsync(Ct));
        Assert.Equal(2, tickets.Count);
        Assert.All(tickets, t => Assert.Equal(replaced.OrderId, t.OrderId));
        Assert.Equal(paid.Amount, tickets.Sum(t => t.PaidPrice));
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(replaced.OrderId)).Status);
    }

    [Fact]
    public async Task Late_payment_within_the_limits_is_not_logged_as_past_them()
    {
        var screening = await NewScreeningAsync();
        var (host, _) = NewHost();
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        using var client = ClientOf(host, user.Client);
        var coupon = await AddCouponAsync(maxUses: 5);
        var hold = await HoldOkAsync(client, screening.Id, "H6");
        var orderId = (await CheckoutOkAsync(client, hold.HoldId, Body(coupon.Code))).OrderId;
        await ExpireHoldAsync(hold.HoldId);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>().HandleExpiredAsync(orderId, Ct);
        }

        Assert.Equal(OrderStatus.Paid, await PaidAsync(host, orderId));
        Assert.DoesNotContain(factory.Logs.Entries, e => e.Message.Contains(orderId.ToString(), StringComparison.Ordinal)
            && e.Message.Contains("past its limits", StringComparison.Ordinal));
    }
}
