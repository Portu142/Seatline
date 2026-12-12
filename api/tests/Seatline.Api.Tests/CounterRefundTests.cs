using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Seatline.Api.Catalog;
using Seatline.Api.Controllers;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>
/// Counter orders were paid at the desk, so their refunds never touch a gateway, a bouncing email never cancels them,
/// they are never "confirming", and no customer account ever sees them.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class CounterRefundTests(SeatlineApiFactory factory)
{
    private const string AdminEmail = "admin@seatline.dev";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private sealed record Host(WebApplicationFactory<Program> App, RecordingPaymentGateway Gateway);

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

    private async Task<ScreeningDto> NewScreeningAsync(decimal price = 8.50m)
    {
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot(), price);
    }

    /// <summary>An admin client of <paramref name="host"/> (real clock, so the sign-in is valid).</summary>
    private async Task<HttpClient> AdminOfAsync(WebApplicationFactory<Program> host)
    {
        var auth = await factory.LoginAsync(AdminEmail);
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return client;
    }

    /// <summary>Staff hold the seats and sell them at the counter; returns the order id.</summary>
    private static async Task<Guid> SellAsync(
        HttpClient admin, Guid screeningId, string method, string? email, params string[] labels)
    {
        var holdResponse = await admin.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var response = await admin.PostAsJsonAsync(
            "/api/admin/counter-sales", new CounterSaleRequest(hold.HoldId, [], null, method, email, null), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CounterSaleDto>(Ct))!.OrderId;
    }

    /// <summary>A new customer holds, checks out and pays (through <paramref name="host"/>) an online order.</summary>
    private async Task<Guid> BuyOnlineAsync(Host host, Guid screeningId, string label)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = users[0].Client;
        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([S(label)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var body = new CheckoutRequest("en", [new SeatTypeChoice(S(label), DefaultTicketTypes.GeneralId)], null);
        var checkout = await client.PostAsJsonAsync($"/api/holds/{hold.HoldId}/checkout", body, Ct);
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        var orderId = (await checkout.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;

        await using var scope = host.App.Services.CreateAsyncScope();
        var status = await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct);
        Assert.Equal(OrderStatus.Paid, status);
        await factory.WithDbAsync(db => db.OutgoingEmails
            .Where(e => e.OrderId == orderId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, OutgoingEmailStatus.Sent), Ct));
        return orderId;
    }

    private static async Task<string?> BoxOfficeCancelAsync(
        WebApplicationFactory<Program> host, Guid orderId, Guid[]? ticketIds = null)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            .CancelByBoxOfficeAsync(orderId, ticketIds, Ct);
    }

    private Task<Order> OrderAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, Ct));

    private Task<List<Ticket>> TicketsAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Tickets.AsNoTracking()
            .Where(t => t.OrderId == orderId).OrderBy(t => t.Number).ToListAsync(Ct));

    private Task<List<Refund>> RefundsAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Refunds.AsNoTracking().Where(r => r.OrderId == orderId).ToListAsync(Ct));

    private Task<List<OutgoingEmail>> EmailsAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking().Where(e => e.OrderId == orderId).ToListAsync(Ct));

    private Task SetConfirmationAsync(Guid orderId, OutgoingEmailStatus status) =>
        factory.WithDbAsync(db => db.OutgoingEmails
            .Where(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Confirmation)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, status), Ct));

    [Fact]
    public async Task Box_office_cancel_of_a_counter_order_refunds_without_the_gateway()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        using var admin = await AdminOfAsync(host.App);
        var orderId = await SellAsync(admin, screening.Id, PaymentMethods.Cash, null, "E1", "E2");
        host.Gateway.FailNextRefund = true;
        var tickets = await TicketsAsync(orderId);

        Assert.Null(await BoxOfficeCancelAsync(host.App, orderId, [tickets[0].Id]));

        var first = Assert.Single(await RefundsAsync(orderId));
        Assert.Equal(RefundStatus.Refunded, first.Status);
        Assert.NotNull(first.CompletedAt);
        Assert.Equal(8.50m, first.Amount);
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(orderId)).Status);

        Assert.Null(await BoxOfficeCancelAsync(host.App, orderId));

        var refunds = await RefundsAsync(orderId);
        Assert.Equal(2, refunds.Count);
        Assert.All(refunds, r => Assert.Equal(RefundStatus.Refunded, r.Status));
        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(orderId)).Status);
        Assert.Empty(host.Gateway.Refunds);
        Assert.True(host.Gateway.FailNextRefund, "the gateway was never called");
    }

    [Fact]
    public async Task Counter_order_is_never_confirming()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        using var admin = await AdminOfAsync(host.App);
        var orderId = await SellAsync(admin, screening.Id, PaymentMethods.Card, "walkin@example.com", "E3");
        await SetConfirmationAsync(orderId, OutgoingEmailStatus.Pending);

        Assert.Null(await BoxOfficeCancelAsync(host.App, orderId));

        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(orderId)).Status);
    }

    [Fact]
    public async Task Failed_confirmation_does_not_refund_a_counter_order()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        using var admin = await AdminOfAsync(host.App);
        var orderId = await SellAsync(admin, screening.Id, PaymentMethods.Cash, "walkin@example.com", "E4");
        await SetConfirmationAsync(orderId, OutgoingEmailStatus.Failed);

        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandleEmailUndeliverableAsync(orderId, Ct);
        }

        Assert.Equal(OrderStatus.Paid, (await OrderAsync(orderId)).Status);
        Assert.Empty(await RefundsAsync(orderId));
        Assert.All(await TicketsAsync(orderId), t => Assert.Equal(TicketStatus.Valid, t.Status));
        var rows = await factory.WithDbAsync(db => db.SeatReservations.AsNoTracking()
            .Where(r => r.ScreeningId == screening.Id).ToListAsync(Ct));
        Assert.Equal(ReservationStatus.Sold, Assert.Single(rows).Status);
        Assert.Empty(host.Gateway.Refunds);
    }

    [Fact]
    public async Task Cancellation_email_only_when_the_order_has_an_email()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        using var admin = await AdminOfAsync(host.App);
        var without = await SellAsync(admin, screening.Id, PaymentMethods.Cash, null, "E5");
        var with = await SellAsync(admin, screening.Id, PaymentMethods.Cash, "walkin@example.com", "E6");

        Assert.Null(await BoxOfficeCancelAsync(host.App, without));
        Assert.Null(await BoxOfficeCancelAsync(host.App, with));

        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(without)).Status);
        Assert.Empty(await EmailsAsync(without));
        var email = Assert.Single(await EmailsAsync(with), e => e.Kind == OutgoingEmailKind.Cancellation);
        Assert.Equal("walkin@example.com", email.To);
    }

    [Fact]
    public async Task Screening_cancel_refunds_counter_orders_and_reports_amounts()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync(8.50m);
        using var admin = await AdminOfAsync(host.App);
        var cash = await SellAsync(admin, screening.Id, PaymentMethods.Cash, null, "F1", "F2");
        var card = await SellAsync(admin, screening.Id, PaymentMethods.Card, null, "F3");
        var online = await BuyOnlineAsync(host, screening.Id, "F4");

        var response = await admin.PostAsync($"/api/admin/screenings/{screening.Id}/cancel", null, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<CancelledScreeningDto>(Ct))!;
        Assert.Equal("Cancelled", body.Status);
        Assert.Equal(screening.Id, body.Id);
        Assert.Equal(new CounterRefundsDto(2, 17.00m, 8.50m), body.CounterRefunds);

        var watch = Stopwatch.StartNew();
        List<Order> orders;
        do
        {
            orders = await factory.WithDbAsync(db => db.Orders.AsNoTracking()
                .Where(o => o.ScreeningId == screening.Id).ToListAsync(Ct));
            if (orders.All(o => o.Status == OrderStatus.Refunded) || watch.Elapsed > TimeSpan.FromSeconds(10))
            {
                break;
            }

            await Task.Delay(50, Ct);
        }
        while (true);

        Assert.Equal(3, orders.Count);
        Assert.All(orders, o => Assert.Equal(OrderStatus.Refunded, o.Status));
        var refund = Assert.Single(host.Gateway.Refunds);
        Assert.Equal($"pi_{online:N}", refund.PaymentId);
        Assert.Contains(cash, orders.Select(o => o.Id));
        Assert.Contains(card, orders.Select(o => o.Id));
    }

    [Fact]
    public async Task Customer_endpoints_never_show_counter_orders()
    {
        var screening = await NewScreeningAsync();
        var customer = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        using var client = customer.Client;
        var customerEmail = await factory.WithDbAsync(db => db.Users.AsNoTracking()
            .Where(u => u.Id == customer.UserId).Select(u => u.Email!).SingleAsync(Ct));
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var orderId = await SellAsync(admin, screening.Id, PaymentMethods.Cash, customerEmail, "G1");

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/orders/{orderId}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/orders/{orderId}/tickets.pdf", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/orders/{orderId}/email", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/orders/{orderId}/cancel", null, Ct)).StatusCode);

        var mine = await client.GetFromJsonAsync<TicketDto[]>("/api/tickets", Ct);
        Assert.DoesNotContain(mine!, t => t.OrderId == orderId);
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(orderId)).Status);
    }
}
