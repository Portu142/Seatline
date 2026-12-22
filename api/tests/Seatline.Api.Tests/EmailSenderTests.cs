using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using MimeKit;
using Seatline.Api.Catalog;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class EmailSenderTests(SeatlineApiFactory factory)
{
    private static int _epoch;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    /// <summary>
    /// The shared database keeps the outbox rows of every other test, and the sender claims every due row. Each test
    /// runs its sender on a fake clock at its own instant in the past, a week before any earlier test's, so only the
    /// rows it pays for itself (stamped with that clock) are ever due.
    /// </summary>
    internal static DateTimeOffset NextEpoch(DateTimeOffset start) => start.AddDays(-7 * Interlocked.Increment(ref _epoch));

    private sealed class Sender
    {
        public required WebApplicationFactory<Program> Host { get; init; }

        public required FakeTimeProvider Clock { get; init; }

        public required RecordingSmtpSender Smtp { get; init; }

        public required RecordingUndeliverableHandler Undeliverable { get; init; }

        public EmailOutboxSender Worker => Host.Services.GetServices<IHostedService>().OfType<EmailOutboxSender>().Single();
    }

    /// <summary>A host with sending switched on, a fake clock, a recording SMTP sender and undeliverable handler.</summary>
    private Sender NewSender(ITicketEmailRenderer? renderer = null, ISmtpSender? smtpOverride = null)
    {
        var clock = new FakeTimeProvider(NextEpoch(new DateTimeOffset(2020, 1, 1, 12, 0, 0, TimeSpan.Zero)));
        var smtp = new RecordingSmtpSender();
        var undeliverable = new RecordingUndeliverableHandler();
        var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Email:Enabled", "true");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
                services.RemoveAll<IPaymentGateway>();
                services.AddSingleton<IPaymentGateway>(new RecordingPaymentGateway());
                services.RemoveAll<ISmtpSender>();
                services.AddSingleton(smtpOverride ?? smtp);
                services.RemoveAll<IEmailUndeliverableHandler>();
                services.AddSingleton<IEmailUndeliverableHandler>(undeliverable);
                if (renderer is not null)
                {
                    services.RemoveAll<ITicketEmailRenderer>();
                    services.AddSingleton(renderer);
                }
            });
        });
        return new Sender { Host = host, Clock = clock, Smtp = smtp, Undeliverable = undeliverable };
    }

    /// <summary>
    /// A new customer holds and checks out the seats through the main host (real clock, so its sign-in is valid);
    /// the payment is then reported through <paramref name="payHost"/>, whose clock and settings stamp the outbox row.
    /// </summary>
    private async Task<Guid> PayAsync(WebApplicationFactory<Program> payHost, params string[] labels)
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        var client = users[0].Client;

        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screening.Id}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var checkoutResponse = await client.PostAsync($"/api/holds/{hold.HoldId}/checkout", null, Ct);
        Assert.Equal(HttpStatusCode.OK, checkoutResponse.StatusCode);
        var orderId = (await checkoutResponse.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;

        await using var scope = payHost.Services.CreateAsyncScope();
        var status = await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct);
        Assert.Equal(OrderStatus.Paid, status);
        return orderId;
    }

    private Task<OutgoingEmail> EmailAsync(Guid orderId, OutgoingEmailKind kind = OutgoingEmailKind.Confirmation) =>
        factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking()
            .SingleAsync(e => e.OrderId == orderId && e.Kind == kind, Ct));

    private Task<List<Ticket>> TicketsAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Tickets.AsNoTracking().Where(t => t.OrderId == orderId).ToListAsync(Ct));

    private static IReadOnlyList<MimePart> InlineImages(MimeMessage message) =>
        [.. message.BodyParts.OfType<MimePart>().Where(p => p.ContentType.IsMimeType("image", "png") && p.ContentId is not null)];

    [Fact]
    public async Task Due_row_is_sent_with_qr_images_and_the_pdf()
    {
        var sender = NewSender();
        using var host = sender.Host;
        var orderId = await PayAsync(host, "B1", "B2");
        var row = await EmailAsync(orderId);
        var tickets = await TicketsAsync(orderId);

        Assert.Equal(1, await sender.Worker.SendDueAsync(Ct));

        var message = Assert.Single(sender.Smtp.Sent);
        Assert.Equal(row.To, Assert.Single(message.To.Mailboxes).Address);
        Assert.Equal(row.Subject, message.Subject);
        var from = Assert.Single(message.From.Mailboxes);
        Assert.Equal("tickets@seatline.dev", from.Address);
        Assert.Equal("Seatline", from.Name);
        Assert.Equal(row.TextBody, message.TextBody);

        // One inline QR per ticket, each referenced from the HTML instead of its placeholder.
        var images = InlineImages(message);
        Assert.Equal(tickets.Count, images.Count);
        Assert.DoesNotContain("{{qr:", message.HtmlBody);
        foreach (var image in images)
        {
            Assert.Contains($"cid:{image.ContentId}", message.HtmlBody);
            await using var png = new MemoryStream();
            await image.Content!.DecodeToAsync(png, Ct);
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png.ToArray()[..4]);
        }

        var pdf = Assert.Single(message.Attachments.OfType<MimePart>());
        Assert.Equal(TicketPdf.FileName(orderId), pdf.FileName);
        Assert.True(pdf.ContentType.IsMimeType("application", "pdf"));

        var sent = await EmailAsync(orderId);
        Assert.Equal(OutgoingEmailStatus.Sent, sent.Status);
        Assert.Equal(sender.Clock.GetUtcNow(), sent.SentAt);
        Assert.Null(sent.LeaseUntil);
        Assert.Equal(0, sent.Attempts);

        // Nothing is due any more.
        Assert.Equal(0, await sender.Worker.SendDueAsync(Ct));
        Assert.Single(sender.Smtp.Sent);
    }

    [Fact]
    public async Task Failure_schedules_the_backoff()
    {
        var sender = NewSender();
        using var host = sender.Host;
        var orderId = await PayAsync(host, "B4");
        sender.Smtp.Fail = true;

        TimeSpan[] delays =
        [
            TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5),
            TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(15),
        ];
        Assert.Equal(delays, EmailRetry.Delays);
        for (var attempt = 1; attempt <= delays.Length; attempt++)
        {
            Assert.Equal(0, await sender.Worker.SendDueAsync(Ct));

            var row = await EmailAsync(orderId);
            var now = sender.Clock.GetUtcNow();
            Assert.Equal(OutgoingEmailStatus.Pending, row.Status);
            Assert.Equal(attempt, row.Attempts);
            Assert.Equal(now + delays[attempt - 1], row.NextAttemptAt);
            Assert.Null(row.LeaseUntil);
            Assert.Contains("SMTP refused", row.LastError);

            // Not due a moment before its time.
            sender.Clock.Advance(delays[attempt - 1] - TimeSpan.FromSeconds(1));
            Assert.Equal(0, await sender.Worker.SendDueAsync(Ct));
            Assert.Equal(attempt, (await EmailAsync(orderId)).Attempts);
            sender.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(delays.Length, sender.Smtp.Attempts);
        Assert.Empty(sender.Undeliverable.Orders);
    }

    [Fact]
    public async Task Sixth_failure_marks_failed_and_reports_undeliverable()
    {
        var sender = NewSender();
        using var host = sender.Host;
        var orderId = await PayAsync(host, "B6");
        sender.Smtp.Fail = true;

        // Advanced only to each next attempt: the hosted timers (one hour in tests) must not tick and race this test.
        for (var attempt = 1; attempt <= EmailRetry.MaxAttempts; attempt++)
        {
            await sender.Worker.SendDueAsync(Ct);
            var current = await EmailAsync(orderId);
            Assert.Equal(attempt, current.Attempts);
            if (attempt < EmailRetry.MaxAttempts)
            {
                sender.Clock.Advance(current.NextAttemptAt - sender.Clock.GetUtcNow());
            }
        }

        var row = await EmailAsync(orderId);
        Assert.Equal(6, EmailRetry.MaxAttempts);
        Assert.Equal(OutgoingEmailStatus.Failed, row.Status);
        Assert.Null(row.LeaseUntil);
        Assert.Null(row.SentAt);
        Assert.Equal([orderId], sender.Undeliverable.Orders);

        // A Failed row is final: never claimed again, never reported again.
        sender.Clock.Advance(TimeSpan.FromMinutes(15));
        Assert.Equal(0, await sender.Worker.SendDueAsync(Ct));
        Assert.Equal(6, sender.Smtp.Attempts);
        Assert.Equal([orderId], sender.Undeliverable.Orders);
    }

    /// <summary>Writes a Cancellation outbox row for the order, due at <paramref name="due"/>.</summary>
    private Task AddCancellationRowAsync(
        Guid orderId, OutgoingEmailStatus status, DateTimeOffset due, bool withBody = true, Guid? refundId = null) =>
        factory.WithDbAsync(async db =>
        {
            db.OutgoingEmails.Add(new OutgoingEmail
            {
                Id = Guid.NewGuid(),
                OrderId = orderId,
                Kind = OutgoingEmailKind.Cancellation,
                RefundId = refundId,
                To = "customer@example.com",
                Subject = withBody ? "Cancelled" : null,
                HtmlBody = withBody ? "<p>Cancelled</p>" : null,
                TextBody = withBody ? "Cancelled" : null,
                Status = status,
                CreatedAt = due,
                NextAttemptAt = due,
            });
            await db.SaveChangesAsync(Ct);
        });

    private Task<OutgoingEmail> CancellationRowAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking()
            .SingleAsync(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Cancellation, Ct));

    [Fact]
    public async Task A_failed_cancellation_email_does_not_cancel_the_order()
    {
        var sender = NewSender();
        using var host = sender.Host;
        var orderId = await PayAsync(host, "B7");
        Assert.Equal(1, await sender.Worker.SendDueAsync(Ct));
        await AddCancellationRowAsync(orderId, OutgoingEmailStatus.Pending, sender.Clock.GetUtcNow());
        sender.Smtp.Fail = true;
        var attemptsBefore = sender.Smtp.Attempts;

        for (var attempt = 1; attempt <= EmailRetry.MaxAttempts; attempt++)
        {
            await sender.Worker.SendDueAsync(Ct);
            var current = await CancellationRowAsync(orderId);
            Assert.Equal(attempt, current.Attempts);
            if (attempt < EmailRetry.MaxAttempts)
            {
                sender.Clock.Advance(current.NextAttemptAt - sender.Clock.GetUtcNow());
            }
        }

        Assert.Equal(OutgoingEmailStatus.Failed, (await CancellationRowAsync(orderId)).Status);
        Assert.Equal(EmailRetry.MaxAttempts, sender.Smtp.Attempts - attemptsBefore);
        Assert.Empty(sender.Undeliverable.Orders);
        var order = await factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, Ct));
        Assert.Equal(OrderStatus.Paid, order.Status);
    }

    private Task<OutgoingEmail> RescheduledRowAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking()
            .SingleAsync(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Rescheduled, Ct));

    private Task AddRescheduledRowAsync(Guid orderId, DateTimeOffset due, bool withBody) =>
        factory.WithDbAsync(async db =>
        {
            db.OutgoingEmails.Add(new OutgoingEmail
            {
                Id = Guid.NewGuid(),
                OrderId = orderId,
                Kind = OutgoingEmailKind.Rescheduled,
                To = "customer@example.com",
                Language = "en",
                Subject = withBody ? "A new time" : null,
                HtmlBody = withBody ? "<p>New time</p>" : null,
                TextBody = withBody ? "New time" : null,
                Status = OutgoingEmailStatus.Pending,
                PreviousStartsAt = due.AddDays(30),
                CreatedAt = due,
                NextAttemptAt = due,
            });
            await db.SaveChangesAsync(Ct);
        });

    [Fact]
    public async Task A_rescheduled_row_without_a_body_is_rendered_and_sent_with_qr_images()
    {
        var sender = NewSender();
        using var host = sender.Host;
        var orderId = await PayAsync(host, "C1", "C2");
        Assert.Equal(1, await sender.Worker.SendDueAsync(Ct));
        await AddRescheduledRowAsync(orderId, sender.Clock.GetUtcNow(), withBody: false);

        Assert.Equal(1, await sender.Worker.SendDueAsync(Ct));

        var message = sender.Smtp.Sent.Last();
        Assert.Contains("has a new time", message.Subject);
        Assert.Equal(2, InlineImages(message).Count);
        Assert.DoesNotContain("{{qr:", message.HtmlBody);
        var row = await RescheduledRowAsync(orderId);
        Assert.Equal(OutgoingEmailStatus.Sent, row.Status);
        Assert.Equal(message.Subject, row.Subject);
    }

    [Fact]
    public async Task A_failed_rescheduled_email_does_not_cancel_the_order()
    {
        var sender = NewSender();
        using var host = sender.Host;
        var orderId = await PayAsync(host, "C3");
        Assert.Equal(1, await sender.Worker.SendDueAsync(Ct));
        await AddRescheduledRowAsync(orderId, sender.Clock.GetUtcNow(), withBody: true);
        sender.Smtp.Fail = true;

        for (var attempt = 1; attempt <= EmailRetry.MaxAttempts; attempt++)
        {
            await sender.Worker.SendDueAsync(Ct);
            var current = await RescheduledRowAsync(orderId);
            Assert.Equal(attempt, current.Attempts);
            if (attempt < EmailRetry.MaxAttempts)
            {
                sender.Clock.Advance(current.NextAttemptAt - sender.Clock.GetUtcNow());
            }
        }

        Assert.Equal(OutgoingEmailStatus.Failed, (await RescheduledRowAsync(orderId)).Status);
        Assert.Empty(sender.Undeliverable.Orders);
        var order = await factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, Ct));
        Assert.Equal(OrderStatus.Paid, order.Status);
    }

    [Fact]
    public async Task A_cancellation_email_is_sent_once_without_attachments()
    {
        var sender = NewSender();
        using var host = sender.Host;
        var orderId = await PayAsync(host, "B9");
        Assert.Equal(1, await sender.Worker.SendDueAsync(Ct));
        await AddCancellationRowAsync(orderId, OutgoingEmailStatus.Pending, sender.Clock.GetUtcNow());

        Assert.Equal(1, await sender.Worker.SendDueAsync(Ct));

        Assert.Equal(2, sender.Smtp.Sent.Count);
        var message = sender.Smtp.Sent.Last();
        Assert.Equal("Cancelled", message.Subject);
        Assert.Empty(message.Attachments);
        Assert.Empty(InlineImages(message));
        var row = await CancellationRowAsync(orderId);
        Assert.Equal(OutgoingEmailStatus.Sent, row.Status);
        Assert.Equal(sender.Clock.GetUtcNow(), row.SentAt);

        Assert.Equal(0, await sender.Worker.SendDueAsync(Ct));
        Assert.Equal(2, sender.Smtp.Sent.Count);
    }

    [Fact]
    public async Task A_cancellation_row_without_body_is_rendered_from_the_refund_reason()
    {
        var sender = NewSender();
        using var host = sender.Host;
        var orderId = await PayAsync(host, "C1");
        Assert.Equal(1, await sender.Worker.SendDueAsync(Ct));
        var refundId = await AddRefundAsync(orderId, RefundReasons.ScreeningCancelled, closesOrder: true, "C1");
        await AddCancellationRowAsync(
            orderId, OutgoingEmailStatus.Pending, sender.Clock.GetUtcNow(), withBody: false, refundId);

        Assert.Equal(1, await sender.Worker.SendDueAsync(Ct));

        var message = sender.Smtp.Sent.Last();
        Assert.StartsWith("Purchase cancelled: ", message.Subject);
        Assert.Contains("The cinema cancelled this screening.", message.TextBody);
        Assert.Empty(message.Attachments);
        Assert.Empty(InlineImages(message));
        var row = await CancellationRowAsync(orderId);
        Assert.Equal(OutgoingEmailStatus.Sent, row.Status);
        Assert.Equal(message.Subject, row.Subject);
    }

    /// <summary>A Pending refund record for the given seats (labels like "B1"): its tickets are cancelled and linked to it.</summary>
    private Task<Guid> AddRefundAsync(Guid orderId, string reason, bool closesOrder, params string[] labels) =>
        factory.WithDbAsync(async db =>
        {
            var tickets = (await db.Tickets.Where(t => t.OrderId == orderId).ToListAsync(Ct))
                .Where(t => labels.Contains($"{t.Row}{t.Number}"))
                .ToList();
            var refund = new Refund
            {
                Id = Guid.CreateVersion7(),
                OrderId = orderId,
                Amount = tickets.Sum(t => t.PaidPrice),
                Reason = reason,
                Status = RefundStatus.Pending,
                ClosesOrder = closesOrder,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            refund.IdempotencyKey = Refund.KeyFor(refund.Id);
            db.Refunds.Add(refund);
            foreach (var ticket in tickets)
            {
                ticket.Status = TicketStatus.Cancelled;
                ticket.RefundId = refund.Id;
            }

            await db.SaveChangesAsync(Ct);
            return refund.Id;
        });

    [Fact]
    public async Task Body_less_cancellation_is_rendered_from_its_refund_record()
    {
        var sender = NewSender();
        using var host = sender.Host;
        var orderId = await PayAsync(host, "D1", "D2");
        Assert.Equal(1, await sender.Worker.SendDueAsync(Ct));
        var refundId = await AddRefundAsync(orderId, RefundReasons.CustomerCancelled, closesOrder: false, "D1");
        var amount = (await TicketsAsync(orderId)).Single(t => t.RefundId == refundId).PaidPrice;
        await AddCancellationRowAsync(
            orderId, OutgoingEmailStatus.Pending, sender.Clock.GetUtcNow(), withBody: false, refundId);

        Assert.Equal(1, await sender.Worker.SendDueAsync(Ct));

        var message = sender.Smtp.Sent.Last();
        Assert.Contains("seat 1 ·", message.TextBody);
        Assert.DoesNotContain("seat 2 ·", message.TextBody);
        Assert.Contains("Refunded: €" + amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), message.TextBody);
        Assert.Contains("Your other seats are still valid.", message.TextBody);
        Assert.Contains("You cancelled these seats.", message.TextBody);
        Assert.Equal(OutgoingEmailStatus.Sent, (await CancellationRowAsync(orderId)).Status);
    }

    [Fact]
    public async Task Body_less_cancellation_without_a_refund_record_is_a_failed_attempt()
    {
        var sender = NewSender();
        using var host = sender.Host;
        var orderId = await PayAsync(host, "D3");
        Assert.Equal(1, await sender.Worker.SendDueAsync(Ct));
        var sentBefore = sender.Smtp.Sent.Count;
        await AddCancellationRowAsync(orderId, OutgoingEmailStatus.Pending, sender.Clock.GetUtcNow(), withBody: false);

        await sender.Worker.SendDueAsync(Ct);

        Assert.Equal(sentBefore, sender.Smtp.Sent.Count);
        var row = await CancellationRowAsync(orderId);
        Assert.Equal(1, row.Attempts);
        Assert.NotEqual(OutgoingEmailStatus.Sent, row.Status);
        Assert.Contains("no refund record", row.LastError);
    }

    [Fact]
    public async Task A_withdrawn_email_is_never_sent()
    {
        var sender = NewSender();
        using var host = sender.Host;
        var orderId = await PayAsync(host, "B8");
        Assert.Equal(1, await sender.Worker.SendDueAsync(Ct));
        await AddCancellationRowAsync(orderId, OutgoingEmailStatus.Withdrawn, sender.Clock.GetUtcNow() - TimeSpan.FromHours(1));
        var attemptsBefore = sender.Smtp.Attempts;

        sender.Clock.Advance(TimeSpan.FromMinutes(15));
        Assert.Equal(0, await sender.Worker.SendDueAsync(Ct));

        Assert.Equal(attemptsBefore, sender.Smtp.Attempts);
        var row = await CancellationRowAsync(orderId);
        Assert.Equal(OutgoingEmailStatus.Withdrawn, row.Status);
        Assert.Equal(0, row.Attempts);
        Assert.Null(row.SentAt);
        Assert.Null(row.LeaseUntil);
    }

    [Fact]
    public async Task Pending_row_without_body_is_rendered_then_sent()
    {
        var renderer = new FlakyRenderer { Fail = true };
        var sender = NewSender(renderer);
        using var host = sender.Host;
        var orderId = await PayAsync(host, "B8", "B9");
        var stored = await EmailAsync(orderId);
        Assert.Null(stored.HtmlBody);

        // Rendering still fails: an attempt like a failed send.
        Assert.Equal(0, await sender.Worker.SendDueAsync(Ct));
        var failed = await EmailAsync(orderId);
        Assert.Equal(1, failed.Attempts);
        Assert.Contains("template exploded", failed.LastError);
        Assert.Equal(sender.Clock.GetUtcNow() + TimeSpan.FromSeconds(30), failed.NextAttemptAt);
        Assert.Empty(sender.Smtp.Sent);

        renderer.Fail = false;
        sender.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(1, await sender.Worker.SendDueAsync(Ct));

        var message = Assert.Single(sender.Smtp.Sent);
        var sent = await EmailAsync(orderId);
        Assert.Equal(OutgoingEmailStatus.Sent, sent.Status);
        Assert.StartsWith("Your tickets for ", sent.Subject);
        Assert.Equal(sent.Subject, message.Subject);
        Assert.NotNull(sent.HtmlBody); // stored, so the viewer shows what was sent
        Assert.Contains("{{qr:", sent.HtmlBody);
        Assert.Equal(sent.TextBody, message.TextBody);
        Assert.Equal(2, InlineImages(message).Count);
    }

    [Fact]
    public async Task Two_senders_at_once_send_a_row_once()
    {
        var sender = NewSender();
        using var host = sender.Host;
        var orders = new List<Guid>();
        for (var i = 1; i <= 3; i++)
        {
            orders.Add(await PayAsync(host, $"C{i}"));
        }

        sender.Smtp.Delay = TimeSpan.FromMilliseconds(300); // keeps both senders busy at the same time
        var other = ActivatorUtilities.CreateInstance<EmailOutboxSender>(host.Services);
        var results = await Task.WhenAll(
            Task.Run(() => sender.Worker.SendDueAsync(Ct), Ct),
            Task.Run(() => other.SendDueAsync(Ct), Ct));

        Assert.Equal(3, results.Sum());
        Assert.Equal(3, sender.Smtp.Sent.Count);
        foreach (var orderId in orders)
        {
            var row = await EmailAsync(orderId);
            Assert.Equal(OutgoingEmailStatus.Sent, row.Status);
            Assert.Single(sender.Smtp.Sent, m => m.To.Mailboxes.Single().Address == row.To);
        }
    }

    [Fact]
    public async Task Expired_lease_is_claimed_again()
    {
        var sender = NewSender();
        using var host = sender.Host;
        var orderId = await PayAsync(host, "C6");
        var now = sender.Clock.GetUtcNow();

        // A sender claimed it and died before recording anything; its lease is still running.
        await factory.WithDbAsync(db => db.OutgoingEmails.Where(e => e.OrderId == orderId)
            .ExecuteUpdateAsync(e => e.SetProperty(x => x.LeaseUntil, now + TimeSpan.FromMinutes(1)), Ct));
        Assert.Equal(0, await sender.Worker.SendDueAsync(Ct));
        Assert.Empty(sender.Smtp.Sent);

        // Once the lease has run out, the row is due again.
        sender.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await sender.Worker.SendDueAsync(Ct));

        Assert.Single(sender.Smtp.Sent);
        var row = await EmailAsync(orderId);
        Assert.Equal(OutgoingEmailStatus.Sent, row.Status);
        Assert.Null(row.LeaseUntil);
    }

    [Fact]
    public async Task Claim_sets_a_two_minute_lease()
    {
        var sender = NewSender();
        using var host = sender.Host;
        var orderId = await PayAsync(host, "C8");
        DateTimeOffset? leaseWhileSending = null;
        sender.Smtp.OnSend = () => leaseWhileSending = factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking()
            .Where(e => e.OrderId == orderId).Select(e => e.LeaseUntil).SingleAsync(Ct)).GetAwaiter().GetResult();

        Assert.Equal(1, await sender.Worker.SendDueAsync(Ct));

        Assert.Equal(TimeSpan.FromMinutes(2), EmailRetry.Lease);
        Assert.Equal(sender.Clock.GetUtcNow() + EmailRetry.Lease, leaseWhileSending);
    }

    [Fact]
    public async Task Batch_outliving_its_lease_leaves_the_rest_for_the_next_claim()
    {
        var sender = NewSender();
        using var host = sender.Host;
        var orders = new List<Guid> { await PayAsync(host, "C10"), await PayAsync(host, "C11") };

        // The first send is so slow that less than the safety margin of the batch's lease is left afterwards.
        var first = true;
        sender.Smtp.OnSend = () =>
        {
            if (first)
            {
                first = false;
                sender.Clock.Advance(EmailRetry.Lease - EmailRetry.LeaseMargin);
            }
        };
        Assert.Equal(1, await sender.Worker.SendDueAsync(Ct));

        // The second row was not started: still Pending, untouched, its lease running out on its own.
        var rows = new List<OutgoingEmail>();
        foreach (var orderId in orders)
        {
            rows.Add(await EmailAsync(orderId));
        }

        var waiting = Assert.Single(rows, r => r.Status == OutgoingEmailStatus.Pending);
        Assert.Single(rows, r => r.Status == OutgoingEmailStatus.Sent);
        Assert.Equal(0, waiting.Attempts);
        Assert.NotNull(waiting.LeaseUntil);
        Assert.Single(sender.Smtp.Sent);

        // Nobody else can take it while that lease lives; once it expires the next claim sends it, once.
        var other = ActivatorUtilities.CreateInstance<EmailOutboxSender>(host.Services);
        Assert.Equal(0, await other.SendDueAsync(Ct));
        sender.Clock.Advance(waiting.LeaseUntil.Value - sender.Clock.GetUtcNow());
        Assert.Equal(1, await other.SendDueAsync(Ct));

        Assert.Equal(2, sender.Smtp.Sent.Count);
        Assert.Equal(OutgoingEmailStatus.Sent, (await EmailAsync(waiting.OrderId)).Status);
        Assert.Single(sender.Smtp.Sent, m => m.To.Mailboxes.Single().Address == waiting.To);
    }

    [Fact]
    public async Task Failed_disconnect_after_acceptance_counts_as_sent()
    {
        var client = new DisconnectFailingSmtpClient();
        var smtp = new SeamedMailKitSmtpSender(client);
        var sender = NewSender(smtpOverride: smtp);
        using var host = sender.Host;
        var orderId = await PayAsync(host, "C13");

        Assert.Equal(1, await sender.Worker.SendDueAsync(Ct));

        Assert.Equal(1, client.Accepted);
        Assert.True(client.DisconnectAttempted);
        var row = await EmailAsync(orderId);
        Assert.Equal(OutgoingEmailStatus.Sent, row.Status);
        Assert.Equal(0, row.Attempts);
        Assert.Null(row.LastError);
    }

    [Fact]
    public async Task NotSent_rows_are_never_sent()
    {
        var sender = NewSender();
        using var host = sender.Host;
        using var disabled = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(sender.Clock);
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(new RecordingPaymentGateway());
        }));
        var orderId = await PayAsync(disabled, "D1");
        Assert.Equal(OutgoingEmailStatus.NotSent, (await EmailAsync(orderId)).Status);

        // No worker runs while sending is off...
        Assert.Empty(disabled.Services.GetServices<IHostedService>().OfType<EmailOutboxSender>());

        // ...and a sender running elsewhere never picks the row up, even when it is long overdue.
        sender.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(0, await sender.Worker.SendDueAsync(Ct));

        Assert.Empty(sender.Smtp.Sent);
        var row = await EmailAsync(orderId);
        Assert.Equal(OutgoingEmailStatus.NotSent, row.Status);
        Assert.Equal(0, row.Attempts);
        Assert.Null(row.LeaseUntil);
        Assert.Empty(sender.Undeliverable.Orders);
    }

    /// <summary>Records every message; fails or waits on demand. Thread-safe (two senders share it).</summary>
    /// <summary>The real MailKit sender, talking to <paramref name="client"/> instead of a new connection.</summary>
    private sealed class SeamedMailKitSmtpSender(SmtpClient client) : MailKitSmtpSender(
        Options.Create(new SmtpOptions { Host = "smtp.test", Port = 25 }), NullLogger<MailKitSmtpSender>.Instance)
    {
        protected override SmtpClient CreateClient() => client;
    }

    /// <summary>An SMTP server that accepts the message and then drops the connection before QUIT is answered.</summary>
    private sealed class DisconnectFailingSmtpClient : SmtpClient
    {
        private int _accepted;

        public int Accepted => Volatile.Read(ref _accepted);

        public bool DisconnectAttempted { get; private set; }

        public override Task ConnectAsync(
            string host, int port = 0, SecureSocketOptions options = SecureSocketOptions.Auto, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public override Task<SendResult> SendAsync(
            FormatOptions options, ISendRequest request, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _accepted);
            return Task.FromResult(new SendResult("250 OK", [], []));
        }

        public override Task DisconnectAsync(bool quit, CancellationToken cancellationToken = default)
        {
            DisconnectAttempted = true;
            throw new IOException("Connection reset by peer (test double).");
        }
    }

    internal sealed class RecordingSmtpSender : ISmtpSender
    {
        private readonly ConcurrentQueue<MimeMessage> _sent = new();
        private int _attempts;

        public IReadOnlyList<MimeMessage> Sent => [.. _sent];

        public int Attempts => Volatile.Read(ref _attempts);

        public bool Fail { get; set; }

        public TimeSpan Delay { get; set; }

        public Action? OnSend { get; set; }

        public async Task SendAsync(MimeMessage message, CancellationToken ct)
        {
            Interlocked.Increment(ref _attempts);
            OnSend?.Invoke();
            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, ct);
            }

            if (Fail)
            {
                throw new InvalidOperationException("SMTP refused the message (test double).");
            }

            _sent.Enqueue(message);
        }
    }

    internal sealed class RecordingUndeliverableHandler : IEmailUndeliverableHandler
    {
        private readonly ConcurrentQueue<Guid> _orders = new();

        public IReadOnlyList<Guid> Orders => [.. _orders];

        public Task HandleEmailUndeliverableAsync(Guid orderId, CancellationToken ct)
        {
            _orders.Enqueue(orderId);
            return Task.CompletedTask;
        }
    }

    private sealed class FlakyRenderer : ITicketEmailRenderer
    {
        private readonly TicketEmailRenderer _real = new();

        public bool Fail { get; set; }

        public RenderedEmail Render(TicketDocument doc) =>
            Fail ? throw new InvalidOperationException("template exploded") : _real.Render(doc);
    }
}
