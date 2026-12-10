using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Seatline.Api.Catalog;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class TicketTests(SeatlineApiFactory factory)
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

    private Task<List<Ticket>> TicketsAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Tickets.AsNoTracking()
            .Where(t => t.OrderId == orderId)
            .OrderBy(t => t.Row).ThenBy(t => t.Number)
            .ToListAsync(Ct));

    /// <summary>A customer buys the given seats of a new screening; returns the paid order and its screening.</summary>
    private async Task<(Guid OrderId, Guid ScreeningId, Guid UserId)> PaidOrderAsync(params string[] labels)
    {
        var screening = await NewScreeningAsync();
        var (host, _) = NewHost();
        using (host)
        {
            var users = await TestUsers.CreateCustomersAsync(factory, 1);
            using var client = ClientOf(host, users[0].Client);
            var hold = await HoldOkAsync(client, screening.Id, labels);
            var orderId = await CheckoutOkAsync(client, hold.HoldId);
            Assert.Equal(OrderStatus.Paid, await PaidAsync(host, orderId));
            return (orderId, screening.Id, users[0].UserId);
        }
    }

    [Fact]
    public async Task Paying_creates_one_ticket_per_seat()
    {
        var (orderId, screeningId, _) = await PaidOrderAsync("A1", "A2", "B7");

        var tickets = await TicketsAsync(orderId);
        var order = await factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, Ct));

        Assert.Equal(3, tickets.Count);
        Assert.Equal(["A1", "A2", "B7"], tickets.Select(t => $"{t.Row}{t.Number}"));
        Assert.Equal([S("A1"), S("A2"), S("B7")], tickets.Select(t => t.SeatId));
        Assert.All(tickets, t =>
        {
            Assert.Equal(TicketStatus.Valid, t.Status);
            Assert.Equal(orderId, t.OrderId);
            Assert.Equal(screeningId, t.ScreeningId);
            Assert.Equal(order.PaidAt, t.CreatedAt);
            Assert.Null(t.UsedAt);
            Assert.Null(t.UsedByUserId);
            Assert.Equal(7, t.Id.Version);
        });
        Assert.Equal(3, tickets.Select(t => t.Id).Distinct().Count());

        var storedStatus = await factory.WithDbAsync(db => db.Database
            .SqlQuery<string>($"""SELECT "Status" AS "Value" FROM "Tickets" WHERE "OrderId" = {orderId}""")
            .Distinct()
            .ToListAsync(Ct));
        Assert.Equal(["Valid"], storedStatus);
    }

    [Fact]
    public async Task Redelivered_paid_event_creates_no_more_tickets()
    {
        var screening = await NewScreeningAsync();
        var (host, _) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "C1", "C2");
        var orderId = await CheckoutOkAsync(client, hold.HoldId);
        await PaidAsync(host, orderId);
        var first = await TicketsAsync(orderId);

        Assert.Equal(OrderStatus.Paid, await PaidAsync(host, orderId));

        var second = await TicketsAsync(orderId);
        Assert.Equal(2, second.Count);
        Assert.Equal(first.Select(t => t.Id), second.Select(t => t.Id));
    }

    [Fact]
    public async Task Refunded_order_has_no_tickets()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var payer = ClientOf(host, users[0].Client);
        using var other = ClientOf(host, users[1].Client);
        var hold = await HoldOkAsync(payer, screening.Id, "D1", "D2");
        var orderId = await CheckoutOkAsync(payer, hold.HoldId);
        await ExpireHoldAsync(hold.HoldId);
        await HoldOkAsync(other, screening.Id, "D2");

        Assert.Equal(OrderStatus.Refunded, await PaidAsync(host, orderId));
        Assert.Equal(OrderStatus.Refunded, await PaidAsync(host, orderId));

        Assert.Single(gateway.Refunds);
        Assert.Empty(await TicketsAsync(orderId));
        Assert.False(await factory.WithDbAsync(db => db.Tickets.AnyAsync(t => t.ScreeningId == screening.Id, Ct)));
    }

    [Fact]
    public async Task Database_refuses_two_tickets_for_the_same_screening_seat()
    {
        var (orderId, screeningId, _) = await PaidOrderAsync("E4");

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => factory.WithDbAsync(async db =>
        {
            db.Tickets.Add(new Ticket
            {
                Id = Guid.CreateVersion7(),
                OrderId = orderId,
                ScreeningId = screeningId,
                SeatId = S("E4"),
                Row = "E",
                Number = 4,
                TicketTypeId = DefaultTicketTypes.GeneralId,
                PaidPrice = 9.50m,
                Status = TicketStatus.Valid,
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
        }));

        var postgres = Assert.IsType<PostgresException>(ex.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, postgres.SqlState);
        Assert.Single(await TicketsAsync(orderId));
    }

    [Fact]
    public async Task Backfill_gives_old_paid_orders_their_tickets_once()
    {
        var (orderId, screeningId, _) = await PaidOrderAsync("F1", "F2");
        // An order paid before tickets existed: Paid, seats sold, no tickets.
        await factory.WithDbAsync(db => db.Tickets.Where(t => t.OrderId == orderId).ExecuteDeleteAsync(Ct));
        Assert.Empty(await TicketsAsync(orderId));

        var backfilled = await BackfillAsync();

        Assert.True(backfilled.TicketedOrders >= 1);
        var tickets = await TicketsAsync(orderId);
        Assert.Equal(["F1", "F2"], tickets.Select(t => $"{t.Row}{t.Number}"));
        Assert.All(tickets, t =>
        {
            Assert.Equal(TicketStatus.Valid, t.Status);
            Assert.Equal(screeningId, t.ScreeningId);
        });

        var again = await BackfillAsync();

        Assert.Equal(new BackfillResult(0, 0), again);
        Assert.Equal(tickets.Select(t => t.Id), (await TicketsAsync(orderId)).Select(t => t.Id));
    }

    private async Task<BackfillResult> BackfillAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TicketBackfill>().RunAsync(Ct);
    }

    [Theory]
    [InlineData("")]
    [InlineData("too-short-signing-key")]
    public void Missing_signing_key_stops_the_api(string key)
    {
        using var broken = factory.WithWebHostBuilder(b => b.UseSetting("Tickets:SigningKey", key));

        var ex = Assert.ThrowsAny<Exception>(() => broken.CreateClient());

        Assert.Contains("Tickets:SigningKey", ex.ToString());
    }

    [Fact]
    public void Ticket_codes_are_a_singleton_using_the_configured_key()
    {
        var codes = factory.Services.GetRequiredService<TicketCodes>();

        Assert.Same(codes, factory.Services.GetRequiredService<TicketCodes>());
        var code = codes.Create(Guid.CreateVersion7());
        Assert.True(codes.TryVerify(code, out _));
    }
}
