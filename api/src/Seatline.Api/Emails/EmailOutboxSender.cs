using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MimeKit;
using Seatline.Api.Data;
using Seatline.Api.Payments;
using Seatline.Api.Tickets;

namespace Seatline.Api.Emails;

/// <summary>
/// Sends the confirmation emails waiting in the outbox. Registered only while <c>Email:Enabled</c> is true. Every
/// <c>Email:PollSeconds</c> it claims up to <see cref="EmailRetry.BatchSize"/> due rows (a lease, committed at once, so
/// several API instances never send a row at the same time), then sends each one outside any transaction: renders it
/// if it has no body yet, builds the message with the QR images and the PDF, and hands it to <see cref="ISmtpSender"/>.
/// The outcome is recorded in a short statement of its own: Sent, or the next attempt after the
/// <see cref="EmailRetry.Delays"/> backoff, or after <see cref="EmailRetry.MaxAttempts"/> failures Failed, which is
/// reported to <see cref="IEmailUndeliverableHandler"/> ("no email, no charge").
/// </summary>
public sealed partial class EmailOutboxSender(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    IOptions<EmailOptions> options,
    ILogger<EmailOutboxSender> logger) : BackgroundService
{
    /// <summary>
    /// Claims the due rows and sends them one by one. Returns how many the SMTP server accepted. A row is only started
    /// while at least <see cref="EmailRetry.LeaseMargin"/> of its lease is left, so a slow batch never sends a row
    /// whose lease could expire mid-send (another instance would claim and send it too); the rest of the batch is left
    /// alone and claimed again once its lease has expired.
    /// </summary>
    public async Task<int> SendDueAsync(CancellationToken ct)
    {
        var claimed = await ClaimAsync(ct);
        var sent = 0;
        for (var i = 0; i < claimed.Count; i++)
        {
            var email = claimed[i];
            if (clock.GetUtcNow() >= email.LeaseUntil!.Value - EmailRetry.LeaseMargin)
            {
                LogBatchLeaseRunningOut(logger, claimed.Count - i);
                break;
            }

            try
            {
                if (await SendOneAsync(email, ct))
                {
                    sent++;
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // Recording the outcome failed (the database, not the email). The lease runs out and the row is
                // claimed again, so at worst the customer gets the email twice.
                LogRecordFailed(logger, email.Id, email.OrderId, e);
            }
        }

        return sent;
    }

    /// <summary>
    /// Leases up to a batch of due rows: Pending, next attempt reached, no live lease. One statement in its own
    /// (autocommit) transaction; SKIP LOCKED makes concurrent claimers take disjoint rows, and FOR UPDATE re-checks the
    /// lease of a row another claimer has just committed.
    /// </summary>
    private async Task<List<OutgoingEmail>> ClaimAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = clock.GetUtcNow();
        var leaseUntil = now + EmailRetry.Lease;

        // 'Pending' is a literal so the filtered index on Pending rows applies.
        return await db.OutgoingEmails
            .FromSql($"""
                UPDATE "OutgoingEmails" SET "LeaseUntil" = {leaseUntil}
                WHERE "Id" IN (
                    SELECT "Id" FROM "OutgoingEmails"
                    WHERE "Status" = 'Pending'
                      AND "NextAttemptAt" <= {now}
                      AND ("LeaseUntil" IS NULL OR "LeaseUntil" <= {now})
                    ORDER BY "NextAttemptAt"
                    LIMIT {EmailRetry.BatchSize}
                    FOR UPDATE SKIP LOCKED)
                RETURNING *
                """)
            .AsNoTracking()
            .ToListAsync(ct);
    }

    /// <summary>Sends one claimed row (no transaction open) and records the outcome. True when it was sent.</summary>
    private async Task<bool> SendOneAsync(OutgoingEmail email, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        if (email.Kind == OutgoingEmailKind.Rescheduled && await WithdrawIfOrderClosedAsync(services, email))
        {
            return false;
        }

        RenderedEmail? rendered = null;
        var stage = "Rendering";
        try
        {
            var message = email.Kind switch
            {
                OutgoingEmailKind.Cancellation => await BuildCancellationAsync(services, email, r => rendered = r, ct),
                OutgoingEmailKind.Rescheduled => await BuildRescheduledAsync(services, email, r => rendered = r, ct),
                _ => await BuildConfirmationAsync(services, email, r => rendered = r, ct),
            };
            stage = "Sending";
            await services.GetRequiredService<ISmtpSender>().SendAsync(message, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            await RecordFailureAsync(services, email, rendered, $"{stage} failed: {e.GetType().Name}: {e.Message}", e);
            return false;
        }

        await RecordSentAsync(services, email, rendered);
        return true;
    }

    /// <summary>
    /// A time-change notice is only worth sending while the order is Paid: a cancel that committed after the move
    /// wrote it closed the order (Paid never comes back), and its QR codes no longer work. Such a row is withdrawn
    /// (only while this sender still holds its lease) and not sent. True when it was.
    /// </summary>
    private async Task<bool> WithdrawIfOrderClosedAsync(IServiceProvider services, OutgoingEmail email)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var status = await db.Orders.AsNoTracking()
            .Where(o => o.Id == email.OrderId).Select(o => (OrderStatus?)o.Status).FirstOrDefaultAsync(CancellationToken.None);
        if (status == OrderStatus.Paid)
        {
            return false;
        }

        await Leased(db, email).ExecuteUpdateAsync(
            set => set.SetProperty(e => e.Status, OutgoingEmailStatus.Withdrawn)
                .SetProperty(e => e.LeaseUntil, (DateTimeOffset?)null),
            CancellationToken.None);
        return true;
    }

    private static async Task<MimeMessage> BuildConfirmationAsync(
        IServiceProvider services, OutgoingEmail email, Action<RenderedEmail> onRendered, CancellationToken ct)
    {
        var doc = await services.GetRequiredService<TicketDocuments>().LoadAsync(email.OrderId, ct)
            ?? throw new InvalidOperationException($"Order {email.OrderId} does not exist.");
        if (email.Subject is null || email.HtmlBody is null || email.TextBody is null)
        {
            var rendered = services.GetRequiredService<ITicketEmailRenderer>().Render(doc);
            Apply(email, rendered);
            onRendered(rendered);
        }

        return services.GetRequiredService<TicketEmailMessageBuilder>().Build(email, doc, TicketPdf.Render(doc));
    }

    /// <summary>
    /// A time-change notice carries the live tickets' QR images and the PDF like a confirmation, but it is its own
    /// email: it is rendered from <see cref="OutgoingEmail.PreviousStartsAt"/> when it has no body yet, and its
    /// failure never cancels the order.
    /// </summary>
    private static async Task<MimeMessage> BuildRescheduledAsync(
        IServiceProvider services, OutgoingEmail email, Action<RenderedEmail> onRendered, CancellationToken ct)
    {
        var doc = await services.GetRequiredService<TicketDocuments>().LoadAsync(email.OrderId, ct)
            ?? throw new InvalidOperationException($"Order {email.OrderId} does not exist.");
        if (email.Subject is null || email.HtmlBody is null || email.TextBody is null)
        {
            var previous = email.PreviousStartsAt
                ?? throw new InvalidOperationException($"Time-change email {email.Id} has no previous start.");
            var rendered = services.GetRequiredService<IRescheduleEmailRenderer>().Render(doc, previous);
            Apply(email, rendered);
            onRendered(rendered);
        }

        var live = doc with { Tickets = [.. doc.Tickets.Where(t => t.Status != TicketStatus.Cancelled)] };
        return services.GetRequiredService<TicketEmailMessageBuilder>().Build(email, live, TicketPdf.Render(live));
    }

    /// <summary>A cancellation notice carries no QR images and no PDF; it is rendered from its refund record when it has no body yet.</summary>
    private static async Task<MimeMessage> BuildCancellationAsync(
        IServiceProvider services, OutgoingEmail email, Action<RenderedEmail> onRendered, CancellationToken ct)
    {
        if (email.Subject is null || email.HtmlBody is null || email.TextBody is null)
        {
            var refundId = email.RefundId
                ?? throw new InvalidOperationException($"Cancellation email {email.Id} has no refund record.");
            var refund = await services.GetRequiredService<AppDbContext>().Refunds.AsNoTracking()
                .FirstOrDefaultAsync(r => r.Id == refundId, ct)
                ?? throw new InvalidOperationException($"Refund {refundId} does not exist.");
            var doc = await services.GetRequiredService<TicketDocuments>().LoadRefundAsync(refundId, ct)
                ?? throw new InvalidOperationException($"Order {email.OrderId} does not exist.");
            var notice = new CancellationNotice(refund.Reason, refund.Amount, SeatsRemain: !refund.ClosesOrder);
            var rendered = services.GetRequiredService<ICancellationEmailRenderer>().Render(doc, notice);
            Apply(email, rendered);
            onRendered(rendered);
        }

        return services.GetRequiredService<TicketEmailMessageBuilder>().BuildCancellation(email);
    }

    private static void Apply(OutgoingEmail email, RenderedEmail rendered)
    {
        email.Subject = rendered.Subject;
        email.HtmlBody = rendered.HtmlBody;
        email.TextBody = rendered.TextBody;
    }

    // Outcomes are recorded even while shutting down (CancellationToken.None): a sent email left unrecorded would be
    // sent again. Each update applies only while this sender still holds its lease.
    private async Task RecordSentAsync(IServiceProvider services, OutgoingEmail email, RenderedEmail? rendered)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var now = clock.GetUtcNow();
        var updated = await Leased(db, email).ExecuteUpdateAsync(
            set =>
            {
                set.SetProperty(e => e.Status, OutgoingEmailStatus.Sent)
                    .SetProperty(e => e.SentAt, now)
                    .SetProperty(e => e.LeaseUntil, (DateTimeOffset?)null);
                if (rendered is not null)
                {
                    // Stored as sent, so the viewer shows the same email.
                    set.SetProperty(e => e.Subject, rendered.Subject)
                        .SetProperty(e => e.HtmlBody, rendered.HtmlBody)
                        .SetProperty(e => e.TextBody, rendered.TextBody);
                }
            },
            CancellationToken.None);
        if (updated == 0)
        {
            LogLeaseLost(logger, email.Id, email.OrderId);
        }

        LogSent(logger, email.Kind, email.OrderId, email.Attempts + 1);
    }

    private async Task RecordFailureAsync(
        IServiceProvider services, OutgoingEmail email, RenderedEmail? rendered, string error, Exception exception)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var now = clock.GetUtcNow();
        var attempts = email.Attempts + 1;
        var failed = attempts >= EmailRetry.MaxAttempts;
        var lastError = TicketEmailComposer.Truncate(error);
        var nextAttemptAt = failed
            ? email.NextAttemptAt
            : now + EmailRetry.Delays[Math.Min(attempts, EmailRetry.Delays.Count) - 1];

        var updated = await Leased(db, email).ExecuteUpdateAsync(
            set =>
            {
                set.SetProperty(e => e.Status, failed ? OutgoingEmailStatus.Failed : OutgoingEmailStatus.Pending)
                    .SetProperty(e => e.Attempts, attempts)
                    .SetProperty(e => e.LastError, lastError)
                    .SetProperty(e => e.NextAttemptAt, nextAttemptAt)
                    .SetProperty(e => e.LeaseUntil, (DateTimeOffset?)null);
                if (rendered is not null)
                {
                    // Rendered but not sent: keep the body so the next attempt does not render again.
                    set.SetProperty(e => e.Subject, rendered.Subject)
                        .SetProperty(e => e.HtmlBody, rendered.HtmlBody)
                        .SetProperty(e => e.TextBody, rendered.TextBody);
                }
            },
            CancellationToken.None);
        if (updated == 0)
        {
            LogLeaseLost(logger, email.Id, email.OrderId);
            return;
        }

        if (!failed)
        {
            LogAttemptFailed(logger, email.Kind, email.OrderId, attempts, nextAttemptAt, exception);
            return;
        }

        if (email.Kind != OutgoingEmailKind.Confirmation)
        {
            // Only a lost confirmation cancels and refunds the order; a lost notice (cancellation or time change)
            // changes nothing.
            LogNoticeUndeliverable(logger, email.Kind, email.OrderId, exception);
            return;
        }

        LogGaveUp(logger, email.OrderId, attempts, exception);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IEmailUndeliverableHandler>()
                .HandleEmailUndeliverableAsync(email.OrderId, CancellationToken.None);
        }
        catch (Exception e)
        {
            LogUndeliverableFailed(logger, email.OrderId, e);
        }
    }

    private static IQueryable<OutgoingEmail> Leased(AppDbContext db, OutgoingEmail email) =>
        db.OutgoingEmails.Where(e =>
            e.Id == email.Id && e.Status == OutgoingEmailStatus.Pending && e.LeaseUntil == email.LeaseUntil);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.PollSeconds), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await SendDueAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e)
                {
                    LogPollFailed(logger, e);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Kind} email of order {OrderId} sent (attempt {Attempt})")]
    private static partial void LogSent(ILogger logger, OutgoingEmailKind kind, Guid orderId, int attempt);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "{Kind} email of order {OrderId} failed (attempt {Attempt}); next attempt at {NextAttemptAt}")]
    private static partial void LogAttemptFailed(
        ILogger logger, OutgoingEmailKind kind, Guid orderId, int attempt, DateTimeOffset nextAttemptAt, Exception exception);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Confirmation email of order {OrderId} failed {Attempts} times; marked Failed")]
    private static partial void LogGaveUp(ILogger logger, Guid orderId, int attempts, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "The {Kind} email of order {OrderId} could not be delivered.")]
    private static partial void LogNoticeUndeliverable(ILogger logger, OutgoingEmailKind kind, Guid orderId, Exception exception);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Reporting the undeliverable confirmation email of order {OrderId} failed")]
    private static partial void LogUndeliverableFailed(ILogger logger, Guid orderId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Outbox row {EmailId} (order {OrderId}) was no longer leased by this sender; its outcome was not recorded")]
    private static partial void LogLeaseLost(ILogger logger, Guid emailId, Guid orderId);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Recording the outcome of outbox row {EmailId} (order {OrderId}) failed; it is retried when its lease runs out")]
    private static partial void LogRecordFailed(ILogger logger, Guid emailId, Guid orderId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "The lease of this email batch is running out; {Count} claimed rows are left for the next claim")]
    private static partial void LogBatchLeaseRunningOut(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Email outbox poll failed; retrying on the next poll")]
    private static partial void LogPollFailed(ILogger logger, Exception exception);
}

/// <summary>Stands in for <see cref="EmailOutboxSender"/> among the hosted services while sending is switched off.</summary>
public sealed class EmailSendingDisabled : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
