using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Seatline.Api.Catalog;
using Seatline.Api.Controllers;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>Box office staff sell their own held seats at the counter, paid in cash or by card outside any gateway.</summary>
[Collection(ApiCollection.Name)]
public sealed class CounterSaleTests(SeatlineApiFactory factory)
{
    private const string AdminEmail = "admin@seatline.dev";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private async Task<ScreeningDto> NewScreeningAsync(decimal price = 8.50m)
    {
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot(), price);
    }

    private Task<Guid> AdminIdAsync() =>
        factory.WithDbAsync(db => db.Users.Where(u => u.Email == AdminEmail).Select(u => u.Id).SingleAsync(Ct));

    private static async Task<HoldDto> HoldOkAsync(HttpClient client, Guid screeningId, params string[] labels)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
    }

    private static CounterSaleRequest Sale(
        Guid holdId,
        string method = PaymentMethods.Cash,
        string? email = null,
        string? language = null,
        string? coupon = null,
        params (string Seat, Guid Type)[] seats) =>
        new(holdId, [.. seats.Select(s => new SeatTypeChoice(S(s.Seat), s.Type))], coupon, method, email, language);

    private static Task<HttpResponseMessage> SellAsync(HttpClient client, CounterSaleRequest body) =>
        client.PostAsJsonAsync("/api/admin/counter-sales", body, Ct);

    private static async Task<CounterSaleDto> SellOkAsync(HttpClient client, CounterSaleRequest body)
    {
        var response = await SellAsync(client, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CounterSaleDto>(Ct))!;
    }

    private static async Task<JsonDocument> ProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
    }

    private Task<Order> OrderAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Orders.AsNoTracking().Include(o => o.Seats).SingleAsync(o => o.Id == orderId, Ct));

    private Task<List<Ticket>> TicketsAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Tickets.AsNoTracking().Where(t => t.OrderId == orderId).ToListAsync(Ct));

    private Task<List<OutgoingEmail>> EmailsAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking().Where(e => e.OrderId == orderId).ToListAsync(Ct));

    private Task MoveStartAsync(Guid screeningId, DateTimeOffset startsAt) =>
        factory.WithDbAsync(db => db.Screenings
            .Where(s => s.Id == screeningId)
            .ExecuteUpdateAsync(
                s => s.SetProperty(x => x.StartsAt, startsAt).SetProperty(x => x.EndsAt, startsAt.AddMinutes(1)), Ct));

    private async Task<Coupon> AddCouponAsync(int maxUses, int percent = 10)
    {
        var coupon = new Coupon
        {
            Id = Guid.NewGuid(),
            Code = "K" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(),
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

    [Fact]
    public async Task Admin_sells_held_seats_for_cash()
    {
        var screening = await NewScreeningAsync(8.50m);
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var hold = await HoldOkAsync(admin, screening.Id, "C3", "C4");
        var quote = await admin.PostAsJsonAsync(
            "/api/admin/counter-sales/quote", new CounterQuoteRequest(hold.HoldId, null, null), Ct);
        Assert.Equal(HttpStatusCode.OK, quote.StatusCode);
        var quoted = (await quote.Content.ReadFromJsonAsync<QuoteDto>(Ct))!;

        var sale = await SellOkAsync(admin, Sale(hold.HoldId));

        var order = await OrderAsync(sale.OrderId);
        Assert.Equal(OrderStatus.Paid, order.Status);
        Assert.Null(order.UserId);
        Assert.Equal(await AdminIdAsync(), order.SoldById);
        Assert.Equal(PaymentProviders.Counter, order.Provider);
        Assert.Equal(PaymentMethods.Cash, order.PaymentMethod);
        Assert.NotNull(order.PaidAt);
        Assert.Null(order.ProviderPaymentId);
        Assert.Null(order.CustomerEmail);
        Assert.Equal(quoted.Total, order.Amount);
        Assert.Equal(17.00m, sale.Total);
        Assert.Equal(OrderCode.For(order.Id), sale.Code);
        Assert.Equal(["C3", "C4"], sale.Seats.Select(s => $"{s.Row}{s.Number}"));

        var tickets = await TicketsAsync(order.Id);
        Assert.Equal(2, tickets.Count);
        Assert.All(tickets, t => Assert.Equal(TicketStatus.Valid, t.Status));
        Assert.Equal([S("C3"), S("C4")], tickets.OrderBy(t => t.Number).Select(t => t.SeatId));
        var reservations = await factory.WithDbAsync(db => db.SeatReservations.AsNoTracking()
            .Where(r => r.HoldId == hold.HoldId).ToListAsync(Ct));
        Assert.Equal(2, reservations.Count);
        Assert.All(reservations, r => Assert.Equal(ReservationStatus.Sold, r.Status));
        Assert.Empty(await factory.WithDbAsync(db => db.Refunds.Where(r => r.OrderId == order.Id).ToListAsync(Ct)));
    }

    [Fact]
    public async Task Sale_with_email_queues_the_confirmation_in_the_chosen_language()
    {
        var screening = await NewScreeningAsync();
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var hold = await HoldOkAsync(admin, screening.Id, "D5");

        var sale = await SellOkAsync(admin, Sale(hold.HoldId, PaymentMethods.Card, " walkin@example.com ", "es"));

        var order = await OrderAsync(sale.OrderId);
        Assert.Equal(PaymentMethods.Card, order.PaymentMethod);
        Assert.Equal("walkin@example.com", order.CustomerEmail);
        Assert.Equal("es", order.Language);
        var email = Assert.Single(await EmailsAsync(sale.OrderId));
        Assert.Equal(OutgoingEmailKind.Confirmation, email.Kind);
        Assert.Equal("walkin@example.com", email.To);
        Assert.Equal("es", email.Language);
    }

    [Fact]
    public async Task Sale_without_email_writes_no_email_row()
    {
        var screening = await NewScreeningAsync();
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var hold = await HoldOkAsync(admin, screening.Id, "D6");

        var sale = await SellOkAsync(admin, Sale(hold.HoldId, email: "  "));

        Assert.Equal(OrderStatus.Paid, (await OrderAsync(sale.OrderId)).Status);
        Assert.Empty(await EmailsAsync(sale.OrderId));

        // The startup backfill (Paid orders without a confirmation row get one) leaves it alone: it has no address.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<TicketBackfill>().RunAsync(Ct);
        }

        Assert.Empty(await EmailsAsync(sale.OrderId));
    }

    [Fact]
    public async Task Seat_taken_online_is_refused()
    {
        var screening = await NewScreeningAsync();
        var customer = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        await HoldOkAsync(customer.Client, screening.Id, "E1");

        // The customer holds E1 first: staff cannot hold it, so nothing can be sold.
        var refused = await admin.PostAsJsonAsync(
            $"/api/screenings/{screening.Id}/holds", new CreateHoldRequest([S("E1")]), Ct);
        using (var problem = await ProblemAsync(refused, HttpStatusCode.Conflict))
        {
            Assert.Equal("Seats not available.", problem.RootElement.GetProperty("title").GetString());
        }

        // The sale itself loses the race: staff's hold of E2 ran out and a customer bought E2 before the Paid decision.
        var adminId = await AdminIdAsync();
        var hold = await HoldOkAsync(admin, screening.Id, "E2");
        var order = new Order
        {
            Id = Guid.CreateVersion7(),
            SoldById = adminId,
            PaymentMethod = PaymentMethods.Cash,
            ScreeningId = screening.Id,
            HoldId = hold.HoldId,
            Amount = 8.50m,
            Status = OrderStatus.Pending,
            Provider = PaymentProviders.Counter,
            CreatedAt = DateTimeOffset.UtcNow,
            Seats =
            [
                new OrderSeat
                {
                    SeatId = S("E2"), Row = "E", Number = 2, TicketTypeId = DefaultTicketTypes.GeneralId,
                    ListPrice = 8.50m, PaidPrice = 8.50m,
                },
            ],
        };
        await factory.WithDbAsync(async db =>
        {
            db.Orders.Add(order);
            await db.SaveChangesAsync(Ct);
            await db.SeatReservations.Where(r => r.HoldId == hold.HoldId).ExecuteDeleteAsync(Ct);
        });
        await HoldOkAsync(customer.Client, screening.Id, "E2");

        bool paid;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            paid = await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .DecideCounterPaidAsync(order.Id, Ct);
        }

        Assert.False(paid);
        var after = await OrderAsync(order.Id);
        Assert.Equal(OrderStatus.Expired, after.Status);
        Assert.NotNull(after.ClosedAt);
        Assert.Null(after.RefundReason);
        Assert.Empty(await TicketsAsync(order.Id));
        Assert.Empty(await factory.WithDbAsync(db => db.Refunds.Where(r => r.OrderId == order.Id).ToListAsync(Ct)));
        Assert.Empty(await EmailsAsync(order.Id));
        Assert.False(await factory.WithDbAsync(db => db.Orders.AnyAsync(
            o => o.ScreeningId == screening.Id && o.Status == OrderStatus.Paid, Ct)));
    }

    [Fact]
    public async Task Five_minutes_before_start_is_allowed_and_start_is_refused()
    {
        var screening = await NewScreeningAsync();
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var first = await HoldOkAsync(admin, screening.Id, "F1");
        await MoveStartAsync(screening.Id, DateTimeOffset.UtcNow.AddMinutes(5));

        var sale = await SellOkAsync(admin, Sale(first.HoldId));
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(sale.OrderId)).Status);

        var second = await HoldOkAsync(admin, screening.Id, "F2");
        await MoveStartAsync(screening.Id, DateTimeOffset.UtcNow);

        var refused = await SellAsync(admin, Sale(second.HoldId));
        using var problem = await ProblemAsync(refused, HttpStatusCode.Conflict);
        Assert.Equal("screening_started", problem.RootElement.GetProperty("reason").GetString());
        Assert.False(await factory.WithDbAsync(db => db.Orders.AnyAsync(o => o.HoldId == second.HoldId, Ct)));

        var quote = await admin.PostAsJsonAsync(
            "/api/admin/counter-sales/quote", new CounterQuoteRequest(second.HoldId, null, null), Ct);
        Assert.Equal(HttpStatusCode.Conflict, quote.StatusCode);
    }

    [Fact]
    public async Task Coupon_counts_against_its_limit_but_not_per_customer()
    {
        var coupon = await AddCouponAsync(maxUses: 2);
        using var admin = await factory.CreateClientAsAsync(AdminEmail);

        // The admin's own account uses the coupon once online.
        var online = await NewScreeningAsync();
        var onlineHold = await HoldOkAsync(admin, online.Id, "G1");
        var checkout = await admin.PostAsJsonAsync(
            $"/api/holds/{onlineHold.HoldId}/checkout", new CheckoutRequest("en", null, coupon.Code), Ct);
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);

        // At the counter the per-customer rule does not apply: the sale gets the discount.
        var counter = await NewScreeningAsync(10.00m);
        var hold = await HoldOkAsync(admin, counter.Id, "G2");
        var sale = await SellOkAsync(admin, Sale(hold.HoldId, coupon: coupon.Code.ToLowerInvariant()));
        var order = await OrderAsync(sale.OrderId);
        Assert.Equal(coupon.Id, order.CouponId);
        Assert.Equal(9.00m, order.Amount);

        // Two active uses now: the limit refuses the next sale and nothing is created.
        var third = await NewScreeningAsync();
        var thirdHold = await HoldOkAsync(admin, third.Id, "G3");
        var refused = await SellAsync(admin, Sale(thirdHold.HoldId, coupon: coupon.Code));
        using var problem = await ProblemAsync(refused, HttpStatusCode.Conflict);
        Assert.Equal("Coupon not accepted.", problem.RootElement.GetProperty("title").GetString());
        Assert.Equal(CouponRejections.Exhausted, problem.RootElement.GetProperty("reason").GetString());
        Assert.False(await factory.WithDbAsync(db => db.Orders.AnyAsync(o => o.HoldId == thirdHold.HoldId, Ct)));
    }

    [Fact]
    public async Task Validator_and_customer_get_403()
    {
        using var validator = await factory.CreateClientAsAsync("validator@seatline.dev");
        var customer = (await TestUsers.CreateCustomersAsync(factory, 1))[0];

        foreach (var client in new[] { validator, customer.Client })
        {
            var sale = await SellAsync(client, Sale(Guid.NewGuid()));
            Assert.Equal(HttpStatusCode.Forbidden, sale.StatusCode);
            var quote = await client.PostAsJsonAsync(
                "/api/admin/counter-sales/quote", new CounterQuoteRequest(Guid.NewGuid(), null, null), Ct);
            Assert.Equal(HttpStatusCode.Forbidden, quote.StatusCode);
        }
    }

    [Fact]
    public async Task Invalid_method_or_email_is_400()
    {
        var screening = await NewScreeningAsync();
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var hold = await HoldOkAsync(admin, screening.Id, "H1");

        Assert.Equal(HttpStatusCode.BadRequest, (await SellAsync(admin, Sale(hold.HoldId, "voucher"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SellAsync(admin, Sale(hold.HoldId, ""))).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest, (await SellAsync(admin, Sale(hold.HoldId, email: "not-an-email"))).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest, (await SellAsync(admin, Sale(hold.HoldId, email: "john smith@mail.com"))).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest, (await SellAsync(admin, Sale(hold.HoldId, email: "john smith@mail"))).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await SellAsync(admin, Sale(hold.HoldId, email: new string('a', 250) + "@example.com"))).StatusCode);

        Assert.False(await factory.WithDbAsync(db => db.Orders.AnyAsync(o => o.HoldId == hold.HoldId, Ct)));
        Assert.Equal(
            HttpStatusCode.NotFound, (await SellAsync(admin, Sale(Guid.NewGuid()))).StatusCode);
    }

    [Fact]
    public async Task Quote_matches_sale_total()
    {
        var coupon = await AddCouponAsync(maxUses: 10, percent: 20);
        var screening = await NewScreeningAsync(8.50m);
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var hold = await HoldOkAsync(admin, screening.Id, "J3", "J4");
        (string, Guid)[] seats = [("J3", DefaultTicketTypes.GeneralId), ("J4", DefaultTicketTypes.ReducedId)];

        var response = await admin.PostAsJsonAsync(
            "/api/admin/counter-sales/quote",
            new CounterQuoteRequest(
                hold.HoldId, [.. seats.Select(s => new SeatTypeChoice(S(s.Item1), s.Item2))], coupon.Code),
            Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var quote = (await response.Content.ReadFromJsonAsync<QuoteDto>(Ct))!;
        Assert.Null(quote.CouponRejection);
        Assert.Equal(coupon.Code, quote.CouponCode);
        Assert.Equal(14.88m, quote.Subtotal);
        Assert.True(quote.Discount > 0m);

        var sale = await SellOkAsync(admin, Sale(hold.HoldId, coupon: coupon.Code, seats: seats));

        Assert.Equal(quote.Total, sale.Total);
        var order = await OrderAsync(sale.OrderId);
        Assert.Equal(quote.Total, order.Amount);
        Assert.Equal(quote.Discount, order.Discount);
        Assert.Equal(
            [DefaultTicketTypes.GeneralId, DefaultTicketTypes.ReducedId],
            order.Seats.OrderBy(s => s.Number).Select(s => s.TicketTypeId));
    }
}
