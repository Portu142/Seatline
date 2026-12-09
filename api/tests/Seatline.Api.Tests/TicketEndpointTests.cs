using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Seatline.Api.Catalog;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class TicketEndpointTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private WebApplicationFactory<Program> NewHost() => factory.WithPayments(services =>
    {
        services.RemoveAll<IPaymentGateway>();
        services.AddSingleton<IPaymentGateway>(new RecordingPaymentGateway());
    });

    private static HttpClient ClientOf(WebApplicationFactory<Program> host, HttpClient signedIn)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = signedIn.DefaultRequestHeaders.Authorization;
        return client;
    }

    private async Task<ScreeningDto> NewScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
    }

    /// <summary>The client holds the seats, checks out and pays (through the payment handler).</summary>
    private static async Task<Guid> BuyAsync(
        WebApplicationFactory<Program> host, HttpClient client, Guid screeningId, params string[] labels)
    {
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
        return orderId;
    }

    private static async Task<List<TicketDto>> MyTicketsAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/tickets", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<TicketDto>>(Ct))!;
    }

    private Task<string> HallNameAsync(Guid screeningId) =>
        factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screeningId)
            .Join(db.Auditoriums, s => s.AuditoriumId, a => a.Id, (s, a) => a.Name)
            .SingleAsync(Ct));

    private static int CountOf(string text, string value) => text.Split(value).Length - 1;

    [Fact]
    public async Task My_tickets_lists_only_mine_upcoming_first()
    {
        var soon = await NewScreeningAsync();
        var later = await NewScreeningAsync();
        var past = await NewScreeningAsync();
        var theirs = await NewScreeningAsync();
        using var host = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var mine = ClientOf(host, users[0].Client);
        using var other = ClientOf(host, users[1].Client);

        var laterOrder = await BuyAsync(host, mine, later.Id, "C3");
        var pastOrder = await BuyAsync(host, mine, past.Id, "C4");
        var soonOrder = await BuyAsync(host, mine, soon.Id, "C6", "C5");
        await BuyAsync(host, other, theirs.Id, "C7");
        var now = DateTimeOffset.UtcNow;
        var soonPaidAt = now.AddDays(-2);
        await factory.WithDbAsync(async db =>
        {
            await db.Orders.Where(o => o.Id == soonOrder).ExecuteUpdateAsync(
                o => o.SetProperty(x => x.PaidAt, soonPaidAt), Ct);
            await db.Screenings.Where(s => s.Id == soon.Id).ExecuteUpdateAsync(
                s => s.SetProperty(x => x.StartsAt, now.AddHours(1)).SetProperty(x => x.EndsAt, now.AddHours(3)), Ct);
            await db.Screenings.Where(s => s.Id == later.Id).ExecuteUpdateAsync(
                s => s.SetProperty(x => x.StartsAt, now.AddDays(2)).SetProperty(x => x.EndsAt, now.AddDays(2).AddHours(2)), Ct);
            await db.Screenings.Where(s => s.Id == past.Id).ExecuteUpdateAsync(
                s => s.SetProperty(x => x.StartsAt, now.AddDays(-3)).SetProperty(x => x.EndsAt, now.AddDays(-3).AddHours(2)), Ct);
        });

        var tickets = await MyTicketsAsync(mine);

        Assert.Equal([soonOrder, soonOrder, laterOrder, pastOrder], tickets.Select(t => t.OrderId));
        Assert.Equal(["C5", "C6", "C3", "C4"], tickets.Select(t => $"{t.Row}{t.Number}"));
        Assert.All(tickets, t => Assert.Equal("Valid", t.Status));
        Assert.All(tickets.Where(t => t.OrderId == soonOrder), t => Assert.Equal(soonPaidAt.ToUnixTimeMilliseconds(), t.OrderPaidAt.ToUnixTimeMilliseconds()));
        Assert.All(tickets.Where(t => t.OrderId != soonOrder), t => Assert.InRange(t.OrderPaidAt, now.AddMinutes(-5), now.AddMinutes(5)));
        var first = tickets[0];
        Assert.Equal(soon.Id, first.Screening.Id);
        Assert.False(string.IsNullOrWhiteSpace(first.Screening.MovieTitle));
        Assert.Equal(await HallNameAsync(soon.Id), first.Screening.HallName);
        Assert.Equal(now.AddHours(1).ToUnixTimeSeconds(), first.Screening.StartsAt.ToUnixTimeSeconds());
        Assert.Equal(now.AddHours(3).ToUnixTimeSeconds(), first.Screening.EndsAt.ToUnixTimeSeconds());

        var theirTickets = await MyTicketsAsync(other);
        Assert.Single(theirTickets);
        Assert.DoesNotContain(theirTickets, t => tickets.Any(m => m.Id == t.Id));

        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/tickets", Ct)).StatusCode);
    }

    [Fact]
    public async Task Qr_svg_is_owner_only_and_encodes_the_ticket_code()
    {
        var screening = await NewScreeningAsync();
        using var host = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var owner = ClientOf(host, users[0].Client);
        using var other = ClientOf(host, users[1].Client);
        await BuyAsync(host, owner, screening.Id, "D1");
        var ticket = (await MyTicketsAsync(owner)).Single();

        var response = await owner.GetAsync($"/api/tickets/{ticket.Id}/qr.svg", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/svg+xml", response.Content.Headers.ContentType?.MediaType);
        var svg = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("<svg", svg, StringComparison.Ordinal);
        var expected = host.Services.GetRequiredService<QrImages>()
            .Svg(host.Services.GetRequiredService<TicketCodes>().Create(ticket.Id));
        Assert.Equal(expected, svg);

        var stranger = await other.GetAsync($"/api/tickets/{ticket.Id}/qr.svg", Ct);
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        Assert.Equal("application/problem+json", stranger.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/tickets/{Guid.NewGuid()}/qr.svg", Ct)).StatusCode);
        using var anonymous = host.CreateClient();
        Assert.Equal(
            HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/tickets/{ticket.Id}/qr.svg", Ct)).StatusCode);
    }

    [Fact]
    public async Task Email_viewer_returns_the_stored_email_with_inline_images()
    {
        var screening = await NewScreeningAsync();
        using var host = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var owner = ClientOf(host, users[0].Client);
        var orderId = await BuyAsync(host, owner, screening.Id, "E1", "E2");

        var response = await owner.GetAsync($"/api/orders/{orderId}/email", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var email = (await response.Content.ReadFromJsonAsync<OrderEmailDto>(Ct))!;
        var stored = await factory.WithDbAsync(
            db => db.OutgoingEmails.AsNoTracking().SingleAsync(e => e.OrderId == orderId, Ct));
        Assert.Equal(stored.To, email.To);
        Assert.Equal(stored.Subject, email.Subject);
        Assert.Equal("NotSent", email.Status);
        Assert.Null(email.SentAt);
        Assert.Equal(TicketPdf.FileName(orderId), email.AttachmentName);
        Assert.Equal(2, CountOf(email.Html, "src=\"data:image/png;base64,"));
        Assert.DoesNotContain("{{qr:", email.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Email_viewer_is_404_without_a_stored_body()
    {
        var screening = await NewScreeningAsync();
        using var host = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var owner = ClientOf(host, users[0].Client);
        var orderId = await BuyAsync(host, owner, screening.Id, "E3");
        await factory.WithDbAsync(db => db.OutgoingEmails.Where(e => e.OrderId == orderId)
            .ExecuteUpdateAsync(
                s => s.SetProperty(e => e.HtmlBody, (string?)null).SetProperty(e => e.Subject, (string?)null), Ct));

        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/orders/{orderId}/email", Ct)).StatusCode);

        await factory.WithDbAsync(db => db.OutgoingEmails.Where(e => e.OrderId == orderId).ExecuteDeleteAsync(Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/orders/{orderId}/email", Ct)).StatusCode);
    }

    [Fact]
    public async Task Email_viewer_is_owner_only()
    {
        var screening = await NewScreeningAsync();
        using var host = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var owner = ClientOf(host, users[0].Client);
        using var other = ClientOf(host, users[1].Client);
        var orderId = await BuyAsync(host, owner, screening.Id, "E4");

        var response = await other.GetAsync($"/api/orders/{orderId}/email", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/orders/{Guid.NewGuid()}/email", Ct)).StatusCode);
        using var anonymous = host.CreateClient();
        Assert.Equal(
            HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/orders/{orderId}/email", Ct)).StatusCode);
    }

    [Fact]
    public async Task Refunded_order_pdf_is_404_and_its_tickets_show_cancelled()
    {
        var screening = await NewScreeningAsync();
        using var host = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var owner = ClientOf(host, users[0].Client);
        var orderId = await BuyAsync(host, owner, screening.Id, "F1", "F2");
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandleEmailUndeliverableAsync(orderId, Ct);
        }

        var order = await factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, Ct));
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/orders/{orderId}/tickets.pdf", Ct)).StatusCode);
        var tickets = await MyTicketsAsync(owner);
        Assert.Equal(2, tickets.Count);
        Assert.All(tickets, t => Assert.Equal("Cancelled", t.Status));
    }

    [Fact]
    public async Task Tickets_and_order_show_the_type_in_the_request_language_and_the_paid_price()
    {
        var screening = await NewScreeningAsync();
        using var host = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var owner = ClientOf(host, users[0].Client);
        var coupon = new Coupon
        {
            Id = Guid.NewGuid(),
            Code = "T" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(),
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
        var holdResponse = await owner.PostAsJsonAsync(
            $"/api/screenings/{screening.Id}/holds", new CreateHoldRequest([S("B1"), S("B2")]), Ct);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var checkout = await owner.PostAsJsonAsync(
            $"/api/holds/{hold.HoldId}/checkout",
            new CheckoutRequest(
                "en",
                [new SeatTypeChoice(S("B1"), DefaultTicketTypes.GeneralId), new SeatTypeChoice(S("B2"), DefaultTicketTypes.ReducedId)],
                coupon.Code),
            Ct);
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        var orderId = (await checkout.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct);
        }

        using var spanish = ClientOf(host, users[0].Client);
        spanish.DefaultRequestHeaders.AcceptLanguage.ParseAdd("es");
        var stored = await factory.WithDbAsync(
            db => db.Tickets.AsNoTracking().Where(t => t.OrderId == orderId)
                .OrderBy(t => t.Row).ThenBy(t => t.Number).ToListAsync(Ct));

        var english = await MyTicketsAsync(owner);
        var spanishTickets = await MyTicketsAsync(spanish);

        Assert.Equal(["General", "Reduced"], english.OrderBy(t => t.Number).Select(t => t.TicketTypeName));
        Assert.Equal(["General", "Reducida"], spanishTickets.OrderBy(t => t.Number).Select(t => t.TicketTypeName));
        Assert.Equal(stored.Select(t => t.PaidPrice), english.OrderBy(t => t.Number).Select(t => t.Price));

        var orderResponse = await spanish.GetAsync($"/api/orders/{orderId}", Ct);
        Assert.Equal(HttpStatusCode.OK, orderResponse.StatusCode);
        var order = (await orderResponse.Content.ReadFromJsonAsync<OrderDto>(Ct))!;
        Assert.Equal(coupon.Code, order.CouponCode);
        Assert.True(order.Discount > 0);
        Assert.NotNull(order.Lines);
        Assert.Equal(["B1", "B2"], order.Lines.Select(l => $"{l.Row}{l.Number}"));
        Assert.Equal(["General", "Reducida"], order.Lines.Select(l => l.TicketTypeName));
        Assert.Equal(stored.Select(t => t.PaidPrice), order.Lines.Select(l => l.Price));
        Assert.Equal(order.Amount, order.Lines.Sum(l => l.Price));
        Assert.Equal(stored.Select(t => t.SeatId), order.Lines.Select(l => l.SeatId));
        var storedSeats = await factory.WithDbAsync(
            db => db.OrderSeats.AsNoTracking().Where(s => s.OrderId == orderId)
                .OrderBy(s => s.Row).ThenBy(s => s.Number).Select(s => s.ListPrice).ToListAsync(Ct));
        Assert.Equal(storedSeats, order.Lines.Select(l => l.ListPrice));
        Assert.All(order.Lines, l => Assert.True(l.ListPrice > l.Price));
        Assert.Equal(order.Amount, order.Lines.Sum(l => l.ListPrice) - order.Discount);
    }

    [Fact]
    public async Task An_order_without_a_coupon_has_no_discount_and_no_code()
    {
        var screening = await NewScreeningAsync();
        using var host = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var owner = ClientOf(host, users[0].Client);
        var orderId = await BuyAsync(host, owner, screening.Id, "F1");

        var order = (await owner.GetFromJsonAsync<OrderDto>($"/api/orders/{orderId}", Ct))!;

        Assert.Equal(0m, order.Discount);
        Assert.Null(order.CouponCode);
        var line = Assert.Single(order.Lines!);
        Assert.Equal("General", line.TicketTypeName);
        Assert.Equal(line.Price, line.ListPrice);
        Assert.Equal(order.Amount, line.ListPrice);
    }
}
