using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Seatline.Api.Activity;
using Seatline.Api.Catalog;
using Seatline.Api.Door;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>
/// The box office cancelling a single customer order: the handler step (<c>CancelByBoxOfficeAsync</c>: no window,
/// refused once the screening starts, used tickets, confirmation in flight, races, sweeper resume) and the admin
/// endpoints (<c>GET /api/admin/orders?email=</c>, <c>POST /api/admin/orders/{id}/cancel</c>).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class BoxOfficeOrderCancelTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private sealed record Host(WebApplicationFactory<Program> App, RecordingPaymentGateway Gateway) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => App.DisposeAsync();
    }

    private sealed record Purchase(Guid OrderId, Guid UserId, DateTimeOffset StartsAt);

    private Host NewHost()
    {
        var gateway = new RecordingPaymentGateway();
        var app = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(gateway);
        }));
        return new Host(app, gateway);
    }

    private async Task<ScreeningDto> NewScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
    }

    /// <summary>
    /// A customer (a new one unless <paramref name="user"/> is given) holds and pays for the seats; the confirmation
    /// email row is then set to <paramref name="confirmation"/>.
    /// </summary>
    private async Task<Purchase> BuyAsync(
        Host host, ScreeningDto screening, OutgoingEmailStatus confirmation, Guid? user, params string[] labels)
    {
        var customer = user is null ? (await TestUsers.CreateCustomersAsync(factory, 1))[0] : default;
        var userId = user ?? customer.UserId;
        var client = customer.Client;
        if (client is null)
        {
            var token = await TokenOfAsync(userId);
            client = factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using (client)
        {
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

            await SetConfirmationAsync(orderId, confirmation);
            return new Purchase(orderId, userId, screening.StartsAt);
        }
    }

    private async Task<string> TokenOfAsync(Guid userId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var user = await scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<Seatline.Api.Data.AppUser>>()
            .FindByIdAsync(userId.ToString());
        var auth = await scope.ServiceProvider.GetRequiredService<Seatline.Api.Auth.TokenService>().IssueAsync(user!, Ct);
        return auth.AccessToken;
    }

    private Task<Purchase> BuyAsync(Host host, ScreeningDto screening, params string[] labels) =>
        BuyAsync(host, screening, OutgoingEmailStatus.Sent, null, labels);

    private Task SetConfirmationAsync(Guid orderId, OutgoingEmailStatus status) =>
        factory.WithDbAsync(db => db.OutgoingEmails
            .Where(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Confirmation)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, status), Ct));

    private static async Task<string?> BoxOfficeCancelAsync(
        WebApplicationFactory<Program> host, Guid orderId, TimeProvider? clock = null)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var handler = clock is null
            ? scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            : ActivatorUtilities.CreateInstance<PaymentEventHandler>(scope.ServiceProvider, clock);
        return await handler.CancelByBoxOfficeAsync(orderId, ActivityActor.System, Ct);
    }

    private static async Task<string?> BoxOfficeCancelAsync(
        WebApplicationFactory<Program> host, Guid orderId, Guid[] ticketIds)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            .CancelByBoxOfficeAsync(orderId, ticketIds, ActivityActor.System, Ct);
    }

    private static async Task<string?> CustomerCancelAsync(WebApplicationFactory<Program> host, Purchase purchase)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            .CancelByCustomerAsync(purchase.OrderId, purchase.UserId, Ct);
    }

    private Task<Order> OrderAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, Ct));

    private Task<List<Ticket>> TicketsAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Tickets.AsNoTracking()
            .Where(t => t.OrderId == orderId).OrderBy(t => t.Number).ToListAsync(Ct));

    private Task<List<OutgoingEmail>> EmailsAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking().Where(e => e.OrderId == orderId).ToListAsync(Ct));

    private Task<List<SeatReservation>> RowsAsync(Guid screeningId) =>
        factory.WithDbAsync(db => db.SeatReservations.AsNoTracking()
            .Where(r => r.ScreeningId == screeningId).ToListAsync(Ct));

    private static int RefundsOf(Host host, Guid orderId) =>
        host.Gateway.Refunds.Count(r => r.PaymentId == $"pi_{orderId:N}");

    private async Task<TicketVerdictDto> ScanAsync(Host host, Guid screeningId, Guid ticketId, Guid staffId)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        var code = scope.ServiceProvider.GetRequiredService<TicketCodes>().Create(ticketId);
        var verdict = await scope.ServiceProvider.GetRequiredService<DoorValidation>()
            .ValidateAsync(screeningId, code, staffId, Ct);
        return verdict ?? throw new InvalidOperationException("The screening was not found.");
    }

    private async Task<string> EmailOfAsync(Guid userId) =>
        await factory.WithDbAsync(db => db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => u.Email!).SingleAsync(Ct));

    /// <summary>Moves the screening far into the past (its own slot, 20 years back), so it "has started". Its Paid order is left there on purpose: a Paid order on a started screening is inert and never swept (precedent: PaymentEventTests).</summary>
    private Task StartScreeningAsync(Guid screeningId, DateTimeOffset startsAt) =>
        factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screeningId).ExecuteUpdateAsync(
            s => s.SetProperty(x => x.StartsAt, startsAt.AddYears(-20))
                .SetProperty(x => x.EndsAt, startsAt.AddYears(-20).AddHours(2)), Ct));

    private async Task<IAsyncDisposable> FailReleaseOfHoldAsync(Guid holdId)
    {
        // Identifiers and a Guid literal from the test itself (DDL cannot take parameters).
        var name = $"test_fail_boxoffice_release_{holdId:N}";
        var arm = $"""
            CREATE FUNCTION {name}() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF OLD."HoldId" = '{holdId}' THEN RAISE EXCEPTION 'release failed (test)'; END IF;
                RETURN OLD;
            END $$;
            CREATE TRIGGER {name} BEFORE DELETE ON "SeatReservations" FOR EACH ROW EXECUTE FUNCTION {name}();
            """;
        await factory.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(arm, Ct));
        return new Disarm(factory, name);
    }

    private sealed class Disarm(SeatlineApiFactory factory, string name) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            var disarm = $"""DROP TRIGGER IF EXISTS {name} ON "SeatReservations"; DROP FUNCTION IF EXISTS {name}();""";
            await factory.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(disarm));
        }
    }

    [Fact]
    public async Task Box_office_cancels_a_paid_order_inside_two_hours()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(host, screening, "A1", "A2");
        var holdId = (await OrderAsync(purchase.OrderId)).HoldId;
        var thirtyMinutesBefore = new FakeTimeProvider(screening.StartsAt - TimeSpan.FromMinutes(30));

        Assert.Null(await BoxOfficeCancelAsync(host.App, purchase.OrderId, thirtyMinutesBefore));

        var order = await OrderAsync(purchase.OrderId);
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal("box_office_cancelled", order.RefundReason);
        Assert.Equal(2, (await TicketsAsync(purchase.OrderId)).Count);
        Assert.All(await TicketsAsync(purchase.OrderId), t => Assert.Equal(TicketStatus.Cancelled, t.Status));
        Assert.DoesNotContain(await RowsAsync(screening.Id), r => r.HoldId == holdId && r.Status == ReservationStatus.Sold);
        Assert.Empty(await RowsAsync(screening.Id));
        Assert.Equal(1, RefundsOf(host, purchase.OrderId));
        Assert.Single(await EmailsAsync(purchase.OrderId), e => e.Kind == OutgoingEmailKind.Cancellation);
    }

    [Fact]
    public async Task Box_office_cannot_cancel_after_the_start()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var started = await BuyAsync(host, screening, "A5");
        var justBefore = await BuyAsync(host, screening, "A6");

        Assert.Equal(
            CancelRefusals.ScreeningStarted,
            await BoxOfficeCancelAsync(host.App, started.OrderId, new FakeTimeProvider(screening.StartsAt)));
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(started.OrderId)).Status);
        Assert.All(await TicketsAsync(started.OrderId), t => Assert.Equal(TicketStatus.Valid, t.Status));
        Assert.Equal(0, RefundsOf(host, started.OrderId));

        Assert.Null(await BoxOfficeCancelAsync(
            host.App, justBefore.OrderId, new FakeTimeProvider(screening.StartsAt - TimeSpan.FromSeconds(1))));
        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(justBefore.OrderId)).Status);
    }

    [Fact]
    public async Task Box_office_cannot_cancel_a_used_ticket()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(host, screening, "A8", "A9");
        var validator = await factory.LoginAsync("validator@seatline.dev");
        var tickets = await TicketsAsync(purchase.OrderId);
        Assert.Equal("Valid", (await ScanAsync(host, screening.Id, tickets[0].Id, validator.User.Id)).Result);

        // The used ticket chosen (alone or with a valid one): refused, nothing changes.
        Assert.Equal(
            CancelRefusals.TicketUsed, await BoxOfficeCancelAsync(host.App, purchase.OrderId, [tickets[0].Id]));
        Assert.Equal(
            CancelRefusals.TicketUsed,
            await BoxOfficeCancelAsync(host.App, purchase.OrderId, [tickets[1].Id, tickets[0].Id]));

        var order = await OrderAsync(purchase.OrderId);
        Assert.Equal(OrderStatus.Paid, order.Status);
        Assert.Null(order.RefundReason);
        var after = await TicketsAsync(purchase.OrderId);
        Assert.Equal(TicketStatus.Used, after[0].Status);
        Assert.Equal(TicketStatus.Valid, after[1].Status);
        Assert.Equal(0, RefundsOf(host, purchase.OrderId));
        Assert.DoesNotContain(await EmailsAsync(purchase.OrderId), e => e.Kind == OutgoingEmailKind.Cancellation);
    }

    [Fact]
    public async Task Box_office_waits_for_the_confirmation()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(host, screening, OutgoingEmailStatus.Pending, null, "B1");

        try
        {
            Assert.Equal(CancelRefusals.Confirming, await BoxOfficeCancelAsync(host.App, purchase.OrderId));
            await SetConfirmationAsync(purchase.OrderId, OutgoingEmailStatus.Failed);
            Assert.Equal(CancelRefusals.Confirming, await BoxOfficeCancelAsync(host.App, purchase.OrderId));

            Assert.Equal(OrderStatus.Paid, (await OrderAsync(purchase.OrderId)).Status);
            Assert.Equal(0, RefundsOf(host, purchase.OrderId));
        }
        finally
        {
            await SetConfirmationAsync(purchase.OrderId, OutgoingEmailStatus.Sent); // leave no Pending/Failed row for sweeps
        }
    }

    [Fact]
    public async Task Box_office_refusals_unknown_not_paid_and_cancelled_screening()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        Assert.Equal(CancelRefusals.NotFound, await BoxOfficeCancelAsync(host.App, Guid.NewGuid()));

        var purchase = await BuyAsync(host, screening, "B3");
        Assert.Null(await BoxOfficeCancelAsync(host.App, purchase.OrderId));
        Assert.Equal(CancelRefusals.NotPaid, await BoxOfficeCancelAsync(host.App, purchase.OrderId));
        Assert.Equal(1, RefundsOf(host, purchase.OrderId));

        // A cancelled screening is the screening refund's job. Restored afterwards: a Paid order left on a Cancelled
        // screening in the shared database would be refunded by the next sweep anywhere.
        var cancelled = await NewScreeningAsync();
        var stranded = await BuyAsync(host, cancelled, "B4");
        await factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == cancelled.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Cancelled), Ct));
        try
        {
            Assert.Equal(CancelRefusals.ScreeningCancelled, await BoxOfficeCancelAsync(host.App, stranded.OrderId));
            Assert.Equal(OrderStatus.Paid, (await OrderAsync(stranded.OrderId)).Status);
        }
        finally
        {
            await factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == cancelled.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Scheduled)));
        }
    }

    [Fact]
    public async Task Box_office_and_customer_cancel_race_refunds_once()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();

        for (var i = 1; i <= 10; i++)
        {
            var purchase = await BuyAsync(host, screening, $"C{i}");

            var results = await Task.WhenAll(
                Task.Run(() => BoxOfficeCancelAsync(host.App, purchase.OrderId), Ct),
                Task.Run(() => CustomerCancelAsync(host.App, purchase), Ct));

            Assert.Single(results, r => r is null);
            Assert.Single(results, r => r == CancelRefusals.NotPaid);
            var order = await OrderAsync(purchase.OrderId);
            Assert.Equal(OrderStatus.Refunded, order.Status);
            Assert.Contains(
                order.RefundReason, new[] { RefundReasons.BoxOfficeCancelled, RefundReasons.CustomerCancelled });
            Assert.Equal(1, RefundsOf(host, purchase.OrderId));
            Assert.Single(await EmailsAsync(purchase.OrderId), e => e.Kind == OutgoingEmailKind.Cancellation);
        }

        Assert.Empty(await RowsAsync(screening.Id));
    }

    [Fact]
    public async Task Sweeper_releases_seats_of_a_box_office_cancel()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(host, screening, "D1", "D2");
        var holdId = (await OrderAsync(purchase.OrderId)).HoldId;
        host.Gateway.FailNextRefund = true;

        await using (await FailReleaseOfHoldAsync(holdId))
        {
            Assert.Null(await BoxOfficeCancelAsync(host.App, purchase.OrderId));

            // Committed as Refunding with the box office reason; the gateway was down and the seats are still sold.
            var refunding = await OrderAsync(purchase.OrderId);
            Assert.Equal(OrderStatus.Refunding, refunding.Status);
            Assert.Equal(RefundReasons.BoxOfficeCancelled, refunding.RefundReason);
            Assert.Equal(2, (await RowsAsync(screening.Id)).Count(r => r.Status == ReservationStatus.Sold));
        }

        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var lifecycle = scope.ServiceProvider.GetRequiredService<OrderLifecycle>();
            await lifecycle.ResumeRefundsAsync(Ct);
            await lifecycle.ReleaseCancelledSeatsAsync(Ct);
        }

        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(purchase.OrderId)).Status);
        Assert.Empty(await RowsAsync(screening.Id));
        Assert.Equal(2, RefundsOf(host, purchase.OrderId)); // the failed call and its retry, same key
    }

    // ---- endpoints ----

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;

    private static Task<HttpResponseMessage> SearchAsync(HttpClient client, string email) =>
        client.GetAsync($"/api/admin/orders?email={Uri.EscapeDataString(email)}", Ct);

    private static Task<HttpResponseMessage> CancelAsync(HttpClient client, Guid orderId) =>
        client.PostAsync($"/api/admin/orders/{orderId}/cancel", null, Ct);

    private static Task<HttpResponseMessage> CancelTicketsAsync(HttpClient client, Guid orderId, params Guid[] ticketIds) =>
        client.PostAsJsonAsync($"/api/admin/orders/{orderId}/cancel", new CancelOrderRequest(ticketIds), Ct);

    [Fact]
    public async Task Search_matches_email_case_insensitively_and_trimmed()
    {
        var host = NewHost();
        var purchase = await BuyAsync(host, await NewScreeningAsync(), "E1");
        var email = await EmailOfAsync(purchase.UserId);
        using var admin = host.App.CreateClient();
        admin.DefaultRequestHeaders.Authorization = await AdminAuthAsync();

        var response = await SearchAsync(admin, $"  {email.ToUpperInvariant()} ");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(email, body.GetProperty("customer").GetProperty("email").GetString());
        Assert.Equal("Test customer", body.GetProperty("customer").GetProperty("name").GetString());
        var order = Assert.Single(body.GetProperty("orders").EnumerateArray());
        Assert.Equal(purchase.OrderId, order.GetProperty("id").GetGuid());
        Assert.Equal("Paid", order.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, order.GetProperty("refundReason").ValueKind);
        Assert.True(order.GetProperty("cancellable").GetBoolean());
        Assert.Equal(JsonValueKind.Null, order.GetProperty("notCancellableReason").ValueKind);
        Assert.Equal("en", order.GetProperty("language").GetString());
        Assert.Equal(purchase.StartsAt, order.GetProperty("startsAt").GetDateTimeOffset());
        Assert.False(string.IsNullOrEmpty(order.GetProperty("movieTitle").GetString()));
        Assert.False(string.IsNullOrEmpty(order.GetProperty("auditorium").GetString()));
        Assert.True(order.GetProperty("total").GetDecimal() > 0);
        var seat = Assert.Single(order.GetProperty("seats").EnumerateArray());
        Assert.Equal("E", seat.GetProperty("row").GetString());
        Assert.Equal(1, seat.GetProperty("number").GetInt32());
    }

    private async Task<AuthenticationHeaderValue> AdminAuthAsync() =>
        new("Bearer", (await factory.LoginAsync("admin@seatline.dev")).AccessToken);

    [Fact]
    public async Task Search_lists_newest_first_and_marks_cancellable()
    {
        var host = NewHost();
        var startedScreening = await NewScreeningAsync();
        var screening = await NewScreeningAsync();
        var first = await BuyAsync(host, startedScreening, "F1");
        var second = await BuyAsync(host, screening, OutgoingEmailStatus.Sent, first.UserId, "F2");
        var third = await BuyAsync(host, screening, OutgoingEmailStatus.Pending, first.UserId, "F3");
        await StartScreeningAsync(startedScreening.Id, startedScreening.StartsAt);
        var email = await EmailOfAsync(first.UserId);
        using var admin = host.App.CreateClient();
        admin.DefaultRequestHeaders.Authorization = await AdminAuthAsync();

        try
        {
            var body = await JsonAsync(await SearchAsync(admin, email));

            var orders = body.GetProperty("orders").EnumerateArray().ToList();
            Assert.Equal([third.OrderId, second.OrderId, first.OrderId], orders.Select(o => o.GetProperty("id").GetGuid()));
            Assert.Equal([false, true, false], orders.Select(o => o.GetProperty("cancellable").GetBoolean()));
            Assert.Equal("confirming", orders[0].GetProperty("notCancellableReason").GetString());
            Assert.Equal("screening_started", orders[2].GetProperty("notCancellableReason").GetString());
        }
        finally
        {
            await SetConfirmationAsync(third.OrderId, OutgoingEmailStatus.Sent); // leave no Pending row for sweeps
        }
    }

    [Fact]
    public async Task Search_and_cancel_show_the_film_title_in_the_request_language()
    {
        var host = NewHost();
        using var setup = await factory.CreateClientAsAsync("admin@seatline.dev");
        var response = await setup.PostAsJsonAsync(
            "/api/admin/movies",
            new MovieRequest($"Title {Guid.NewGuid():N}", "A synopsis.", 100, "12", null, "Titulo en espanol"),
            Ct);
        response.EnsureSuccessStatusCode();
        var movie = (await response.Content.ReadFromJsonAsync<MovieDto>(Ct))!;
        var screening = await CatalogApi.CreateScreeningAsync(setup, movie.Id, factory.NextSlot());
        var first = await BuyAsync(host, screening, "H1");
        var second = await BuyAsync(host, screening, OutgoingEmailStatus.Sent, first.UserId, "H2");
        var email = await EmailOfAsync(first.UserId);
        using var admin = host.App.CreateClient();
        admin.DefaultRequestHeaders.Authorization = await AdminAuthAsync();

        var english = await JsonAsync(await SearchAsync(admin, email));
        admin.DefaultRequestHeaders.AcceptLanguage.ParseAdd("es");
        var spanish = await JsonAsync(await SearchAsync(admin, email));
        var cancelled = await JsonAsync(await CancelAsync(admin, second.OrderId));

        Assert.Equal(2, english.GetProperty("orders").GetArrayLength());
        Assert.Equal(2, spanish.GetProperty("orders").GetArrayLength());
        Assert.All(english.GetProperty("orders").EnumerateArray(), o => Assert.Equal(movie.Title, o.GetProperty("movieTitle").GetString()));
        Assert.All(spanish.GetProperty("orders").EnumerateArray(), o => Assert.Equal("Titulo en espanol", o.GetProperty("movieTitle").GetString()));
        Assert.Equal("Titulo en espanol", cancelled.GetProperty("movieTitle").GetString());
    }

    [Fact]
    public async Task Search_blank_email_is_400()
    {
        using var admin = factory.CreateClient();
        admin.DefaultRequestHeaders.Authorization = await AdminAuthAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/orders", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SearchAsync(admin, "   ")).StatusCode);
    }

    [Fact]
    public async Task Search_unknown_email_is_empty()
    {
        using var admin = factory.CreateClient();
        admin.DefaultRequestHeaders.Authorization = await AdminAuthAsync();

        var response = await SearchAsync(admin, $"nobody-{Guid.NewGuid():N}@test.seatline.dev");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("customer").ValueKind);
        Assert.Empty(body.GetProperty("orders").EnumerateArray());
    }

    [Fact]
    public async Task Cancel_returns_the_updated_row()
    {
        var host = NewHost();
        var purchase = await BuyAsync(host, await NewScreeningAsync(), "G1", "G2");
        using var admin = host.App.CreateClient();
        admin.DefaultRequestHeaders.Authorization = await AdminAuthAsync();

        var response = await CancelAsync(admin, purchase.OrderId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var order = await JsonAsync(response);
        Assert.Equal(purchase.OrderId, order.GetProperty("id").GetGuid());
        Assert.Equal("Refunded", order.GetProperty("status").GetString());
        Assert.Equal("box_office_cancelled", order.GetProperty("refundReason").GetString());
        Assert.False(order.GetProperty("cancellable").GetBoolean());
        Assert.Equal("not_paid", order.GetProperty("notCancellableReason").GetString());
        Assert.Equal(2, order.GetProperty("seats").GetArrayLength());
        Assert.Equal(1, RefundsOf(host, purchase.OrderId));
    }

    [Fact]
    public async Task Cancel_refusal_is_409_with_reason()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(host, screening, "G5");
        await StartScreeningAsync(screening.Id, screening.StartsAt);
        using var admin = host.App.CreateClient();
        admin.DefaultRequestHeaders.Authorization = await AdminAuthAsync();

        var response = await CancelAsync(admin, purchase.OrderId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await JsonAsync(response);
        Assert.Equal("Order cannot be cancelled.", problem.GetProperty("title").GetString());
        Assert.Equal("screening_started", problem.GetProperty("reason").GetString());
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(purchase.OrderId)).Status);
        Assert.Equal(0, RefundsOf(host, purchase.OrderId));
    }

    [Fact]
    public async Task Cancel_unknown_is_404()
    {
        using var admin = factory.CreateClient();
        admin.DefaultRequestHeaders.Authorization = await AdminAuthAsync();

        var response = await CancelAsync(admin, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("Order not found.", (await JsonAsync(response)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Cancel_with_ticket_ids_returns_the_row_with_ticket_states()
    {
        var host = NewHost();
        var purchase = await BuyAsync(host, await NewScreeningAsync(), "H1", "H2");
        var tickets = await TicketsAsync(purchase.OrderId);
        using var admin = host.App.CreateClient();
        admin.DefaultRequestHeaders.Authorization = await AdminAuthAsync();

        var response = await CancelTicketsAsync(admin, purchase.OrderId, tickets[1].Id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var order = await JsonAsync(response);
        Assert.Equal("Paid", order.GetProperty("status").GetString());
        Assert.True(order.GetProperty("cancellable").GetBoolean());
        var shown = order.GetProperty("tickets").EnumerateArray().ToList();
        Assert.Equal(tickets.Select(t => t.Id), shown.Select(t => t.GetProperty("id").GetGuid()));
        Assert.Equal(["H", "H"], shown.Select(t => t.GetProperty("row").GetString()));
        Assert.Equal([1, 2], shown.Select(t => t.GetProperty("number").GetInt32()));
        Assert.Equal(["Valid", "Cancelled"], shown.Select(t => t.GetProperty("status").GetString()));
        Assert.Equal(tickets.Select(t => t.PaidPrice), shown.Select(t => t.GetProperty("paidPrice").GetDecimal()));
        Assert.Equal(tickets[1].PaidPrice, order.GetProperty("refundedAmount").GetDecimal());
        Assert.Equal(1, RefundsOf(host, purchase.OrderId));
    }

    [Fact]
    public async Task Search_marks_an_order_with_only_used_tickets_left_as_ticket_used()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var stuck = await BuyAsync(host, screening, "B1", "B2");
        var mixed = await BuyAsync(host, screening, OutgoingEmailStatus.Sent, stuck.UserId, "B3", "B4");
        var validator = await factory.LoginAsync("validator@seatline.dev");
        var stuckTickets = await TicketsAsync(stuck.OrderId);
        var mixedTickets = await TicketsAsync(mixed.OrderId);
        Assert.Equal("Valid", (await ScanAsync(host, screening.Id, stuckTickets[0].Id, validator.User.Id)).Result);
        Assert.Equal("Valid", (await ScanAsync(host, screening.Id, mixedTickets[0].Id, validator.User.Id)).Result);
        Assert.Null(await BoxOfficeCancelAsync(host.App, stuck.OrderId, [stuckTickets[1].Id]));
        var email = await EmailOfAsync(stuck.UserId);
        using var admin = host.App.CreateClient();
        admin.DefaultRequestHeaders.Authorization = await AdminAuthAsync();

        var body = await JsonAsync(await SearchAsync(admin, email));

        var orders = body.GetProperty("orders").EnumerateArray().ToDictionary(o => o.GetProperty("id").GetGuid());
        Assert.False(orders[stuck.OrderId].GetProperty("cancellable").GetBoolean());
        Assert.Equal("ticket_used", orders[stuck.OrderId].GetProperty("notCancellableReason").GetString());
        Assert.Equal(
            ["Used", "Cancelled"],
            orders[stuck.OrderId].GetProperty("tickets").EnumerateArray().Select(t => t.GetProperty("status").GetString()));
        Assert.Equal(stuckTickets[1].PaidPrice, orders[stuck.OrderId].GetProperty("refundedAmount").GetDecimal());
        // One used and one valid ticket: the rest can still be cancelled.
        Assert.True(orders[mixed.OrderId].GetProperty("cancellable").GetBoolean());
        Assert.Equal(0m, orders[mixed.OrderId].GetProperty("refundedAmount").GetDecimal());
    }

    [Fact]
    public async Task Cancel_already_cancelled_is_409_with_reason()
    {
        var host = NewHost();
        var purchase = await BuyAsync(host, await NewScreeningAsync(), "C1", "C2");
        var tickets = await TicketsAsync(purchase.OrderId);
        using var admin = host.App.CreateClient();
        admin.DefaultRequestHeaders.Authorization = await AdminAuthAsync();
        Assert.Equal(HttpStatusCode.OK, (await CancelTicketsAsync(admin, purchase.OrderId, tickets[0].Id)).StatusCode);

        var response = await CancelTicketsAsync(admin, purchase.OrderId, tickets[0].Id);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("already_cancelled", (await JsonAsync(response)).GetProperty("reason").GetString());
        Assert.Equal(1, RefundsOf(host, purchase.OrderId));
    }

    [Fact]
    public async Task Cancel_unknown_ticket_is_400()
    {
        var host = NewHost();
        var purchase = await BuyAsync(host, await NewScreeningAsync(), "A1", "A2");
        using var admin = host.App.CreateClient();
        admin.DefaultRequestHeaders.Authorization = await AdminAuthAsync();

        var response = await CancelTicketsAsync(admin, purchase.OrderId, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Ticket not in this order.", (await JsonAsync(response)).GetProperty("title").GetString());
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(purchase.OrderId)).Status);
        Assert.All(await TicketsAsync(purchase.OrderId), t => Assert.Equal(TicketStatus.Valid, t.Status));
        Assert.Equal(0, RefundsOf(host, purchase.OrderId));
    }
}
