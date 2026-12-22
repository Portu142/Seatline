using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Seatline.Api.Activity;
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
/// What a move of a screening with buyers writes: one time-change notice per buyer with an address, in the move's
/// transaction; how a second move replaces an unsent notice; the pending confirmation re-rendered; and the
/// whole-order cancels that withdraw a pending notice. Runs on a host with sending on (rows are Pending); the sender
/// never runs (the poll is an hour), so rows stay as written. Screenings sit in slots of their own (<c>NextSlot</c>).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ScreeningRescheduleTests(SeatlineApiFactory factory)
{
    private const string AdminEmail = "admin@seatline.dev";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private sealed record Host(WebApplicationFactory<Program> App) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => App.DisposeAsync();
    }

    private sealed record Purchase(Guid OrderId, Guid UserId);

    private sealed record Setup(ScreeningDto Screening, MovieDto Movie, DateTimeOffset Slot);

    private Host NewHost(bool sending = true) => new(factory.WithWebHostBuilder(builder =>
    {
        builder.UseSetting("Email:Enabled", sending ? "true" : "false");
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(new RecordingPaymentGateway());
            services.RemoveAll<ISmtpSender>();
            services.AddSingleton<ISmtpSender>(new EmailSenderTests.RecordingSmtpSender());
        });
    }));

    private async Task<HttpClient> AdminAsync(Host host)
    {
        using var signedIn = await factory.CreateClientAsAsync(AdminEmail);
        var client = host.App.CreateClient();
        client.DefaultRequestHeaders.Authorization = signedIn.DefaultRequestHeaders.Authorization;
        return client;
    }

    /// <summary>A one-hour film and a screening of it <paramref name="offset"/> into a fresh slot.</summary>
    private async Task<Setup> NewScreeningAsync(TimeSpan offset = default)
    {
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var movie = await CatalogApi.CreateMovieAsync(admin, 60);
        var slot = factory.NextSlot();
        return new Setup(await CatalogApi.CreateScreeningAsync(admin, movie.Id, slot + offset), movie, slot);
    }

    private async Task<HttpResponseMessage> PutAsync(
        Host host, Setup s, DateTimeOffset? startsAt = null, decimal? price = null)
    {
        using var admin = await AdminAsync(host);
        var current = await RowAsync(s.Screening.Id);
        return await admin.PutAsJsonAsync(
            $"/api/admin/screenings/{s.Screening.Id}",
            new UpdateScreeningRequest(current.MovieId, startsAt ?? current.StartsAt, price ?? current.Price), Ct);
    }

    private async Task MoveAsync(Host host, Setup s, DateTimeOffset startsAt)
    {
        var response = await PutAsync(host, s, startsAt);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private Task<Screening> RowAsync(Guid screeningId) =>
        factory.WithDbAsync(db => db.Screenings.AsNoTracking().SingleAsync(s => s.Id == screeningId, Ct));

    /// <summary>A new customer buys the seats on <paramref name="host"/>; the confirmation stays as written (Pending).</summary>
    private async Task<Purchase> BuyOnlineAsync(Host host, Guid screeningId, string language, params string[] labels)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = users[0].Client;
        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var body = new CheckoutRequest(
            language, [.. labels.Select(l => new SeatTypeChoice(S(l), DefaultTicketTypes.GeneralId))], null);
        var checkoutResponse = await client.PostAsJsonAsync($"/api/holds/{hold.HoldId}/checkout", body, Ct);
        Assert.Equal(HttpStatusCode.OK, checkoutResponse.StatusCode);
        var orderId = (await checkoutResponse.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;

        await using var scope = host.App.Services.CreateAsyncScope();
        var status = await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct);
        Assert.Equal(OrderStatus.Paid, status);
        return new Purchase(orderId, users[0].UserId);
    }

    private async Task<Guid> SellAtCounterAsync(Host host, Guid screeningId, string label, string? email)
    {
        using var admin = await AdminAsync(host);
        var holdResponse = await admin.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([S(label)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var sale = new CounterSaleRequest(
            hold.HoldId, [new SeatTypeChoice(S(label), DefaultTicketTypes.GeneralId)], null, PaymentMethods.Cash, email, null);
        var response = await admin.PostAsJsonAsync("/api/admin/counter-sales", sale, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CounterSaleDto>(Ct))!.OrderId;
    }

    private Task SetConfirmationAsync(Guid orderId, OutgoingEmailStatus status) =>
        factory.WithDbAsync(db => db.OutgoingEmails
            .Where(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Confirmation)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, status), Ct));

    private Task<List<OutgoingEmail>> NoticesAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking()
            .Where(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Rescheduled)
            .OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).ToListAsync(Ct));

    private Task<OutgoingEmail> ConfirmationAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking()
            .SingleAsync(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Confirmation, Ct));

    private Task<string> EmailOfAsync(Guid userId) =>
        factory.WithDbAsync(db => db.Users.Where(u => u.Id == userId).Select(u => u.Email!).SingleAsync(Ct));

    private Task<ActivityEntry> EntryAsync(Guid screeningId) =>
        factory.WithDbAsync(db => db.ActivityEntries.AsNoTracking()
            .SingleAsync(e => e.SubjectId == screeningId && e.Action == ActivityActions.ScreeningUpdated, Ct));

    private static int NotifiedOf(ActivityEntry entry) =>
        JsonDocument.Parse(entry.Data).RootElement.GetProperty("notified").GetInt32();

    // -- who is told --------------------------------------------------------------------------------------

    [Fact]
    public async Task A_move_writes_one_pending_notice_per_buyer_with_an_address()
    {
        await using var host = NewHost();
        var s = await NewScreeningAsync(Hour);
        var english = await BuyOnlineAsync(host, s.Screening.Id, "en", "A1");
        var spanish = await BuyOnlineAsync(host, s.Screening.Id, "es", "A2", "A3");
        var withEmail = await SellAtCounterAsync(host, s.Screening.Id, "B1", "desk-buyer@test.seatline.dev");
        var withoutEmail = await SellAtCounterAsync(host, s.Screening.Id, "B2", null);

        await MoveAsync(host, s, s.Slot + 2 * Hour);

        var en = Assert.Single(await NoticesAsync(english.OrderId));
        Assert.Equal(OutgoingEmailStatus.Pending, en.Status);
        Assert.Equal(await EmailOfAsync(english.UserId), en.To);
        Assert.Equal("en", en.Language);
        Assert.Equal(s.Screening.StartsAt, en.PreviousStartsAt);
        Assert.Equal($"Your screening of {s.Movie.Title} has a new time", en.Subject);
        Assert.False(string.IsNullOrEmpty(en.HtmlBody));
        var es = Assert.Single(await NoticesAsync(spanish.OrderId));
        Assert.Equal("es", es.Language);
        Assert.Equal($"Tu sesión de {s.Movie.Title} cambia de hora", es.Subject);
        Assert.Equal(2, CountOf(es.HtmlBody!, "{{qr:"));
        var counter = Assert.Single(await NoticesAsync(withEmail));
        Assert.Equal("desk-buyer@test.seatline.dev", counter.To);
        Assert.Equal(s.Screening.StartsAt, counter.PreviousStartsAt);
        Assert.Empty(await NoticesAsync(withoutEmail));
        Assert.Equal(3, NotifiedOf(await EntryAsync(s.Screening.Id)));
    }

    [Fact]
    public async Task A_refunded_order_and_an_order_with_every_ticket_cancelled_get_no_notice()
    {
        await using var host = NewHost();
        var s = await NewScreeningAsync(Hour);
        var refunded = await BuyOnlineAsync(host, s.Screening.Id, "en", "A1");
        var emptied = await BuyOnlineAsync(host, s.Screening.Id, "en", "A2");
        var live = await BuyOnlineAsync(host, s.Screening.Id, "en", "A3");
        await SetConfirmationAsync(refunded.OrderId, OutgoingEmailStatus.Sent);
        using (var admin = await AdminAsync(host))
        {
            var cancel = await admin.PostAsync($"/api/admin/orders/{refunded.OrderId}/cancel", null, Ct);
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        }

        // As a cancel leaves it: the tickets Cancelled and their seat released.
        await factory.WithDbAsync(async db =>
        {
            await db.Tickets.Where(t => t.OrderId == emptied.OrderId)
                .ExecuteUpdateAsync(t => t.SetProperty(x => x.Status, TicketStatus.Cancelled), Ct);
            await db.SeatReservations.Where(r => r.ScreeningId == s.Screening.Id && r.SeatId == S("A2")).ExecuteDeleteAsync(Ct);
        });

        await MoveAsync(host, s, s.Slot + 2 * Hour);

        Assert.Empty(await NoticesAsync(refunded.OrderId));
        Assert.Empty(await NoticesAsync(emptied.OrderId));
        Assert.Single(await NoticesAsync(live.OrderId));
        Assert.Equal(1, NotifiedOf(await EntryAsync(s.Screening.Id)));
    }

    [Fact]
    public async Task A_partially_cancelled_order_is_told_about_its_live_tickets_only()
    {
        await using var host = NewHost();
        var s = await NewScreeningAsync(Hour);
        var purchase = await BuyOnlineAsync(host, s.Screening.Id, "en", "A1", "A2");
        await SetConfirmationAsync(purchase.OrderId, OutgoingEmailStatus.Sent);
        var first = await factory.WithDbAsync(db => db.Tickets
            .Where(t => t.OrderId == purchase.OrderId && t.SeatId == S("A1")).Select(t => t.Id).SingleAsync(Ct));
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            Assert.Null(await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .CancelByCustomerAsync(purchase.OrderId, purchase.UserId, [first], Ct));
        }

        await MoveAsync(host, s, s.Slot + 2 * Hour);

        var notice = Assert.Single(await NoticesAsync(purchase.OrderId));
        Assert.Contains("Row A · Seat 2", notice.TextBody);
        Assert.DoesNotContain("Row A · Seat 1", notice.TextBody);
        Assert.Equal(1, CountOf(notice.HtmlBody!, "{{qr:"));
    }

    [Fact]
    public async Task A_price_only_edit_writes_no_notice()
    {
        await using var host = NewHost();
        var s = await NewScreeningAsync(Hour);
        var purchase = await BuyOnlineAsync(host, s.Screening.Id, "en", "A1");

        var response = await PutAsync(host, s, price: 9.25m);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(await NoticesAsync(purchase.OrderId));
        Assert.Equal(0, NotifiedOf(await EntryAsync(s.Screening.Id)));
    }

    [Fact]
    public async Task A_refused_move_writes_no_notice()
    {
        await using var host = NewHost();
        var s = await NewScreeningAsync(Hour);
        using (var admin = await factory.CreateClientAsAsync(AdminEmail))
        {
            await CatalogApi.CreateScreeningAsync(admin, s.Movie.Id, s.Slot + 3 * Hour);
        }

        var purchase = await BuyOnlineAsync(host, s.Screening.Id, "en", "A1");

        var response = await PutAsync(host, s, s.Slot + 3 * Hour);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty(await NoticesAsync(purchase.OrderId));
        Assert.Equal(s.Screening.StartsAt, (await RowAsync(s.Screening.Id)).StartsAt);
    }

    // -- a second move ------------------------------------------------------------------------------------

    [Fact]
    public async Task A_second_move_before_the_first_is_sent_replaces_it_and_keeps_the_original_previous_time()
    {
        await using var host = NewHost();
        var s = await NewScreeningAsync(Hour);
        var purchase = await BuyOnlineAsync(host, s.Screening.Id, "en", "A1");

        await MoveAsync(host, s, s.Slot + 2 * Hour);
        await MoveAsync(host, s, s.Slot + 3 * Hour);

        var notices = await NoticesAsync(purchase.OrderId);
        Assert.Equal(2, notices.Count);
        Assert.Equal(OutgoingEmailStatus.Withdrawn, notices[0].Status);
        Assert.Equal(OutgoingEmailStatus.Pending, notices[1].Status);
        Assert.Equal(s.Screening.StartsAt, notices[0].PreviousStartsAt);
        Assert.Equal(s.Screening.StartsAt, notices[1].PreviousStartsAt);
        Assert.Contains($"{Local(s.Slot + 3 * Hour):HH:mm}", notices[1].TextBody);
    }

    [Fact]
    public async Task A_second_move_after_the_first_was_sent_writes_a_new_notice_from_the_first_new_time()
    {
        await using var host = NewHost();
        var s = await NewScreeningAsync(Hour);
        var purchase = await BuyOnlineAsync(host, s.Screening.Id, "en", "A1");
        await MoveAsync(host, s, s.Slot + 2 * Hour);
        await factory.WithDbAsync(db => db.OutgoingEmails
            .Where(e => e.OrderId == purchase.OrderId && e.Kind == OutgoingEmailKind.Rescheduled)
            .ExecuteUpdateAsync(e => e.SetProperty(x => x.Status, OutgoingEmailStatus.Sent), Ct));

        await MoveAsync(host, s, s.Slot + 3 * Hour);

        var notices = await NoticesAsync(purchase.OrderId);
        Assert.Equal(2, notices.Count);
        Assert.Equal(OutgoingEmailStatus.Sent, notices[0].Status);
        Assert.Equal(OutgoingEmailStatus.Pending, notices[1].Status);
        Assert.Equal(s.Slot + 2 * Hour, notices[1].PreviousStartsAt);
    }

    [Fact]
    public async Task A_second_move_withdraws_a_failed_notice_and_starts_from_the_time_the_customer_still_knows()
    {
        await using var host = NewHost();
        var s = await NewScreeningAsync(Hour);
        var purchase = await BuyOnlineAsync(host, s.Screening.Id, "en", "A1");
        await MoveAsync(host, s, s.Slot + 2 * Hour);
        await factory.WithDbAsync(db => db.OutgoingEmails
            .Where(e => e.OrderId == purchase.OrderId && e.Kind == OutgoingEmailKind.Rescheduled)
            .ExecuteUpdateAsync(e => e.SetProperty(x => x.Status, OutgoingEmailStatus.Failed), Ct));

        await MoveAsync(host, s, s.Slot + 3 * Hour);

        var notices = await NoticesAsync(purchase.OrderId);
        Assert.Equal(2, notices.Count);
        Assert.Equal(OutgoingEmailStatus.Withdrawn, notices[0].Status);
        Assert.Equal(OutgoingEmailStatus.Pending, notices[1].Status);
        Assert.Equal(s.Screening.StartsAt, notices[1].PreviousStartsAt);
    }

    [Fact]
    public async Task Moving_back_to_the_time_the_customer_knows_leaves_no_notice()
    {
        await using var host = NewHost();
        var s = await NewScreeningAsync(Hour);
        var purchase = await BuyOnlineAsync(host, s.Screening.Id, "en", "A1");

        await MoveAsync(host, s, s.Slot + 2 * Hour);
        await MoveAsync(host, s, s.Slot + Hour);

        var notices = await NoticesAsync(purchase.OrderId);
        Assert.Single(notices);
        Assert.Equal(OutgoingEmailStatus.Withdrawn, notices[0].Status);
        var entries = await factory.WithDbAsync(db => db.ActivityEntries.AsNoTracking()
            .Where(e => e.SubjectId == s.Screening.Id && e.Action == ActivityActions.ScreeningUpdated)
            .OrderBy(e => e.At).ToListAsync(Ct));
        Assert.Equal([1, 0], entries.Select(NotifiedOf));
    }

    [Fact]
    public async Task The_update_answers_with_the_number_of_notices_written()
    {
        await using var host = NewHost();
        var s = await NewScreeningAsync(Hour);
        await BuyOnlineAsync(host, s.Screening.Id, "en", "A1");
        await BuyOnlineAsync(host, s.Screening.Id, "en", "A2");

        var response = await PutAsync(host, s, s.Slot + 2 * Hour);

        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(2, body.RootElement.GetProperty("notified").GetInt32());
    }

    // -- the confirmation ---------------------------------------------------------------------------------

    [Fact]
    public async Task A_pending_confirmation_is_rendered_again_with_the_new_time_and_the_notice_is_still_written()
    {
        await using var host = NewHost();
        var s = await NewScreeningAsync(Hour);
        var purchase = await BuyOnlineAsync(host, s.Screening.Id, "en", "A1");
        var before = await ConfirmationAsync(purchase.OrderId);
        Assert.Equal(OutgoingEmailStatus.Pending, before.Status);
        Assert.Contains($"{Local(s.Slot + Hour):HH:mm}", before.TextBody);

        await MoveAsync(host, s, s.Slot + 2 * Hour);

        var after = await ConfirmationAsync(purchase.OrderId);
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(OutgoingEmailStatus.Pending, after.Status);
        Assert.Contains($"{Local(s.Slot + 2 * Hour):HH:mm}", after.TextBody);
        Assert.DoesNotContain($"{Local(s.Slot + Hour):HH:mm}", after.TextBody);
        Assert.Contains($"{Local(s.Slot + 2 * Hour):HH:mm}", after.HtmlBody);
        Assert.Single(await NoticesAsync(purchase.OrderId));
    }

    [Fact]
    public async Task A_failed_confirmation_is_left_alone()
    {
        await using var host = NewHost();
        var s = await NewScreeningAsync(Hour);
        var purchase = await BuyOnlineAsync(host, s.Screening.Id, "en", "A1");
        await SetConfirmationAsync(purchase.OrderId, OutgoingEmailStatus.Failed);
        var before = await ConfirmationAsync(purchase.OrderId);

        await MoveAsync(host, s, s.Slot + 2 * Hour);

        var after = await ConfirmationAsync(purchase.OrderId);
        Assert.Equal(OutgoingEmailStatus.Failed, after.Status);
        Assert.Equal(before.TextBody, after.TextBody);
        Assert.Equal(before.HtmlBody, after.HtmlBody);
        Assert.Single(await NoticesAsync(purchase.OrderId));
    }

    // -- cancels withdraw ---------------------------------------------------------------------------------

    [Fact]
    public async Task A_whole_order_cancel_withdraws_the_pending_notice_and_a_partial_one_does_not()
    {
        await using var host = NewHost();
        var s = await NewScreeningAsync(Hour);
        var whole = await BuyOnlineAsync(host, s.Screening.Id, "en", "A1");
        var partial = await BuyOnlineAsync(host, s.Screening.Id, "en", "A2", "A3");
        await SetConfirmationAsync(whole.OrderId, OutgoingEmailStatus.Sent);
        await SetConfirmationAsync(partial.OrderId, OutgoingEmailStatus.Sent);
        await MoveAsync(host, s, s.Slot + 2 * Hour);
        var one = await factory.WithDbAsync(db => db.Tickets
            .Where(t => t.OrderId == partial.OrderId && t.SeatId == S("A2")).Select(t => t.Id).SingleAsync(Ct));

        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var handler = scope.ServiceProvider.GetRequiredService<PaymentEventHandler>();
            Assert.Null(await handler.CancelByCustomerAsync(partial.OrderId, partial.UserId, [one], Ct));
            Assert.Null(await handler.CancelByCustomerAsync(whole.OrderId, whole.UserId, Ct));
        }

        Assert.Equal(OutgoingEmailStatus.Withdrawn, Assert.Single(await NoticesAsync(whole.OrderId)).Status);
        Assert.Equal(OutgoingEmailStatus.Pending, Assert.Single(await NoticesAsync(partial.OrderId)).Status);

        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            Assert.Null(await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .CancelByCustomerAsync(partial.OrderId, partial.UserId, Ct));
        }

        Assert.Equal(OutgoingEmailStatus.Withdrawn, Assert.Single(await NoticesAsync(partial.OrderId)).Status);
    }

    [Fact]
    public async Task Cancelling_the_screening_withdraws_every_pending_notice()
    {
        await using var host = NewHost();
        var s = await NewScreeningAsync(Hour);
        var first = await BuyOnlineAsync(host, s.Screening.Id, "en", "A1");
        var second = await SellAtCounterAsync(host, s.Screening.Id, "B1", "desk-buyer@test.seatline.dev");
        await MoveAsync(host, s, s.Slot + 2 * Hour);

        using (var admin = await AdminAsync(host))
        {
            var cancel = await admin.PostAsync($"/api/admin/screenings/{s.Screening.Id}/cancel", null, Ct);
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        }

        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<OrderLifecycle>()
                .CancelPaidOrdersOfScreeningAsync(s.Screening.Id, Ct);
        }

        Assert.Equal(OutgoingEmailStatus.Withdrawn, Assert.Single(await NoticesAsync(first.OrderId)).Status);
        Assert.Equal(OutgoingEmailStatus.Withdrawn, Assert.Single(await NoticesAsync(second)).Status);
    }

    [Fact]
    public async Task An_undeliverable_confirmation_withdraws_the_pending_notice()
    {
        await using var host = NewHost();
        var s = await NewScreeningAsync(Hour);
        var purchase = await BuyOnlineAsync(host, s.Screening.Id, "en", "A1");
        await MoveAsync(host, s, s.Slot + 2 * Hour);

        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandleEmailUndeliverableAsync(purchase.OrderId, Ct);
        }

        var order = await factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == purchase.OrderId, Ct));
        Assert.NotEqual(OrderStatus.Paid, order.Status);
        Assert.Equal(OutgoingEmailStatus.Withdrawn, Assert.Single(await NoticesAsync(purchase.OrderId)).Status);
    }

    // -- races with the sender and with cancels -----------------------------------------------------------

    [Fact]
    public async Task A_notice_of_an_order_that_is_no_longer_paid_is_withdrawn_not_sent()
    {
        await using var host = NewHost();
        var s = await NewScreeningAsync(Hour);
        var purchase = await BuyOnlineAsync(host, s.Screening.Id, "en", "A1");
        // The sender runs on a fake clock at its own instant in the past, so it only finds the row written for it.
        var clock = new FakeTimeProvider(EmailSenderTests.NextEpoch(new DateTimeOffset(2020, 1, 1, 12, 0, 0, TimeSpan.Zero)));
        var smtp = new EmailSenderTests.RecordingSmtpSender();
        await using var sending = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Email:Enabled", "true");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
                services.RemoveAll<IPaymentGateway>();
                services.AddSingleton<IPaymentGateway>(new RecordingPaymentGateway());
                services.RemoveAll<ISmtpSender>();
                services.AddSingleton<ISmtpSender>(smtp);
            });
        });
        var noticeId = Guid.CreateVersion7();
        await factory.WithDbAsync(async db =>
        {
            db.OutgoingEmails.Add(new OutgoingEmail
            {
                Id = noticeId,
                OrderId = purchase.OrderId,
                Kind = OutgoingEmailKind.Rescheduled,
                PreviousStartsAt = s.Screening.StartsAt,
                To = "someone@test.seatline.dev",
                Subject = "s",
                HtmlBody = "<p>h</p>",
                TextBody = "t",
                Language = "en",
                Status = OutgoingEmailStatus.Pending,
                NextAttemptAt = clock.GetUtcNow(),
                CreatedAt = clock.GetUtcNow(),
            });
            await db.SaveChangesAsync(Ct);
            await db.Orders.Where(o => o.Id == purchase.OrderId)
                .ExecuteUpdateAsync(o => o.SetProperty(x => x.Status, OrderStatus.Refunding), Ct);
        });

        var worker = sending.Services.GetServices<IHostedService>().OfType<EmailOutboxSender>().Single();
        await worker.SendDueAsync(Ct);

        Assert.Empty(smtp.Sent);
        var row = await factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking().SingleAsync(e => e.Id == noticeId, Ct));
        Assert.Equal(OutgoingEmailStatus.Withdrawn, row.Status);
        Assert.Null(row.LeaseUntil);
    }

    [Fact]
    public async Task A_notice_the_sender_is_sending_is_not_withdrawn_and_counts_as_heard_of()
    {
        await using var host = NewHost();
        var s = await NewScreeningAsync(Hour);
        var purchase = await BuyOnlineAsync(host, s.Screening.Id, "en", "A1");
        await MoveAsync(host, s, s.Slot + 2 * Hour);
        await factory.WithDbAsync(db => db.OutgoingEmails
            .Where(e => e.OrderId == purchase.OrderId && e.Kind == OutgoingEmailKind.Rescheduled)
            .ExecuteUpdateAsync(e => e.SetProperty(x => x.LeaseUntil, DateTimeOffset.UtcNow.AddHours(1)), Ct));

        await MoveAsync(host, s, s.Slot + 3 * Hour);

        var notices = await NoticesAsync(purchase.OrderId);
        Assert.Equal(2, notices.Count);
        Assert.Equal(OutgoingEmailStatus.Pending, notices[0].Status);
        Assert.Equal(OutgoingEmailStatus.Pending, notices[1].Status);
        Assert.Equal(s.Slot + 2 * Hour, notices[1].PreviousStartsAt);
    }

    [Fact]
    public async Task A_confirmation_the_sender_is_sending_keeps_its_body()
    {
        await using var host = NewHost();
        var s = await NewScreeningAsync(Hour);
        var purchase = await BuyOnlineAsync(host, s.Screening.Id, "en", "A1");
        await factory.WithDbAsync(db => db.OutgoingEmails
            .Where(e => e.OrderId == purchase.OrderId && e.Kind == OutgoingEmailKind.Confirmation)
            .ExecuteUpdateAsync(e => e.SetProperty(x => x.LeaseUntil, DateTimeOffset.UtcNow.AddHours(1)), Ct));
        var before = await ConfirmationAsync(purchase.OrderId);

        await MoveAsync(host, s, s.Slot + 2 * Hour);

        var after = await ConfirmationAsync(purchase.OrderId);
        Assert.Equal(before.TextBody, after.TextBody);
        Assert.Equal(before.HtmlBody, after.HtmlBody);
        Assert.Single(await NoticesAsync(purchase.OrderId));
    }

    // -- time zones ---------------------------------------------------------------------------------------

    [Fact]
    public async Task A_move_across_the_spring_clock_change_keeps_the_end_and_shows_cinema_local_times()
    {
        await using var host = NewHost();
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var movie = await CatalogApi.CreateMovieAsync(admin, 60);
        // Saturday 29 March 2042, 22:00 UTC = 23:00 in Madrid (winter time); the last Sunday of March is the 30th.
        var original = new DateTimeOffset(2042, 3, 29, 22, 0, 0, TimeSpan.Zero);
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, original);
        var s = new Setup(screening, movie, original);
        var purchase = await BuyOnlineAsync(host, screening.Id, "en", "A1");
        var moved = new DateTimeOffset(2042, 3, 30, 12, 0, 0, TimeSpan.Zero); // 14:00 in Madrid (summer time)

        await MoveAsync(host, s, moved);

        var row = await RowAsync(screening.Id);
        Assert.Equal(moved, row.StartsAt);
        Assert.Equal(screening.EndsAt - screening.StartsAt, row.EndsAt - row.StartsAt);
        var notice = Assert.Single(await NoticesAsync(purchase.OrderId));
        Assert.Equal(original, notice.PreviousStartsAt);
        Assert.Contains("Saturday 29 March 2042 · 23:00", notice.TextBody);
        Assert.Contains("Sunday 30 March 2042 · 14:00", notice.TextBody);
    }

    private static DateTimeOffset Local(DateTimeOffset instant) =>
        TimeZoneInfo.ConvertTime(instant, TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid"));

    private static int CountOf(string text, string needle) =>
        (text.Length - text.Replace(needle, "", StringComparison.Ordinal).Length) / needle.Length;
}
