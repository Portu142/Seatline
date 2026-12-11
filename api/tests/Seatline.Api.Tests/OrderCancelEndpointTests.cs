using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>POST /api/orders/{id}/cancel and the <c>cancellableUntil</c> field of the order.</summary>
[Collection(ApiCollection.Name)]
public sealed class OrderCancelEndpointTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private sealed record Purchase(Guid OrderId, Guid UserId, string Token, DateTimeOffset StartsAt);

    private sealed record Host(WebApplicationFactory<Program> App, RecordingPaymentGateway Gateway) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => App.DisposeAsync();

        public HttpClient ClientFor(string token)
        {
            var client = App.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return client;
        }
    }

    private Host NewHost(Action<IWebHostBuilder>? configure = null)
    {
        var gateway = new RecordingPaymentGateway();
        var app = factory.WithWebHostBuilder(b =>
        {
            configure?.Invoke(b);
            b.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPaymentGateway>();
                services.AddSingleton<IPaymentGateway>(gateway);
            });
        });
        return new Host(app, gateway);
    }

    private async Task<ScreeningDto> NewScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
    }

    /// <summary>A new customer buys one seat of <paramref name="screening"/> and pays; the confirmation is set to <paramref name="confirmation"/>.</summary>
    private Task<Purchase> BuyAsync(Host host, ScreeningDto screening, string label, OutgoingEmailStatus confirmation) =>
        BuyManyAsync(host, screening, confirmation, null, label);

    /// <summary>
    /// Like <see cref="BuyAsync"/> for several seats; a new customer, or the customer of <paramref name="sameCustomer"/>
    /// for a second order.
    /// </summary>
    private async Task<Purchase> BuyManyAsync(
        Host host, ScreeningDto screening, OutgoingEmailStatus confirmation, Purchase? sameCustomer,
        params string[] labels)
    {
        Guid userId;
        string token;
        if (sameCustomer is null)
        {
            var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
            userId = user.UserId;
            token = user.Client.DefaultRequestHeaders.Authorization!.Parameter!;
        }
        else
        {
            userId = sameCustomer.UserId;
            token = sameCustomer.Token;
        }

        using var client = host.ClientFor(token);

        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screening.Id}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var body = new CheckoutRequest(
            "en", [.. labels.Select(l => new SeatTypeChoice(S(l), DefaultTicketTypes.GeneralId))], null);
        var checkoutResponse = await client.PostAsJsonAsync($"/api/holds/{hold.HoldId}/checkout", body, Ct);
        Assert.Equal(HttpStatusCode.OK, checkoutResponse.StatusCode);
        var orderId = (await checkoutResponse.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;

        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var status = await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct);
            Assert.Equal(OrderStatus.Paid, status);
        }

        await factory.WithDbAsync(db => db.OutgoingEmails
            .Where(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Confirmation)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, confirmation), Ct));
        return new Purchase(orderId, userId, token, screening.StartsAt);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;

    private static Task<HttpResponseMessage> CancelAsync(HttpClient client, Guid orderId) =>
        client.PostAsync($"/api/orders/{orderId}/cancel", null, Ct);

    private static Task<HttpResponseMessage> CancelWithAsync(HttpClient client, Guid orderId, string json) =>
        client.PostAsync($"/api/orders/{orderId}/cancel", new StringContent(json, Encoding.UTF8, "application/json"), Ct);

    private static Task<HttpResponseMessage> CancelTicketsAsync(HttpClient client, Guid orderId, params Guid[] ticketIds) =>
        client.PostAsJsonAsync($"/api/orders/{orderId}/cancel", new CancelOrderRequest(ticketIds), Ct);

    private Task<List<Ticket>> TicketsAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Tickets.AsNoTracking()
            .Where(t => t.OrderId == orderId).OrderBy(t => t.Row).ThenBy(t => t.Number).ToListAsync(Ct));

    private Task<Order> OrderAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, Ct));

    [Fact]
    public async Task Cancel_returns_the_refunded_order()
    {
        var host = NewHost();
        var purchase = await BuyAsync(host, await NewScreeningAsync(), "F1", OutgoingEmailStatus.Sent);
        using var client = host.ClientFor(purchase.Token);

        var response = await CancelAsync(client, purchase.OrderId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var order = await JsonAsync(response);
        Assert.Equal("Refunded", order.GetProperty("status").GetString());
        Assert.Equal("customer_cancelled", order.GetProperty("refundReason").GetString());
        Assert.Equal(JsonValueKind.Null, order.GetProperty("cancellableUntil").ValueKind);
    }

    [Fact]
    public async Task More_ticket_ids_than_an_order_can_have_is_400_and_nothing_is_cancelled()
    {
        var host = NewHost();
        var purchase = await BuyAsync(host, await NewScreeningAsync(), "F8", OutgoingEmailStatus.Sent);
        using var client = host.ClientFor(purchase.Token);
        var tooMany = Enumerable.Range(0, HoldOptions.MaxSeatsLimit + 1).Select(_ => Guid.NewGuid()).ToArray();

        var response = await CancelTicketsAsync(client, purchase.OrderId, tooMany);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(purchase.OrderId)).Status);
    }

    [Fact]
    public async Task Refusals_are_409_with_a_reason_and_unknown_or_foreign_is_404_and_anonymous_401()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var confirming = await BuyAsync(host, screening, "F2", OutgoingEmailStatus.Pending);
        var cancelled = await BuyAsync(host, screening, "F3", OutgoingEmailStatus.Sent);
        using var client = host.ClientFor(confirming.Token);
        using var owner = host.ClientFor(cancelled.Token);

        var confirmingResponse = await CancelAsync(client, confirming.OrderId);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(owner, cancelled.OrderId)).StatusCode);
        var again = await CancelAsync(owner, cancelled.OrderId);
        var foreign = await CancelAsync(client, cancelled.OrderId);
        using var anonymous = host.App.CreateClient();
        var anonymousResponse = await CancelAsync(anonymous, cancelled.OrderId);

        Assert.Equal(HttpStatusCode.Conflict, confirmingResponse.StatusCode);
        var problem = await JsonAsync(confirmingResponse);
        Assert.Equal("confirming", problem.GetProperty("reason").GetString());
        Assert.Equal("Order cannot be cancelled.", problem.GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("not_paid", (await JsonAsync(again)).GetProperty("reason").GetString());
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal("Order not found.", (await JsonAsync(foreign)).GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);
    }

    [Fact]
    public async Task Parallel_cancels_refund_once()
    {
        var host = NewHost(b => b.UseSetting("RateLimiting:HoldRequestsPerMinute", "1000"));
        var purchase = await BuyAsync(host, await NewScreeningAsync(), "F4", OutgoingEmailStatus.Sent);
        using var client = host.ClientFor(purchase.Token);

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => CancelAsync(client, purchase.OrderId)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        var refused = responses.Where(r => r.StatusCode != HttpStatusCode.OK).ToList();
        Assert.Equal(9, refused.Count);
        foreach (var r in refused)
        {
            Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            Assert.Equal("not_paid", (await JsonAsync(r)).GetProperty("reason").GetString());
        }

        Assert.Equal(1, host.Gateway.Refunds.Count(r => r.PaymentId == $"pi_{purchase.OrderId:N}"));
        var emails = await factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking()
            .Where(e => e.OrderId == purchase.OrderId && e.Kind == OutgoingEmailKind.Cancellation).CountAsync(Ct));
        Assert.Equal(1, emails);
    }

    [Fact]
    public async Task Cancellable_until_follows_the_rules()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var sent = await BuyAsync(host, screening, "F5", OutgoingEmailStatus.Sent);
        var pending = await BuyAsync(host, screening, "F6", OutgoingEmailStatus.Pending);
        var late = await BuyAsync(host, screening, "F7", OutgoingEmailStatus.Sent);
        var refunded = await BuyAsync(host, screening, "F8", OutgoingEmailStatus.Sent);
        var deadline = screening.StartsAt - TimeSpan.FromHours(2);

        async Task<DateTimeOffset?> UntilAsync(Purchase p)
        {
            using var client = host.ClientFor(p.Token);
            var order = await JsonAsync(await client.GetAsync($"/api/orders/{p.OrderId}", Ct));
            var value = order.GetProperty("cancellableUntil");
            return value.ValueKind == JsonValueKind.Null ? null : value.GetDateTimeOffset();
        }

        async Task<DateTimeOffset?> UntilAtAsync(Purchase p, DateTimeOffset now)
        {
            await using var scope = host.App.Services.CreateAsyncScope();
            var dto = await OrderQueries.GetDtoAsync(
                scope.ServiceProvider.GetRequiredService<AppDbContext>(), p.OrderId, p.UserId, false,
                new FakeTimeProvider(now), TimeSpan.FromHours(2), Ct);
            return dto!.CancellableUntil;
        }

        Assert.Equal(deadline, await UntilAsync(sent));
        Assert.Null(await UntilAsync(pending));
        Assert.Equal(deadline, await UntilAtAsync(late, deadline));
        Assert.Null(await UntilAtAsync(late, deadline.AddMinutes(1)));
        using (var client = host.ClientFor(refunded.Token))
        {
            Assert.Equal(HttpStatusCode.OK, (await CancelAsync(client, refunded.OrderId)).StatusCode);
        }

        Assert.Null(await UntilAsync(refunded));
    }

    [Fact]
    public async Task Cancellable_until_is_null_for_a_failed_confirmation_and_a_cancelled_screening()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var failed = await BuyAsync(host, screening, "G1", OutgoingEmailStatus.Failed);
        var inCancelled = await BuyAsync(host, screening, "G2", OutgoingEmailStatus.Sent);

        async Task<JsonElement> ReadAsync(Purchase p)
        {
            using var client = host.ClientFor(p.Token);
            return (await JsonAsync(await client.GetAsync($"/api/orders/{p.OrderId}", Ct))).GetProperty("cancellableUntil");
        }

        Assert.Equal(JsonValueKind.Null, (await ReadAsync(failed)).ValueKind);
        Assert.NotEqual(JsonValueKind.Null, (await ReadAsync(inCancelled)).ValueKind);

        // Never leave a Paid order on a Cancelled screening in the shared DB: restore it before asserting.
        await factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screening.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Cancelled), Ct));
        try
        {
            Assert.Equal(JsonValueKind.Null, (await ReadAsync(inCancelled)).ValueKind);
            using var client = host.ClientFor(inCancelled.Token);
            var response = await CancelAsync(client, inCancelled.OrderId);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("screening_cancelled", (await JsonAsync(response)).GetProperty("reason").GetString());
        }
        finally
        {
            await factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screening.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Scheduled), Ct));
        }
    }

    [Fact]
    public async Task Cancel_past_the_window_is_409_too_late()
    {
        // The window is longer than the time left, so the real-clock host refuses without a fake clock.
        var host = NewHost(b => b.UseSetting("Cancellations:Window", "36500.00:00:00"));
        var purchase = await BuyAsync(host, await NewScreeningAsync(), "G3", OutgoingEmailStatus.Sent);
        using var client = host.ClientFor(purchase.Token);

        var response = await CancelAsync(client, purchase.OrderId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("too_late", (await JsonAsync(response)).GetProperty("reason").GetString());
        var order = await JsonAsync(await client.GetAsync($"/api/orders/{purchase.OrderId}", Ct));
        Assert.Equal(JsonValueKind.Null, order.GetProperty("cancellableUntil").ValueKind);
    }

    [Fact]
    public async Task Cancel_is_rate_limited()
    {
        var host = NewHost(b => b.UseSetting("RateLimiting:HoldRequestsPerMinute", "3"));
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        using var client = host.ClientFor(user.Client.DefaultRequestHeaders.Authorization!.Parameter!);

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            statuses.Add((await CancelAsync(client, Guid.NewGuid())).StatusCode);
        }

        Assert.All(statuses.Take(3), s => Assert.NotEqual(HttpStatusCode.TooManyRequests, s));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[3]);
    }

    [Fact]
    public async Task Cancel_with_ticket_ids_cancels_only_those()
    {
        var host = NewHost();
        var purchase = await BuyManyAsync(
            host, await NewScreeningAsync(), OutgoingEmailStatus.Sent, null, "J14", "J15");
        using var client = host.ClientFor(purchase.Token);
        var tickets = await TicketsAsync(purchase.OrderId);
        var j15 = tickets.Single(t => t.Number == 15);

        var response = await CancelTicketsAsync(client, purchase.OrderId, j15.Id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var order = await JsonAsync(response);
        Assert.Equal("Paid", order.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, order.GetProperty("cancellableUntil").ValueKind);
        var shown = order.GetProperty("tickets").EnumerateArray().ToList();
        Assert.Equal(["J14", "J15"], shown.Select(t => t.GetProperty("row").GetString() + t.GetProperty("number").GetInt32()));
        Assert.Equal(["Valid", "Cancelled"], shown.Select(t => t.GetProperty("status").GetString()));
        Assert.Equal(tickets.Select(t => t.Id), shown.Select(t => t.GetProperty("id").GetGuid()));
        Assert.Equal(tickets.Select(t => t.SeatId), shown.Select(t => t.GetProperty("seatId").GetGuid()));
        Assert.Equal(tickets.Select(t => t.PaidPrice), shown.Select(t => t.GetProperty("price").GetDecimal()));
        var refund = Assert.Single(order.GetProperty("refunds").EnumerateArray());
        Assert.Equal(j15.PaidPrice, refund.GetProperty("amount").GetDecimal());
        Assert.Equal("Refunded", refund.GetProperty("status").GetString());
        Assert.Equal("customer_cancelled", refund.GetProperty("reason").GetString());
        Assert.NotEqual(default, refund.GetProperty("createdAt").GetDateTimeOffset());
        var seat = Assert.Single(refund.GetProperty("seats").EnumerateArray());
        Assert.Equal("J", seat.GetProperty("row").GetString());
        Assert.Equal(15, seat.GetProperty("number").GetInt32());
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(purchase.OrderId)).Status);
    }

    [Fact]
    public async Task Cancel_without_a_body_or_with_an_empty_list_cancels_every_valid_ticket()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var none = await BuyManyAsync(host, screening, OutgoingEmailStatus.Sent, null, "A1", "A2");
        var empty = await BuyManyAsync(host, screening, OutgoingEmailStatus.Sent, null, "A3", "A4");
        var list = await BuyManyAsync(host, screening, OutgoingEmailStatus.Sent, null, "A5", "A6");

        using (var client = host.ClientFor(none.Token))
        {
            Assert.Equal(HttpStatusCode.OK, (await CancelAsync(client, none.OrderId)).StatusCode);
        }

        using (var client = host.ClientFor(empty.Token))
        {
            Assert.Equal(HttpStatusCode.OK, (await CancelWithAsync(client, empty.OrderId, "{}")).StatusCode);
        }

        using (var client = host.ClientFor(list.Token))
        {
            var response = await CancelWithAsync(client, list.OrderId, "{\"ticketIds\":[]}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("Refunded", (await JsonAsync(response)).GetProperty("status").GetString());
        }

        foreach (var purchase in new[] { none, empty, list })
        {
            Assert.Equal(OrderStatus.Refunded, (await OrderAsync(purchase.OrderId)).Status);
            Assert.All(await TicketsAsync(purchase.OrderId), t => Assert.Equal(TicketStatus.Cancelled, t.Status));
        }
    }

    [Fact]
    public async Task Ticket_of_another_order_is_400_and_changes_nothing()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var first = await BuyManyAsync(host, screening, OutgoingEmailStatus.Sent, null, "B1", "B2");
        var second = await BuyManyAsync(host, screening, OutgoingEmailStatus.Sent, first, "B3", "B4");
        using var client = host.ClientFor(first.Token);
        var own = (await TicketsAsync(first.OrderId))[0];
        var foreign = (await TicketsAsync(second.OrderId))[0];

        var alone = await CancelTicketsAsync(client, first.OrderId, foreign.Id);
        var mixed = await CancelTicketsAsync(client, first.OrderId, own.Id, foreign.Id);

        foreach (var response in new[] { alone, mixed })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("Ticket not in this order.", (await JsonAsync(response)).GetProperty("title").GetString());
        }

        foreach (var purchase in new[] { first, second })
        {
            Assert.Equal(OrderStatus.Paid, (await OrderAsync(purchase.OrderId)).Status);
            Assert.All(await TicketsAsync(purchase.OrderId), t => Assert.Equal(TicketStatus.Valid, t.Status));
            Assert.Empty(await factory.RefundsOfAsync(purchase.OrderId));
        }
    }

    [Fact]
    public async Task Malformed_ticket_ids_are_400()
    {
        var host = NewHost();
        var purchase = await BuyManyAsync(host, await NewScreeningAsync(), OutgoingEmailStatus.Sent, null, "C1", "C2");
        using var client = host.ClientFor(purchase.Token);

        var response = await CancelWithAsync(client, purchase.OrderId, "{\"ticketIds\":\"x\"}");
        var notGuids = await CancelWithAsync(client, purchase.OrderId, "{\"ticketIds\":[\"x\"]}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, notGuids.StatusCode);
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(purchase.OrderId)).Status);
        Assert.All(await TicketsAsync(purchase.OrderId), t => Assert.Equal(TicketStatus.Valid, t.Status));
        Assert.Empty(await factory.RefundsOfAsync(purchase.OrderId));
    }

    [Fact]
    public async Task Already_cancelled_is_409_with_reason()
    {
        var host = NewHost();
        var purchase = await BuyManyAsync(host, await NewScreeningAsync(), OutgoingEmailStatus.Sent, null, "D1", "D2");
        using var client = host.ClientFor(purchase.Token);
        var first = (await TicketsAsync(purchase.OrderId))[0];
        Assert.Equal(HttpStatusCode.OK, (await CancelTicketsAsync(client, purchase.OrderId, first.Id)).StatusCode);

        var again = await CancelTicketsAsync(client, purchase.OrderId, first.Id);

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("already_cancelled", (await JsonAsync(again)).GetProperty("reason").GetString());
        Assert.Single(await factory.RefundsOfAsync(purchase.OrderId));
    }

    [Fact]
    public async Task Payment_time_refunds_are_listed_without_seats()
    {
        var host = NewHost();
        var purchase = await BuyManyAsync(host, await NewScreeningAsync(), OutgoingEmailStatus.Sent, null, "E1");
        var order = await OrderAsync(purchase.OrderId);
        await factory.WithDbAsync(async db =>
        {
            db.Refunds.Add(new Refund
            {
                Id = Guid.NewGuid(),
                OrderId = purchase.OrderId,
                Amount = order.Amount,
                Reason = RefundReasons.SeatsTaken,
                Status = RefundStatus.Refunded,
                IdempotencyKey = $"refund-{purchase.OrderId}",
                ClosesOrder = true,
                CreatedAt = DateTimeOffset.UtcNow,
                CompletedAt = DateTimeOffset.UtcNow,
            });
            await db.Orders.Where(o => o.Id == purchase.OrderId).ExecuteUpdateAsync(
                s => s.SetProperty(o => o.Status, OrderStatus.Refunded)
                    .SetProperty(o => o.RefundReason, RefundReasons.SeatsTaken)
                    .SetProperty(o => o.ClosedAt, DateTimeOffset.UtcNow), Ct);
            await db.SaveChangesAsync(Ct);
        });
        using var client = host.ClientFor(purchase.Token);

        var body = await JsonAsync(await client.GetAsync($"/api/orders/{purchase.OrderId}", Ct));

        var refund = Assert.Single(body.GetProperty("refunds").EnumerateArray());
        Assert.Equal("seats_taken", refund.GetProperty("reason").GetString());
        Assert.Equal(order.Amount, refund.GetProperty("amount").GetDecimal());
        Assert.Equal(0, refund.GetProperty("seats").GetArrayLength());
    }

    [Fact]
    public async Task Cancellable_until_is_null_without_a_valid_ticket()
    {
        var host = NewHost();
        var purchase = await BuyManyAsync(host, await NewScreeningAsync(), OutgoingEmailStatus.Sent, null, "F1", "F2");
        using var client = host.ClientFor(purchase.Token);
        var tickets = await TicketsAsync(purchase.OrderId);
        var before = await JsonAsync(await client.GetAsync($"/api/orders/{purchase.OrderId}", Ct));
        Assert.NotEqual(JsonValueKind.Null, before.GetProperty("cancellableUntil").ValueKind);

        Assert.Equal(HttpStatusCode.OK, (await CancelTicketsAsync(client, purchase.OrderId, tickets[0].Id)).StatusCode);
        await factory.WithDbAsync(db => db.Tickets.Where(t => t.Id == tickets[1].Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TicketStatus.Used), Ct));

        var after = await JsonAsync(await client.GetAsync($"/api/orders/{purchase.OrderId}", Ct));
        Assert.Equal("Paid", after.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("cancellableUntil").ValueKind);
    }

    [Fact]
    public async Task Pdf_of_a_partly_cancelled_order_leaves_out_cancelled_seats()
    {
        var host = NewHost();
        var purchase = await BuyManyAsync(
            host, await NewScreeningAsync(), OutgoingEmailStatus.Sent, null, "G1", "G2", "G3");
        using var client = host.ClientFor(purchase.Token);
        var tickets = await TicketsAsync(purchase.OrderId);
        Assert.Equal(HttpStatusCode.OK, (await CancelTicketsAsync(client, purchase.OrderId, tickets[1].Id)).StatusCode);

        var response = await client.GetAsync($"/api/orders/{purchase.OrderId}/tickets.pdf", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, TicketPdfTests.PageCount(await response.Content.ReadAsByteArrayAsync(Ct)));
    }
}
