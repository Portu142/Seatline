using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Seatline.Api.Catalog;
using Seatline.Api.Controllers;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

/// <summary>
/// The box office cancels a screening that has sales: refused once it has started; otherwise the screening is
/// Cancelled at once and every Paid order is refunded off the request, with the sweeper as backstop.
/// </summary>
/// <remarks>
/// Every test leaves its orders refunded (or on a Scheduled screening): a Paid order left on a Cancelled screening in
/// the shared database would be refunded by whichever test sweeps next.
/// </remarks>
[Collection(ApiCollection.Name)]
public sealed class ScreeningCancelRefundTests(SeatlineApiFactory factory)
{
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

    private async Task<ScreeningDto> NewScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
    }

    /// <summary>An admin client of <paramref name="host"/> (real clock, so the sign-in is valid).</summary>
    private async Task<HttpClient> AdminOfAsync(WebApplicationFactory<Program> host)
    {
        var auth = await factory.LoginAsync("admin@seatline.dev");
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return client;
    }

    /// <summary>A new customer holds, checks out and pays (through <paramref name="host"/>); the confirmation is then set.</summary>
    private async Task<Guid> BuyAsync(Host host, Guid screeningId, OutgoingEmailStatus confirmation, params string[] labels)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = users[0].Client;

        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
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
        return orderId;
    }

    private Task<List<Order>> OrdersAsync(Guid screeningId) =>
        factory.WithDbAsync(db => db.Orders.AsNoTracking().Where(o => o.ScreeningId == screeningId).ToListAsync(Ct));

    private Task<ScreeningStatus> StatusAsync(Guid screeningId) =>
        factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screeningId).Select(s => s.Status).SingleAsync(Ct));

    private static int RefundsOf(Host host, Guid orderId) =>
        host.Gateway.Refunds.Count(r => r.PaymentId == $"pi_{orderId:N}");

    /// <summary>Polls the orders of the screening (up to 10 s) until <paramref name="done"/> holds; returns them.</summary>
    private async Task<List<Order>> UntilAsync(Guid screeningId, Func<List<Order>, bool> done)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var orders = await OrdersAsync(screeningId);
            if (done(orders) || watch.Elapsed > TimeSpan.FromSeconds(10))
            {
                return orders;
            }

            await Task.Delay(50, Ct);
        }
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;

    /// <summary>Calls the cancel action directly with <paramref name="clock"/> (a fake-clock host would break the sign-in).</summary>
    private async Task<IActionResult> CancelAtAsync(
        WebApplicationFactory<Program> host, Guid screeningId, TimeProvider clock)
    {
        var adminId = await factory.WithDbAsync(db =>
            db.Users.Where(u => u.Email == "admin@seatline.dev").Select(u => u.Id).SingleAsync(Ct));
        await using var scope = host.Services.CreateAsyncScope();
        var controller = ActivatorUtilities.CreateInstance<AdminScreeningsController>(scope.ServiceProvider, clock);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                RequestServices = scope.ServiceProvider,
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(JwtRegisteredClaimNames.Sub, adminId.ToString())], "test")),
            },
        };
        var result = await controller.Cancel(screeningId, Ct);
        return result.Result ?? new OkObjectResult(result.Value);
    }

    [Fact]
    public async Task Cancelling_a_screening_with_sales_refunds_every_order()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var first = await BuyAsync(host, screening.Id, OutgoingEmailStatus.Sent, "A1", "A2");
        var second = await BuyAsync(host, screening.Id, OutgoingEmailStatus.Sent, "A3");
        var pending = await BuyAsync(host, screening.Id, OutgoingEmailStatus.Pending, "A4");
        var ids = new[] { first, second, pending };
        using var admin = await AdminOfAsync(host.App);

        var response = await admin.PostAsync($"/api/admin/screenings/{screening.Id}/cancel", null, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Cancelled", (await response.Content.ReadFromJsonAsync<ScreeningDto>(Ct))!.Status);

        // Nothing here sweeps: the refunds are the request's own background run.
        var orders = await UntilAsync(screening.Id, os => os.All(o => o.Status == OrderStatus.Refunded));
        Assert.Equal(3, orders.Count);
        Assert.All(orders, o =>
        {
            Assert.Equal(OrderStatus.Refunded, o.Status);
            Assert.Equal(RefundReasons.ScreeningCancelled, o.RefundReason);
        });
        Assert.All(ids, id => Assert.Equal(1, RefundsOf(host, id)));

        var emails = await factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking()
            .Where(e => ids.Contains(e.OrderId)).ToListAsync(Ct));
        Assert.Equal(3, emails.Count(e => e.Kind == OutgoingEmailKind.Cancellation));
        Assert.Equal(
            OutgoingEmailStatus.Withdrawn,
            Assert.Single(emails, e => e.OrderId == pending && e.Kind == OutgoingEmailKind.Confirmation).Status);
        Assert.Equal(
            2, emails.Count(e => e.Kind == OutgoingEmailKind.Confirmation && e.Status == OutgoingEmailStatus.Sent));

        // The seats stay sold: nothing can be bought for a cancelled screening.
        var rows = await factory.WithDbAsync(db => db.SeatReservations.AsNoTracking()
            .Where(r => r.ScreeningId == screening.Id).ToListAsync(Ct));
        Assert.Equal(4, rows.Count);
        Assert.All(rows, r => Assert.Equal(ReservationStatus.Sold, r.Status));
        Assert.Equal(ScreeningStatus.Cancelled, await StatusAsync(screening.Id));

        // A repeat is a plain 200 and refunds nothing more.
        var again = await admin.PostAsync($"/api/admin/screenings/{screening.Id}/cancel", null, Ct);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.All(ids, id => Assert.Equal(1, RefundsOf(host, id)));
    }

    [Fact]
    public async Task A_started_screening_cannot_be_cancelled()
    {
        var host = NewHost();

        // Through HTTP (real clock): a screening moved to a unique slot in the past answers the problem with its reason.
        var past = await NewScreeningAsync();
        var started = factory.NextSlot().AddYears(-20);
        await factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == past.Id).ExecuteUpdateAsync(
            s => s.SetProperty(x => x.StartsAt, started).SetProperty(x => x.EndsAt, started.AddHours(2)), Ct));
        using var admin = await AdminOfAsync(host.App);
        var response = await admin.PostAsync($"/api/admin/screenings/{past.Id}/cancel", null, Ct);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await JsonAsync(response);
        Assert.Equal("screening_started", problem.GetProperty("reason").GetString());
        Assert.Equal("Screening has started.", problem.GetProperty("title").GetString());
        Assert.Equal(ScreeningStatus.Scheduled, await StatusAsync(past.Id));

        // The boundary, on a fake clock: one minute after the start is refused, one minute before is allowed.
        var late = await NewScreeningAsync();
        var refused = Assert.IsType<ObjectResult>(
            await CancelAtAsync(host.App, late.Id, new FakeTimeProvider(late.StartsAt.AddMinutes(1))));
        Assert.Equal(StatusCodes.Status409Conflict, refused.StatusCode);
        var details = Assert.IsAssignableFrom<ProblemDetails>(refused.Value);
        Assert.Equal("screening_started", details.Extensions["reason"]?.ToString());
        Assert.Equal(ScreeningStatus.Scheduled, await StatusAsync(late.Id));

        var onTime = await NewScreeningAsync();
        var allowed = Assert.IsType<OkObjectResult>(
            await CancelAtAsync(host.App, onTime.Id, new FakeTimeProvider(onTime.StartsAt.AddMinutes(-1))));
        Assert.Equal("Cancelled", Assert.IsType<CancelledScreeningDto>(allowed.Value).Status);
        Assert.Equal(ScreeningStatus.Cancelled, await StatusAsync(onTime.Id));
    }

    [Fact]
    public async Task The_sweeper_finishes_a_missed_screening()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var orderId = await BuyAsync(host, screening.Id, OutgoingEmailStatus.Sent, "B1", "B2");
        // As if the process died right after the cancel committed: Cancelled, the order still Paid.
        await factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screening.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Cancelled), Ct));

        await host.App.Services.GetServices<IHostedService>().OfType<ExpiredHoldsSweeper>().Single().RunOnceAsync(Ct);

        var order = Assert.Single(await OrdersAsync(screening.Id));
        Assert.Equal(orderId, order.Id);
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal(RefundReasons.ScreeningCancelled, order.RefundReason);
        Assert.Equal(1, RefundsOf(host, orderId));
    }

    [Fact]
    public async Task The_sweeper_refunds_a_failed_email_order_of_a_cancelled_screening_as_screening_cancelled()
    {
        // Ruling T5a: the cancelled-screening step runs before "no email, no charge", so such an order keeps its seats
        // sold and is labelled screening_cancelled, never email_undeliverable with its seats released.
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var orderId = await BuyAsync(host, screening.Id, OutgoingEmailStatus.Failed, "B5", "B6");
        await factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screening.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Cancelled), Ct));

        await host.App.Services.GetServices<IHostedService>().OfType<ExpiredHoldsSweeper>().Single().RunOnceAsync(Ct);

        var order = Assert.Single(await OrdersAsync(screening.Id));
        Assert.Equal(orderId, order.Id);
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal(RefundReasons.ScreeningCancelled, order.RefundReason);
        Assert.Equal(1, RefundsOf(host, orderId));
        var rows = await factory.WithDbAsync(db => db.SeatReservations.AsNoTracking()
            .Where(r => r.ScreeningId == screening.Id).ToListAsync(Ct));
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(ReservationStatus.Sold, r.Status));
        var confirmation = await factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking()
            .SingleAsync(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Confirmation, Ct));
        Assert.Equal(OutgoingEmailStatus.Withdrawn, confirmation.Status);
    }

    [Fact]
    public async Task Gateway_outage_leaves_orders_refunding_for_the_sweeper()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var ids = new[]
        {
            await BuyAsync(host, screening.Id, OutgoingEmailStatus.Sent, "C1"),
            await BuyAsync(host, screening.Id, OutgoingEmailStatus.Sent, "C2"),
            await BuyAsync(host, screening.Id, OutgoingEmailStatus.Sent, "C3"),
        };
        using var admin = await AdminOfAsync(host.App);
        host.Gateway.FailNextRefund = true;

        var response = await admin.PostAsync($"/api/admin/screenings/{screening.Id}/cancel", null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // The failed refund does not stop the others; that order is left Refunding.
        var orders = await UntilAsync(screening.Id, os =>
            os.Count(o => o.Status == OrderStatus.Refunded) == 2 && os.Count(o => o.Status == OrderStatus.Refunding) == 1);
        Assert.Equal(2, orders.Count(o => o.Status == OrderStatus.Refunded));
        var refunding = Assert.Single(orders, o => o.Status == OrderStatus.Refunding);
        Assert.Equal(RefundReasons.ScreeningCancelled, refunding.RefundReason);

        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<OrderLifecycle>().ResumeRefundsAsync(Ct);
        }

        Assert.All(await OrdersAsync(screening.Id), o => Assert.Equal(OrderStatus.Refunded, o.Status));
        Assert.Equal(2, RefundsOf(host, refunding.Id)); // the failed call and its retry, with the same key
        Assert.All(ids.Where(id => id != refunding.Id), id => Assert.Equal(1, RefundsOf(host, id)));
    }

    [Fact]
    public async Task Admin_list_shows_paid_orders()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        await BuyAsync(host, screening.Id, OutgoingEmailStatus.Sent, "D1", "D2");
        await BuyAsync(host, screening.Id, OutgoingEmailStatus.Sent, "D3");
        using var admin = await AdminOfAsync(host.App);
        var madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");
        var day = TimeZoneInfo.ConvertTime(screening.StartsAt, madrid).ToString("yyyy-MM-dd");

        var listed = await JsonAsync(await admin.GetAsync($"/api/admin/screenings?date={day}", Ct));

        var row = listed.EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == screening.Id);
        Assert.Equal(2, row.GetProperty("paidOrders").GetInt32());
        Assert.Equal(3, row.GetProperty("soldSeats").GetInt32());
    }
}
