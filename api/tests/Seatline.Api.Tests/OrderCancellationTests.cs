using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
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
/// The one locked "cancel a Paid order" operation: by the customer (window, refusals, door race) and by a screening
/// cancel (used tickets refunded too, seats kept, pending confirmation withdrawn), with its resumable steps.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class OrderCancellationTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private sealed record Host(WebApplicationFactory<Program> App, RecordingPaymentGateway Gateway);

    private sealed record Purchase(Guid OrderId, Guid UserId);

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

    /// <summary>
    /// A new customer holds the seats, checks out (with <paramref name="coupon"/> if given) through the main host
    /// (real clock, so the sign-in is valid) and pays through <paramref name="payHost"/>; the confirmation email row
    /// is then marked Sent, so the customer may cancel.
    /// </summary>
    private async Task<Purchase> BuyAsync(
        WebApplicationFactory<Program> payHost, Guid screeningId, string? coupon, bool markSent, params string[] labels)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = users[0].Client;

        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var body = new CheckoutRequest(
            "en", [.. labels.Select(l => new SeatTypeChoice(S(l), DefaultTicketTypes.GeneralId))], coupon);
        var checkoutResponse = await client.PostAsJsonAsync($"/api/holds/{hold.HoldId}/checkout", body, Ct);
        Assert.Equal(HttpStatusCode.OK, checkoutResponse.StatusCode);
        var orderId = (await checkoutResponse.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;

        await using (var scope = payHost.Services.CreateAsyncScope())
        {
            var status = await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct);
            Assert.Equal(OrderStatus.Paid, status);
        }

        if (markSent)
        {
            await SetConfirmationAsync(orderId, OutgoingEmailStatus.Sent);
        }

        return new Purchase(orderId, users[0].UserId);
    }

    private Task<Purchase> BuyAsync(Host host, Guid screeningId, params string[] labels) =>
        BuyAsync(host.App, screeningId, null, markSent: true, labels);

    private Task SetConfirmationAsync(Guid orderId, OutgoingEmailStatus status) =>
        factory.WithDbAsync(db => db.OutgoingEmails
            .Where(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Confirmation)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, status), Ct));

    private static async Task<string?> CustomerCancelAsync(
        WebApplicationFactory<Program> host, Purchase purchase, TimeProvider? clock = null)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var handler = clock is null
            ? scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            : ActivatorUtilities.CreateInstance<PaymentEventHandler>(scope.ServiceProvider, clock);
        return await handler.CancelByCustomerAsync(purchase.OrderId, purchase.UserId, Ct);
    }

    private static Task<string?> CustomerCancelAsync(Host host, Purchase purchase) =>
        CustomerCancelAsync(host.App, purchase);

    private static async Task<string?> CustomerCancelAsync(Host host, Purchase purchase, Guid[] ticketIds)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            .CancelByCustomerAsync(purchase.OrderId, purchase.UserId, ticketIds, Ct);
    }

    private static async Task<bool> ScreeningCancelAsync(WebApplicationFactory<Program> host, Guid orderId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            .CancelForScreeningAsync(orderId, Ct);
    }

    private Task CancelScreeningInDbAsync(Guid screeningId) =>
        factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screeningId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Cancelled), Ct));

    private Task RestoreScreeningAsync(Guid screeningId) =>
        factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screeningId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Scheduled)));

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

    private async Task<HttpStatusCode> HoldByAnotherCustomerAsync(Guid screeningId, params string[] labels)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = users[0].Client;
        var response = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        return response.StatusCode;
    }

    private async Task<Coupon> AddCouponAsync()
    {
        var coupon = new Coupon
        {
            Id = Guid.NewGuid(),
            Code = "X" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(),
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
        return coupon;
    }

    private Task<int> ActiveUsesAsync(Guid couponId) => factory.WithDbAsync(db => new CouponRules(
        db, TimeProvider.System, Options.Create(new ScreeningOptions())).ActiveUses(couponId).CountAsync(Ct));

    /// <summary>
    /// Makes every delete of this hold's reservation rows fail (the release dies after the cancel committed) until
    /// the returned handle is disposed. Scoped to the hold, so other tests sharing the database are unaffected.
    /// </summary>
    private async Task<IAsyncDisposable> FailReleaseOfHoldAsync(Guid holdId)
    {
        // Identifiers and a Guid literal from the test itself (DDL cannot take parameters).
        var name = $"test_fail_cancel_release_{holdId:N}";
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
    public async Task Customer_cancel_refunds_and_frees_the_seats()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var coupon = await AddCouponAsync();
        var purchase = await BuyAsync(host.App, screening.Id, coupon.Code, markSent: true, "C3", "C4");
        Assert.Equal(1, await ActiveUsesAsync(coupon.Id));

        Assert.Null(await CustomerCancelAsync(host, purchase));

        var order = await OrderAsync(purchase.OrderId);
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal("customer_cancelled", order.RefundReason);
        Assert.NotNull(order.ClosedAt);
        var tickets = await TicketsAsync(purchase.OrderId);
        Assert.Equal(2, tickets.Count);
        Assert.All(tickets, t => Assert.Equal(TicketStatus.Cancelled, t.Status));
        var refund = Assert.Single(host.Gateway.Refunds, r => r.PaymentId == $"pi_{purchase.OrderId:N}");
        var record = Assert.Single(await factory.RefundsOfAsync(purchase.OrderId));
        Assert.Equal(record.IdempotencyKey, refund.IdempotencyKey);
        Assert.Equal(order.Amount, refund.Amount);

        Assert.Empty(await RowsAsync(screening.Id));
        Assert.Equal(HttpStatusCode.Created, await HoldByAnotherCustomerAsync(screening.Id, "C3", "C4"));

        var emails = await EmailsAsync(purchase.OrderId);
        var cancellation = Assert.Single(emails, e => e.Kind == OutgoingEmailKind.Cancellation);
        Assert.Equal(OutgoingEmailStatus.Sent, Assert.Single(emails, e => e.Kind == OutgoingEmailKind.Confirmation).Status);
        Assert.NotNull(cancellation.Subject);
        Assert.Equal(0, await ActiveUsesAsync(coupon.Id));

        // A repeat finds the order no longer Paid: nothing more is refunded or queued.
        Assert.Equal(CancelRefusals.NotPaid, await CustomerCancelAsync(host, purchase));
        Assert.Equal(1, RefundsOf(host, purchase.OrderId));
        Assert.Single(await EmailsAsync(purchase.OrderId), e => e.Kind == OutgoingEmailKind.Cancellation);
    }

    [Fact]
    public async Task Customer_cancel_refusals()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();

        var mine = await BuyAsync(host, screening.Id, "D1");
        Assert.Equal(CancelRefusals.NotFound, await CustomerCancelAsync(host, mine with { OrderId = Guid.NewGuid() }));
        Assert.Equal(CancelRefusals.NotFound, await CustomerCancelAsync(host, mine with { UserId = Guid.NewGuid() }));
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(mine.OrderId)).Status);

        var refunded = await BuyAsync(host, screening.Id, "D2");
        await factory.WithDbAsync(db => db.Orders.Where(o => o.Id == refunded.OrderId).ExecuteUpdateAsync(
            s => s.SetProperty(o => o.Status, OrderStatus.Refunded)
                .SetProperty(o => o.RefundReason, RefundReasons.SeatsTaken), Ct));
        Assert.Equal(CancelRefusals.NotPaid, await CustomerCancelAsync(host, refunded));

        var confirming = await BuyAsync(host, screening.Id, "D3");
        await SetConfirmationAsync(confirming.OrderId, OutgoingEmailStatus.Pending);
        Assert.Equal(CancelRefusals.Confirming, await CustomerCancelAsync(host, confirming));
        await SetConfirmationAsync(confirming.OrderId, OutgoingEmailStatus.Failed);
        Assert.Equal(CancelRefusals.Confirming, await CustomerCancelAsync(host, confirming));
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(confirming.OrderId)).Status);
        Assert.All(await TicketsAsync(confirming.OrderId), t => Assert.Equal(TicketStatus.Valid, t.Status));
        await SetConfirmationAsync(confirming.OrderId, OutgoingEmailStatus.Sent); // leave no Failed row for sweeps

        var used = await BuyAsync(host, screening.Id, "D5", "D6");
        var validator = await factory.LoginAsync("validator@seatline.dev");
        var tickets = await TicketsAsync(used.OrderId);
        Assert.Equal("Valid", (await ScanAsync(host, screening.Id, tickets[0].Id, validator.User.Id)).Result);

        // A used ticket no longer blocks the cancel: the valid one is cancelled, the used one stays, the order Paid.
        Assert.Null(await CustomerCancelAsync(host, used));
        var usedOrder = await OrderAsync(used.OrderId);
        Assert.Equal(OrderStatus.Paid, usedOrder.Status);
        Assert.Null(usedOrder.RefundReason);
        var after = await TicketsAsync(used.OrderId);
        Assert.Equal(TicketStatus.Used, after[0].Status);
        Assert.Equal(TicketStatus.Cancelled, after[1].Status);
        var rows = await RowsAsync(screening.Id);
        Assert.Contains(rows, r => r.SeatId == S("D5") && r.Status == ReservationStatus.Sold);
        Assert.DoesNotContain(rows, r => r.SeatId == S("D6"));
        Assert.Single(await EmailsAsync(used.OrderId), e => e.Kind == OutgoingEmailKind.Cancellation);
        Assert.Equal(CancelRefusals.TicketUsed, await CustomerCancelAsync(host, used, [tickets[0].Id]));
        Assert.Equal(CancelRefusals.TicketUsed, await CustomerCancelAsync(host, used)); // nothing Valid is left
        Assert.Single(await factory.RefundsOfAsync(used.OrderId));
        Assert.Equal(1, RefundsOf(host, used.OrderId));

        // Last, on its own screening: a cancelled screening is the box office's refund. Restored afterwards: a Paid
        // order left on a Cancelled screening in the shared database would be refunded by the next sweep anywhere.
        var cancelledScreening = await NewScreeningAsync();
        var stranded = await BuyAsync(host, cancelledScreening.Id, "D7");
        await CancelScreeningInDbAsync(cancelledScreening.Id);
        try
        {
            Assert.Equal(CancelRefusals.ScreeningCancelled, await CustomerCancelAsync(host, stranded));
            Assert.Equal(OrderStatus.Paid, (await OrderAsync(stranded.OrderId)).Status);
        }
        finally
        {
            await RestoreScreeningAsync(cancelledScreening.Id);
        }

        Assert.DoesNotContain(host.Gateway.Refunds, r => r.PaymentId != $"pi_{used.OrderId:N}");
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(mine.OrderId)).Status);
    }

    [Fact]
    public async Task Customer_cancel_window_boundary()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var onTime = await BuyAsync(host, screening.Id, "E1");
        var late = await BuyAsync(host, screening.Id, "E2");
        var deadline = screening.StartsAt - TimeSpan.FromHours(2);

        Assert.Null(await CustomerCancelAsync(host.App, onTime, new FakeTimeProvider(deadline)));
        Assert.Equal(
            CancelRefusals.TooLate,
            await CustomerCancelAsync(host.App, late, new FakeTimeProvider(deadline.AddMinutes(1))));

        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(onTime.OrderId)).Status);
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(late.OrderId)).Status);
        Assert.All(await TicketsAsync(late.OrderId), t => Assert.Equal(TicketStatus.Valid, t.Status));
        Assert.Equal(0, RefundsOf(host, late.OrderId));
    }

    [Fact]
    public async Task Order_without_a_confirmation_row_can_be_cancelled()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(host, screening.Id, "F1");
        await factory.WithDbAsync(db => db.OutgoingEmails.Where(e => e.OrderId == purchase.OrderId)
            .ExecuteDeleteAsync(Ct));

        Assert.Null(await CustomerCancelAsync(host, purchase));

        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(purchase.OrderId)).Status);
        Assert.Equal(OutgoingEmailKind.Cancellation, Assert.Single(await EmailsAsync(purchase.OrderId)).Kind);
    }

    [Fact]
    public async Task Cancel_racing_a_door_scan()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var validator = await factory.LoginAsync("validator@seatline.dev");
        var cancelled = 0;
        var admitted = 0;

        for (var i = 1; i <= 20; i++)
        {
            var purchase = await BuyAsync(host, screening.Id, $"G{i}");
            var ticket = Assert.Single(await TicketsAsync(purchase.OrderId));

            var scan = Task.Run(() => ScanAsync(host, screening.Id, ticket.Id, validator.User.Id), Ct);
            var cancel = Task.Run(() => CustomerCancelAsync(host, purchase), Ct);
            await Task.WhenAll(scan, cancel);

            var verdict = await scan;
            var refusal = await cancel;
            var order = await OrderAsync(purchase.OrderId);
            var stored = Assert.Single(await TicketsAsync(purchase.OrderId));
            if (refusal is null)
            {
                cancelled++;
                Assert.Equal("NotValid", verdict.Result);
                Assert.Equal("cancelled", verdict.Reason);
                Assert.Equal(OrderStatus.Refunded, order.Status);
                Assert.Equal(TicketStatus.Cancelled, stored.Status);
                Assert.Equal(1, RefundsOf(host, purchase.OrderId));
            }
            else
            {
                admitted++;
                Assert.Equal(CancelRefusals.TicketUsed, refusal);
                Assert.Equal("Valid", verdict.Result);
                Assert.Equal(OrderStatus.Paid, order.Status);
                Assert.Equal(TicketStatus.Used, stored.Status);
                Assert.Equal(0, RefundsOf(host, purchase.OrderId));
            }
        }

        Assert.Equal(20, cancelled + admitted);
    }

    [Fact]
    public async Task Parallel_customer_cancels_refund_once()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(host, screening.Id, "H1", "H2");

        var results = await Task.WhenAll(
            Enumerable.Range(0, 10).Select(_ => Task.Run(() => CustomerCancelAsync(host, purchase), Ct)));

        Assert.Single(results, r => r is null);
        Assert.All(results.Where(r => r is not null), r => Assert.Equal(CancelRefusals.NotPaid, r));
        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(purchase.OrderId)).Status);
        Assert.Equal(1, RefundsOf(host, purchase.OrderId));
        Assert.Single(await EmailsAsync(purchase.OrderId), e => e.Kind == OutgoingEmailKind.Cancellation);
        Assert.Empty(await RowsAsync(screening.Id));
    }

    [Fact]
    public async Task Screening_cancel_refunds_an_order_with_a_used_ticket()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(host, screening.Id, "I1", "I2");
        var validator = await factory.LoginAsync("validator@seatline.dev");
        var tickets = await TicketsAsync(purchase.OrderId);
        Assert.Equal("Valid", (await ScanAsync(host, screening.Id, tickets[0].Id, validator.User.Id)).Result);
        await CancelScreeningInDbAsync(screening.Id);

        Assert.True(await ScreeningCancelAsync(host.App, purchase.OrderId));
        Assert.False(await ScreeningCancelAsync(host.App, purchase.OrderId)); // a repeat does nothing

        var order = await OrderAsync(purchase.OrderId);
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal(RefundReasons.ScreeningCancelled, order.RefundReason);
        Assert.Equal(1, RefundsOf(host, purchase.OrderId));
        var after = await TicketsAsync(purchase.OrderId);
        Assert.Equal(TicketStatus.Used, after[0].Status);
        Assert.Equal(TicketStatus.Cancelled, after[1].Status);
        Assert.Equal(2, (await RowsAsync(screening.Id)).Count(r => r.Status == ReservationStatus.Sold));
        Assert.Single(await EmailsAsync(purchase.OrderId), e => e.Kind == OutgoingEmailKind.Cancellation);
    }

    [Fact]
    public async Task Screening_cancel_of_a_scheduled_screening_does_nothing()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(host, screening.Id, "I5");

        Assert.False(await ScreeningCancelAsync(host.App, purchase.OrderId));

        Assert.Equal(OrderStatus.Paid, (await OrderAsync(purchase.OrderId)).Status);
        Assert.Equal(TicketStatus.Valid, Assert.Single(await TicketsAsync(purchase.OrderId)).Status);
        Assert.Equal(0, RefundsOf(host, purchase.OrderId));
    }

    [Fact]
    public async Task Screening_cancel_withdraws_a_pending_confirmation()
    {
        // A host that sends email, on a fake clock at its own instant in the past (see EmailSenderTests.NextEpoch),
        // so its sender only ever finds the rows this test queued.
        var clock = new FakeTimeProvider(EmailSenderTests.NextEpoch(new DateTimeOffset(2020, 1, 1, 12, 0, 0, TimeSpan.Zero)));
        var smtp = new EmailSenderTests.RecordingSmtpSender();
        var gateway = new RecordingPaymentGateway();
        var sendingHost = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Email:Enabled", "true");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
                services.RemoveAll<IPaymentGateway>();
                services.AddSingleton<IPaymentGateway>(gateway);
                services.RemoveAll<ISmtpSender>();
                services.AddSingleton<ISmtpSender>(smtp);
            });
        });
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(sendingHost, screening.Id, null, markSent: false, "J3", "J4");
        var confirmation = Assert.Single(await EmailsAsync(purchase.OrderId));
        Assert.Equal(OutgoingEmailStatus.Pending, confirmation.Status);
        await CancelScreeningInDbAsync(screening.Id);

        Assert.True(await ScreeningCancelAsync(sendingHost, purchase.OrderId));

        var emails = await EmailsAsync(purchase.OrderId);
        Assert.Equal(
            OutgoingEmailStatus.Withdrawn,
            Assert.Single(emails, e => e.Kind == OutgoingEmailKind.Confirmation).Status);
        Assert.Equal(
            OutgoingEmailStatus.Pending,
            Assert.Single(emails, e => e.Kind == OutgoingEmailKind.Cancellation).Status);

        var worker = sendingHost.Services.GetServices<IHostedService>().OfType<EmailOutboxSender>().Single();
        await worker.SendDueAsync(Ct);

        // Only the cancellation goes out: the withdrawn confirmation (QR codes of cancelled tickets) never does.
        var sent = Assert.Single(smtp.Sent);
        Assert.DoesNotContain(sent.Attachments, a => a.ContentType.IsMimeType("application", "pdf"));
        emails = await EmailsAsync(purchase.OrderId);
        var withdrawn = Assert.Single(emails, e => e.Kind == OutgoingEmailKind.Confirmation);
        Assert.Equal(OutgoingEmailStatus.Withdrawn, withdrawn.Status);
        Assert.Equal(0, withdrawn.Attempts);
        Assert.Equal(
            OutgoingEmailStatus.Sent,
            Assert.Single(emails, e => e.Kind == OutgoingEmailKind.Cancellation).Status);
        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(purchase.OrderId)).Status);
    }

    [Fact]
    public async Task Refund_failure_is_resumed()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(host, screening.Id, "A1");
        host.Gateway.FailNextRefund = true;

        Assert.Null(await CustomerCancelAsync(host, purchase));

        var refunding = await OrderAsync(purchase.OrderId);
        Assert.Equal(OrderStatus.Refunding, refunding.Status);
        Assert.Equal(RefundReasons.CustomerCancelled, refunding.RefundReason);
        Assert.Empty(await RowsAsync(screening.Id)); // the seats did not wait for the money

        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<OrderLifecycle>().ResumeRefundsAsync(Ct);
        }

        Assert.Equal(OrderStatus.Refunded, (await OrderAsync(purchase.OrderId)).Status);
        Assert.Equal(2, RefundsOf(host, purchase.OrderId)); // the failed call and its retry, both with the same key
    }

    [Fact]
    public async Task Release_failure_is_resumed_by_the_sweeper()
    {
        var host = NewHost();
        var screening = await NewScreeningAsync();
        var purchase = await BuyAsync(host, screening.Id, "A5", "A6");
        var holdId = (await OrderAsync(purchase.OrderId)).HoldId;

        await using (await FailReleaseOfHoldAsync(holdId))
        {
            Assert.Null(await CustomerCancelAsync(host, purchase));

            // The cancel committed and the money went back; only the seats are still sold.
            Assert.Equal(OrderStatus.Refunded, (await OrderAsync(purchase.OrderId)).Status);
            Assert.All(await TicketsAsync(purchase.OrderId), t => Assert.Equal(TicketStatus.Cancelled, t.Status));
            Assert.Equal(2, (await RowsAsync(screening.Id)).Count(r => r.Status == ReservationStatus.Sold));
        }

        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<OrderLifecycle>().ReleaseCancelledSeatsAsync(Ct);
        }

        Assert.Empty(await RowsAsync(screening.Id));
        Assert.Equal(HttpStatusCode.Created, await HoldByAnotherCustomerAsync(screening.Id, "A5", "A6"));
        Assert.Equal(1, RefundsOf(host, purchase.OrderId));
    }
}
