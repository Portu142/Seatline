using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Seatline.Api.Activity;
using Seatline.Api.Catalog;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class ActivityOrderTests(SeatlineApiFactory factory)
{
    private const string AdminEmail = "admin@seatline.dev";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private Task<List<ActivityEntry>> EntriesAsync(Guid subjectId) =>
        factory.WithDbAsync(db => db.ActivityEntries.AsNoTracking()
            .Where(e => e.SubjectId == subjectId).OrderBy(e => e.At).ToListAsync(Ct));

    private Task<Guid> AdminIdAsync() =>
        factory.WithDbAsync(db => db.Users.Where(u => u.Email == AdminEmail).Select(u => u.Id).SingleAsync(Ct));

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

    private async Task<(ScreeningDto Screening, MovieDto Movie)> NewScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return (await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot()), movie);
    }

    private async Task<HttpClient> AdminOfAsync(Host host)
    {
        var auth = await factory.LoginAsync(AdminEmail);
        var client = host.App.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return client;
    }

    /// <summary>A new customer holds the seats, checks out and pays; the confirmation email is marked Sent.</summary>
    private async Task<Guid> BuyAsync(Host host, Guid screeningId, params string[] labels)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = host.App.CreateClient();
        client.DefaultRequestHeaders.Authorization = users[0].Client.DefaultRequestHeaders.Authorization;
        users[0].Client.Dispose();

        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var checkoutResponse = await client.PostAsync($"/api/holds/{hold.HoldId}/checkout", null, Ct);
        Assert.Equal(HttpStatusCode.OK, checkoutResponse.StatusCode);
        var orderId = (await checkoutResponse.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;

        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var status = await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct);
            Assert.Equal(OrderStatus.Paid, status);
        }

        await factory.WithDbAsync(db => db.OutgoingEmails
            .Where(e => e.OrderId == orderId && e.Kind == Emails.OutgoingEmailKind.Confirmation)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, Emails.OutgoingEmailStatus.Sent), Ct));
        return orderId;
    }

    private Task<List<Order>> OrdersAsync(Guid screeningId) =>
        factory.WithDbAsync(db => db.Orders.AsNoTracking().Where(o => o.ScreeningId == screeningId).ToListAsync(Ct));

    /// <summary>Waits (up to 10 s) until the background refunds of a cancelled screening left no order Paid.</summary>
    private async Task SettledAsync(Guid screeningId)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(10)
            && (await OrdersAsync(screeningId)).Any(o => o.Status is OrderStatus.Paid or OrderStatus.Refunding))
        {
            await Task.Delay(50, Ct);
        }
    }

    private static JsonElement DataOf(ActivityEntry entry) => JsonDocument.Parse(entry.Data).RootElement;

    [Fact]
    public async Task Creating_a_screening_records_screening_created()
    {
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var movie = await CatalogApi.CreateMovieAsync(admin);

        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());

        var entry = Assert.Single(await EntriesAsync(screening.Id));
        Assert.Equal("screening.created", entry.Action);
        Assert.Equal(movie.Title, entry.SubjectLabel);
        Assert.Equal(await AdminIdAsync(), entry.ActorId);
        var data = DataOf(entry);
        Assert.Equal(screening.StartsAt, data.GetProperty("startsAt").GetDateTimeOffset());
        var auditorium = await factory.WithDbAsync(db => db.Auditoriums
            .Where(a => a.Id == screening.AuditoriumId).Select(a => a.Name).SingleAsync(Ct));
        Assert.Equal(auditorium, data.GetProperty("auditorium").GetString());
    }

    [Fact]
    public async Task Cancelling_a_screening_records_orders_and_amount()
    {
        var (screening, movie) = await NewScreeningAsync();
        var host = NewHost();
        var first = await BuyAsync(host, screening.Id, "C3");
        var second = await BuyAsync(host, screening.Id, "C4", "C5");
        using var admin = await AdminOfAsync(host);
        var counter = await CounterOrders.SellAsync(admin, screening.Id, "cash", null, "C6");
        var expected = await factory.WithDbAsync(db => db.Tickets.AsNoTracking()
            .Where(t => (t.OrderId == first || t.OrderId == second || t.OrderId == counter)
                && t.Status != Tickets.TicketStatus.Cancelled)
            .SumAsync(t => t.PaidPrice, Ct));

        var response = await admin.PostAsync($"/api/admin/screenings/{screening.Id}/cancel", null, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entry = Assert.Single(await EntriesAsync(screening.Id), e => e.Action == "screening.cancelled");
        Assert.Equal(movie.Title, entry.SubjectLabel);
        Assert.Equal(await AdminIdAsync(), entry.ActorId);
        var data = DataOf(entry);
        Assert.Equal(3, data.GetProperty("orders").GetInt32());
        Assert.Equal(expected, data.GetProperty("amount").GetDecimal());
        Assert.Equal(screening.StartsAt, data.GetProperty("startsAt").GetDateTimeOffset());
        Assert.Equal(screening.HallName, data.GetProperty("auditorium").GetString());
        await SettledAsync(screening.Id);
    }

    [Fact]
    public async Task Cancelling_a_screening_twice_records_one_entry()
    {
        var (screening, _) = await NewScreeningAsync();
        var host = NewHost();
        await BuyAsync(host, screening.Id, "C3");
        using var admin = await AdminOfAsync(host);

        var first = await admin.PostAsync($"/api/admin/screenings/{screening.Id}/cancel", null, Ct);
        var second = await admin.PostAsync($"/api/admin/screenings/{screening.Id}/cancel", null, Ct);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Single(await EntriesAsync(screening.Id), e => e.Action == "screening.cancelled");
        await SettledAsync(screening.Id);
    }

    [Fact]
    public async Task Counter_sale_records_counter_sold()
    {
        var (screening, _) = await NewScreeningAsync();
        using var admin = await factory.CreateClientAsAsync(AdminEmail);

        var orderId = await CounterOrders.SellAsync(admin, screening.Id, "cash", null, "C3", "C4");

        var entry = Assert.Single(await EntriesAsync(orderId));
        Assert.Equal("counter.sold", entry.Action);
        Assert.Equal(OrderCode.For(orderId), entry.SubjectLabel);
        Assert.Equal(await AdminIdAsync(), entry.ActorId);
        Assert.Equal("Daniel Ruiz", entry.ActorName);
        var amount = await factory.WithDbAsync(db => db.Orders.Where(o => o.Id == orderId).Select(o => o.Amount).SingleAsync(Ct));
        var data = DataOf(entry);
        Assert.Equal(2, data.GetProperty("seats").GetInt32());
        Assert.Equal(amount, data.GetProperty("amount").GetDecimal());
        Assert.Equal("cash", data.GetProperty("method").GetString());
    }

    [Fact]
    public async Task Box_office_whole_cancel_records_order_cancelled()
    {
        var (screening, _) = await NewScreeningAsync();
        var host = NewHost();
        var orderId = await BuyAsync(host, screening.Id, "C3", "C4");
        using var admin = await AdminOfAsync(host);

        var response = await admin.PostAsJsonAsync($"/api/admin/orders/{orderId}/cancel", new { }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entry = Assert.Single(await EntriesAsync(orderId));
        Assert.Equal("order.cancelled", entry.Action);
        Assert.Equal(OrderCode.For(orderId), entry.SubjectLabel);
        Assert.Equal(await AdminIdAsync(), entry.ActorId);
        var refund = await factory.WithDbAsync(db => db.Refunds.AsNoTracking().SingleAsync(r => r.OrderId == orderId, Ct));
        var data = DataOf(entry);
        Assert.True(data.GetProperty("whole").GetBoolean());
        Assert.Equal(2, data.GetProperty("seats").GetInt32());
        Assert.Equal(refund.Amount, data.GetProperty("amount").GetDecimal());
    }

    [Fact]
    public async Task Box_office_partial_cancel_records_seats()
    {
        var (screening, _) = await NewScreeningAsync();
        var host = NewHost();
        var orderId = await BuyAsync(host, screening.Id, "C3", "C4");
        using var admin = await AdminOfAsync(host);
        var ticket = await factory.WithDbAsync(db => db.Tickets.AsNoTracking()
            .Where(t => t.OrderId == orderId).OrderBy(t => t.Number).FirstAsync(Ct));

        var response = await admin.PostAsJsonAsync(
            $"/api/admin/orders/{orderId}/cancel", new CancelOrderRequest([ticket.Id]), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entry = Assert.Single(await EntriesAsync(orderId));
        var data = DataOf(entry);
        Assert.False(data.GetProperty("whole").GetBoolean());
        Assert.Equal(1, data.GetProperty("seats").GetInt32());
        Assert.Equal(ticket.PaidPrice, data.GetProperty("amount").GetDecimal());
    }

    [Fact]
    public async Task Refused_box_office_cancel_records_nothing()
    {
        var (screening, _) = await NewScreeningAsync();
        var host = NewHost();
        var orderId = await BuyAsync(host, screening.Id, "C3");

        string? refusal;
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var late = new FakeTimeProvider(screening.StartsAt.AddMinutes(1));
            var handler = ActivatorUtilities.CreateInstance<PaymentEventHandler>(scope.ServiceProvider, late);
            refusal = await handler.CancelByBoxOfficeAsync(orderId, ActivityActor.System, Ct);
        }

        Assert.NotNull(refusal);
        Assert.Empty(await EntriesAsync(orderId));
    }

    [Fact]
    public async Task Refused_box_office_cancel_over_http_records_nothing()
    {
        var (screening, _) = await NewScreeningAsync();
        var host = NewHost();
        var orderId = await BuyAsync(host, screening.Id, "C3");
        using var admin = await AdminOfAsync(host);
        var ticket = await factory.WithDbAsync(db => db.Tickets.AsNoTracking().FirstAsync(t => t.OrderId == orderId, Ct));
        await factory.WithDbAsync(db => db.Tickets
            .Where(t => t.Id == ticket.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, Tickets.TicketStatus.Used), Ct));

        var response = await admin.PostAsJsonAsync($"/api/admin/orders/{orderId}/cancel", new { }, Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty(await EntriesAsync(orderId));
    }

    [Fact]
    public async Task Customer_cancel_records_nothing()
    {
        var (screening, _) = await NewScreeningAsync();
        var host = NewHost();
        var orderId = await BuyAsync(host, screening.Id, "C3");
        var userId = await factory.WithDbAsync(db => db.Orders.Where(o => o.Id == orderId).Select(o => o.UserId).SingleAsync(Ct));

        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            Assert.Null(await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .CancelByCustomerAsync(orderId, userId!.Value, Ct));
        }

        Assert.Empty(await EntriesAsync(orderId));
    }

    [Fact]
    public async Task Undeliverable_email_records_one_system_entry_even_when_reported_twice()
    {
        var (screening, _) = await NewScreeningAsync();
        var host = NewHost();
        var orderId = await BuyAsync(host, screening.Id, "C3", "C4");
        var amount = await factory.WithDbAsync(db => db.Orders.Where(o => o.Id == orderId).Select(o => o.Amount).SingleAsync(Ct));

        for (var i = 0; i < 2; i++)
        {
            await using var scope = host.App.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandleEmailUndeliverableAsync(orderId, Ct);
        }

        var entry = Assert.Single(await EntriesAsync(orderId));
        Assert.Equal("order.auto_cancelled", entry.Action);
        Assert.Null(entry.ActorId);
        Assert.Equal("", entry.ActorName);
        Assert.Equal(OrderCode.For(orderId), entry.SubjectLabel);
        Assert.Equal(amount, DataOf(entry).GetProperty("amount").GetDecimal());
    }

    [Fact]
    public async Task Undeliverable_email_of_a_counter_order_records_nothing_but_the_sale()
    {
        var (screening, _) = await NewScreeningAsync();
        var host = NewHost();
        using var admin = await AdminOfAsync(host);
        var orderId = await CounterOrders.SellAsync(admin, screening.Id, "card", "till@example.com", "C3");

        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandleEmailUndeliverableAsync(orderId, Ct);
        }

        var entry = Assert.Single(await EntriesAsync(orderId));
        Assert.Equal("counter.sold", entry.Action);
        Assert.Equal("card", DataOf(entry).GetProperty("method").GetString());
    }
}
