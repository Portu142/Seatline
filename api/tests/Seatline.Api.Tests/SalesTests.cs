using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Seatline.Api.Activity;
using Seatline.Api.Catalog;
using Seatline.Api.Door;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Sales;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>
/// Box office sales: tickets of Paid orders at the screening price. Each test owns a distinct far-future day so its
/// totals are exact on the shared database.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class SalesTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private WebApplicationFactory<Program> NewHost() => factory.WithPayments(services =>
    {
        services.RemoveAll<IPaymentGateway>();
        services.AddSingleton<IPaymentGateway>(new RecordingPaymentGateway());
    });

    private async Task<ScreeningDto> NewScreeningAtAsync(DateTimeOffset startsAt)
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, startsAt);
    }

    private async Task<Guid> BuyAsync(WebApplicationFactory<Program> host, Guid screeningId, params string[] labels) =>
        (await BuyForAsync(host, screeningId, labels)).OrderId;

    private async Task<(Guid OrderId, string Token)> BuyForAsync(
        WebApplicationFactory<Program> host, Guid screeningId, params string[] labels)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = users[0].Client.DefaultRequestHeaders.Authorization;
        users[0].Client.Dispose();

        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var checkoutResponse = await client.PostAsync($"/api/holds/{hold.HoldId}/checkout", null, Ct);
        Assert.Equal(HttpStatusCode.OK, checkoutResponse.StatusCode);
        var orderId = (await checkoutResponse.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;

        await using var scope = host.Services.CreateAsyncScope();
        Assert.Equal(
            OrderStatus.Paid,
            await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct));
        return (orderId, client.DefaultRequestHeaders.Authorization!.Parameter!);
    }

    private async Task<DaySalesDto> SalesAsync(string date)
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var response = await admin.GetAsync($"/api/admin/sales?date={date}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DaySalesDto>(Ct))!;
    }

    [Fact]
    public async Task Counts_paid_tickets_and_revenue_per_screening()
    {
        using var host = NewHost();
        var screening = await NewScreeningAtAsync(new DateTimeOffset(2046, 6, 10, 10, 0, 0, TimeSpan.Zero));
        await BuyAsync(host, screening.Id, "A1", "A2");
        await BuyAsync(host, screening.Id, "B1", "B2", "B3");

        var day = await SalesAsync("2046-06-10");

        var row = Assert.Single(day.Screenings);
        Assert.Equal(screening.Id, row.ScreeningId);
        Assert.Equal(5, row.TicketsSold);
        Assert.Equal(42.50m, row.Revenue);
        Assert.Equal(200, row.Capacity);
        Assert.Equal(screening.StartsAt, row.StartsAt);
        Assert.False(string.IsNullOrWhiteSpace(row.MovieTitle));
        Assert.Equal(new DateOnly(2046, 6, 10), day.Date);
        Assert.Equal(5, day.TicketsSold);
        Assert.Equal(42.50m, day.Revenue);
        Assert.Equal(200, day.Capacity);
    }

    [Fact]
    public async Task Refunded_orders_and_live_holds_are_not_sales()
    {
        using var host = NewHost();
        var screening = await NewScreeningAtAsync(new DateTimeOffset(2046, 7, 10, 10, 0, 0, TimeSpan.Zero));
        await BuyAsync(host, screening.Id, "A1");
        var refunded = await BuyAsync(host, screening.Id, "A2", "A3");
        await factory.WithDbAsync(async db =>
        {
            await db.Orders.Where(o => o.Id == refunded)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Refunded), Ct);
        });
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using (var holder = users[0].Client)
        {
            var hold = await holder.PostAsJsonAsync(
                $"/api/screenings/{screening.Id}/holds", new CreateHoldRequest([S("C1"), S("C2")]), Ct);
            Assert.Equal(HttpStatusCode.Created, hold.StatusCode);
        }

        var day = await SalesAsync("2046-07-10");

        var row = Assert.Single(day.Screenings);
        Assert.Equal(1, row.TicketsSold);
        Assert.Equal(8.50m, row.Revenue);
    }

    [Fact]
    public async Task A_cancelled_order_leaves_the_revenue()
    {
        using var host = NewHost();
        var screening = await NewScreeningAtAsync(new DateTimeOffset(2046, 12, 10, 10, 0, 0, TimeSpan.Zero));
        await BuyAsync(host, screening.Id, "A1");
        var (orderId, token) = await BuyForAsync(host, screening.Id, "B1", "B2");
        var before = await SalesAsync("2046-12-10");
        Assert.Equal(3, before.TicketsSold);
        Assert.Equal(25.50m, before.Revenue);

        // The confirmation is out, so the customer may cancel (the screening is far away).
        await factory.WithDbAsync(db => db.OutgoingEmails
            .Where(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Confirmation)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, OutgoingEmailStatus.Sent), Ct));
        using var customer = host.CreateClient();
        customer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var cancel = await customer.PostAsync($"/api/orders/{orderId}/cancel", null, Ct);
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);

        var day = await SalesAsync("2046-12-10");

        var row = Assert.Single(day.Screenings);
        Assert.Equal(1, row.TicketsSold);
        Assert.Equal(8.50m, row.Revenue);
        Assert.Equal(before.TicketsSold - 2, day.TicketsSold);
        Assert.Equal(before.Revenue - 17.00m, day.Revenue);
    }

    [Fact]
    public async Task A_partial_cancel_lowers_sales_by_the_cancelled_seats()
    {
        using var host = NewHost();
        var screening = await NewScreeningAtAsync(new DateTimeOffset(2046, 10, 10, 10, 0, 0, TimeSpan.Zero));
        var orderId = await BuyAsync(host, screening.Id, "B1", "B2");
        await factory.WithDbAsync(db => db.OutgoingEmails
            .Where(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Confirmation)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, OutgoingEmailStatus.Sent), Ct));
        var before = await SalesAsync("2046-10-10");
        var cancelled = await factory.WithDbAsync(db => db.Tickets.AsNoTracking()
            .Where(t => t.OrderId == orderId).OrderByDescending(t => t.Number).FirstAsync(Ct));

        await using (var scope = host.Services.CreateAsyncScope())
        {
            Assert.Null(await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .CancelByBoxOfficeAsync(orderId, [cancelled.Id], ActivityActor.System, Ct));
        }

        var day = await SalesAsync("2046-10-10");
        Assert.Equal(before.TicketsSold - 1, day.TicketsSold);
        Assert.Equal(before.Revenue - cancelled.PaidPrice, day.Revenue);
        var row = Assert.Single(day.Screenings);
        Assert.Equal(1, row.TicketsSold);
    }

    [Fact]
    public async Task Used_tickets_count_cancelled_do_not()
    {
        using var host = NewHost();
        var screening = await NewScreeningAtAsync(new DateTimeOffset(2046, 8, 10, 10, 0, 0, TimeSpan.Zero));
        var orderId = await BuyAsync(host, screening.Id, "A1", "A2", "A3");
        await factory.WithDbAsync(async db =>
        {
            var tickets = await db.Tickets.Where(t => t.OrderId == orderId)
                .OrderBy(t => t.Number).ToListAsync(Ct);
            tickets[0].Status = TicketStatus.Used;
            tickets[1].Status = TicketStatus.Cancelled;
            await db.SaveChangesAsync(Ct);
        });

        var day = await SalesAsync("2046-08-10");

        var row = Assert.Single(day.Screenings);
        Assert.Equal(2, row.TicketsSold);
        Assert.Equal(17.00m, row.Revenue);
    }

    [Fact]
    public async Task Cancelled_screenings_are_left_out()
    {
        using var host = NewHost();
        var kept = await NewScreeningAtAsync(new DateTimeOffset(2046, 9, 10, 10, 0, 0, TimeSpan.Zero));
        var cancelled = await NewScreeningAtAsync(new DateTimeOffset(2046, 9, 10, 18, 0, 0, TimeSpan.Zero));
        await BuyAsync(host, kept.Id, "A1");
        await BuyAsync(host, cancelled.Id, "A1", "A2");
        // Cancelled with its paid orders left as they are: the status alone must keep the screening out.
        await factory.WithDbAsync(async db =>
        {
            await db.Screenings.Where(s => s.Id == cancelled.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Cancelled), Ct);
        });

        try
        {
            var day = await SalesAsync("2046-09-10");

            var row = Assert.Single(day.Screenings);
            Assert.Equal(kept.Id, row.ScreeningId);
            Assert.DoesNotContain(day.Screenings, s => s.ScreeningId == cancelled.Id);
            Assert.Equal(1, day.TicketsSold);
            Assert.Equal(8.50m, day.Revenue);
            Assert.Equal(200, day.Capacity);
        }
        finally
        {
            // Never leave Paid orders on a Cancelled screening in the shared database: the next sweep anywhere would
            // refund them.
            await factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == cancelled.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Scheduled)));
        }
    }

    [Fact]
    public async Task Empty_day_returns_zero_totals_and_no_rows()
    {
        // No other test may use this day: the order of the tests changes from one machine to another.
        var day = await SalesAsync("2046-01-10");

        Assert.Equal(new DateOnly(2046, 1, 10), day.Date);
        Assert.Equal(0, day.TicketsSold);
        Assert.Equal(0m, day.Revenue);
        Assert.Equal(0, day.Capacity);
        Assert.Empty(day.Screenings);
    }

    [Fact]
    public async Task Only_admins_can_read_sales()
    {
        using var validator = await factory.CreateClientAsAsync("validator@seatline.dev");
        Assert.Equal(HttpStatusCode.Forbidden, (await validator.GetAsync("/api/admin/sales", Ct)).StatusCode);

        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var customer = users[0].Client;
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/admin/sales", Ct)).StatusCode);

        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/sales", Ct)).StatusCode);
    }

    [Fact]
    public async Task Revenue_is_the_sum_of_paid_prices()
    {
        using var host = NewHost();
        var screening = await NewScreeningAtAsync(new DateTimeOffset(2046, 11, 10, 10, 0, 0, TimeSpan.Zero));
        var coupon = new Coupon
        {
            Id = Guid.NewGuid(),
            Code = "S" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(),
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
        // A General seat with a 10 % coupon (8.50 -> 7.65) and a Reduced seat without one (8.50 less 25 % -> 6.38).
        var withCoupon = await BuyTypedAsync(host, screening.Id, coupon.Code, ("A1", DefaultTicketTypes.GeneralId));
        var reduced = await BuyTypedAsync(host, screening.Id, null, ("A2", DefaultTicketTypes.ReducedId));
        var paid = await factory.WithDbAsync(db => db.Tickets.AsNoTracking()
            .Where(t => t.ScreeningId == screening.Id).SumAsync(t => t.PaidPrice, Ct));

        var day = await SalesAsync("2046-11-10");

        var row = Assert.Single(day.Screenings);
        Assert.NotEqual(withCoupon, reduced);
        Assert.Equal(2, row.TicketsSold);
        Assert.Equal(14.03m, paid);
        Assert.Equal(paid, row.Revenue);
        Assert.Equal(paid, day.Revenue);
    }

    private async Task<Guid> BuyTypedAsync(
        WebApplicationFactory<Program> host, Guid screeningId, string? coupon, params (string Seat, Guid Type)[] seats)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = users[0].Client.DefaultRequestHeaders.Authorization;
        users[0].Client.Dispose();

        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. seats.Select(s => S(s.Seat))]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var checkoutResponse = await client.PostAsJsonAsync(
            $"/api/holds/{hold.HoldId}/checkout",
            new CheckoutRequest("en", [.. seats.Select(s => new SeatTypeChoice(S(s.Seat), s.Type))], coupon),
            Ct);
        Assert.Equal(HttpStatusCode.OK, checkoutResponse.StatusCode);
        var orderId = (await checkoutResponse.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;

        await using var scope = host.Services.CreateAsyncScope();
        Assert.Equal(
            OrderStatus.Paid,
            await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct));
        return orderId;
    }

    [Fact]
    public async Task Counter_sales_are_a_subset_of_the_totals()
    {
        using var host = NewHost();
        var screening = await NewScreeningAtAsync(new DateTimeOffset(2046, 5, 10, 10, 0, 0, TimeSpan.Zero));
        await BuyAsync(host, screening.Id, "A1");
        await BuyAsync(host, screening.Id, "A2", "A3");
        var auth = await factory.LoginAsync("admin@seatline.dev");
        using var admin = host.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        await CounterOrders.SellAsync(admin, screening.Id, PaymentMethods.Cash, null, "B1", "B2");

        var day = await SalesAsync("2046-05-10");

        var row = Assert.Single(day.Screenings);
        Assert.Equal(5, row.TicketsSold);
        Assert.Equal(42.50m, row.Revenue);
        Assert.Equal(2, row.CounterTicketsSold);
        Assert.Equal(17m, row.CounterRevenue);
        Assert.Equal(5, day.TicketsSold);
        Assert.Equal(2, day.CounterTicketsSold);
        Assert.Equal(17m, day.CounterRevenue);
    }
}
