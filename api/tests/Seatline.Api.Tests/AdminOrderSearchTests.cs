using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Seatline.Api.Catalog;
using Seatline.Api.Controllers;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>
/// The box office finding orders by customer email or by purchase code, counter and online alike, and printing the
/// tickets PDF of any Paid order.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class AdminOrderSearchTests(SeatlineApiFactory factory)
{
    private const string AdminEmail = "admin@seatline.dev";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private WebApplicationFactory<Program> NewHost() => factory.WithPayments(services =>
    {
        services.RemoveAll<IPaymentGateway>();
        services.AddSingleton<IPaymentGateway>(new RecordingPaymentGateway());
    });

    private async Task<ScreeningDto> NewScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
    }

    /// <summary>A new customer pays an online order of one seat; returns the order, the customer's email and id.</summary>
    private async Task<(Guid OrderId, string Email)> BuyOnlineAsync(
        WebApplicationFactory<Program> host, Guid screeningId, string seat, string? email = null)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = users[0].Client;
        var userEmail = await factory.WithDbAsync(db => db.Users
            .Where(u => u.Id == users[0].UserId).Select(u => u.Email!).SingleAsync(Ct));
        if (email is not null)
        {
            await factory.WithDbAsync(db => db.Users.Where(u => u.Id == users[0].UserId).ExecuteUpdateAsync(
                s => s.SetProperty(u => u.Email, email).SetProperty(u => u.NormalizedEmail, email.ToUpperInvariant()), Ct));
            userEmail = email;
        }

        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([S(seat)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var checkout = await client.PostAsync($"/api/holds/{hold.HoldId}/checkout", null, Ct);
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        var orderId = (await checkout.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;
        await using var scope = host.Services.CreateAsyncScope();
        Assert.Equal(
            OrderStatus.Paid,
            await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct));
        return (orderId, userEmail);
    }

    private async Task<HttpClient> AdminOfAsync(WebApplicationFactory<Program> host)
    {
        var auth = await factory.LoginAsync(AdminEmail);
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return client;
    }

    private static async Task<AdminOrderSearchDto> SearchOkAsync(HttpClient admin, string query)
    {
        var response = await admin.GetAsync($"/api/admin/orders?{query}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AdminOrderSearchDto>(Ct))!;
    }

    [Fact]
    public async Task Code_search_finds_a_counter_order_without_email_and_an_online_order_in_any_case()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        using var admin = await AdminOfAsync(host);
        var counter = await CounterOrders.SellAsync(admin, screening.Id, PaymentMethods.Cash, null, "F1", "F2");
        var (online, onlineEmail) = await BuyOnlineAsync(host, screening.Id, "F3");

        var byCounter = await SearchOkAsync(admin, $"code={OrderCode.For(counter).ToLowerInvariant()}");
        Assert.Null(byCounter.Customer);
        var row = Assert.Single(byCounter.Orders);
        Assert.Equal(counter, row.Id);
        Assert.Equal(OrderCode.For(counter), row.Code);
        Assert.Equal("counter", row.Channel);
        Assert.Equal(PaymentMethods.Cash, row.PaymentMethod);
        Assert.Null(row.Email);
        Assert.Equal(2, row.Seats.Count);

        var byOnline = await SearchOkAsync(admin, $"code=%20{OrderCode.For(online)}%20");
        Assert.Null(byOnline.Customer);
        row = Assert.Single(byOnline.Orders);
        Assert.Equal(online, row.Id);
        Assert.Equal("online", row.Channel);
        Assert.Null(row.PaymentMethod);
        Assert.Equal(onlineEmail, row.Email);

        var unknown = await SearchOkAsync(admin, "code=00000000");
        Assert.DoesNotContain(unknown.Orders, o => o.Id == counter || o.Id == online);
    }

    [Fact]
    public async Task Email_search_returns_the_online_and_the_counter_orders_of_one_address()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        using var admin = await AdminOfAsync(host);
        var address = $"both-{Guid.NewGuid():N}@test.seatline.dev";
        var (online, _) = await BuyOnlineAsync(host, screening.Id, "G1", address);
        var counter = await CounterOrders.SellAsync(admin, screening.Id, PaymentMethods.Card, address.ToUpperInvariant(), "G2");
        await CounterOrders.SellAsync(admin, screening.Id, PaymentMethods.Cash, "other@test.seatline.dev", "G3");

        var result = await SearchOkAsync(admin, $"email=%20{Uri.EscapeDataString(address)}%20");

        Assert.Equal(address, result.Customer?.Email);
        Assert.Equal(2, result.Orders.Count);
        var counterRow = Assert.Single(result.Orders, o => o.Id == counter);
        Assert.Equal("counter", counterRow.Channel);
        Assert.Equal(PaymentMethods.Card, counterRow.PaymentMethod);
        Assert.Equal(address.ToUpperInvariant(), counterRow.Email);
        Assert.Equal("online", Assert.Single(result.Orders, o => o.Id == online).Channel);
    }

    [Fact]
    public async Task Email_search_finds_counter_orders_even_without_an_account()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        using var admin = await AdminOfAsync(host);
        var address = $"walkin-{Guid.NewGuid():N}@test.seatline.dev";
        var counter = await CounterOrders.SellAsync(admin, screening.Id, PaymentMethods.Cash, address, "H1");

        var result = await SearchOkAsync(admin, $"email={Uri.EscapeDataString(address)}");

        Assert.Null(result.Customer);
        Assert.Equal(counter, Assert.Single(result.Orders).Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("email=a@b.c&code=ABCDEF12")]
    [InlineData("code=XYZ")]
    [InlineData("code=ABCDEF123")]
    [InlineData("email=%20")]
    public async Task A_bad_search_is_a_400(string query)
    {
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var response = await admin.GetAsync($"/api/admin/orders?{query}", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        if (query.Length == 0 || query.Contains("&"))
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
            Assert.Equal("Email or code is required.", doc.RootElement.GetProperty("title").GetString());
        }
    }

    [Fact]
    public async Task The_admin_pdf_prints_a_paid_counter_order_and_not_a_refunded_one()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        using var admin = await AdminOfAsync(host);
        var paid = await CounterOrders.SellAsync(admin, screening.Id, PaymentMethods.Cash, null, "J1");
        var refunded = await CounterOrders.SellAsync(admin, screening.Id, PaymentMethods.Cash, null, "J2");
        await factory.WithDbAsync(db => db.Orders.Where(o => o.Id == refunded)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Refunded), Ct));

        var pdf = await admin.GetAsync($"/api/admin/orders/{paid}/tickets.pdf", Ct);
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString((await pdf.Content.ReadAsByteArrayAsync(Ct))[..4]));
        Assert.Equal(TicketPdf.FileName(paid), pdf.Content.Headers.ContentDisposition?.FileName);

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/admin/orders/{refunded}/tickets.pdf", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/admin/orders/{Guid.NewGuid()}/tickets.pdf", Ct)).StatusCode);
    }

    [Fact]
    public async Task Only_admins_search_or_print()
    {
        var id = Guid.NewGuid();
        using var validator = await factory.CreateClientAsAsync("validator@seatline.dev");
        Assert.Equal(HttpStatusCode.Forbidden, (await validator.GetAsync("/api/admin/orders?code=ABCDEF12", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await validator.GetAsync($"/api/admin/orders/{id}/tickets.pdf", Ct)).StatusCode);

        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var customer = users[0].Client;
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync($"/api/admin/orders/{id}/tickets.pdf", Ct)).StatusCode);
    }
}
