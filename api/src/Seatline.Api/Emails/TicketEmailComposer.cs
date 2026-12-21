using Seatline.Api.Tickets;

namespace Seatline.Api.Emails;

/// <summary>
/// Builds the outbox row of an order's confirmation, cancellation or time-change email. Never throws: rendering must not block the Paid
/// transaction, so a render failure leaves the body empty with the error in <see cref="OutgoingEmail.LastError"/>,
/// and the sender renders again on each attempt ("no email, no charge").
/// </summary>
public sealed partial class TicketEmailComposer(
    ITicketEmailRenderer renderer,
    ICancellationEmailRenderer cancellationRenderer,
    IRescheduleEmailRenderer rescheduleRenderer,
    ILogger<TicketEmailComposer> logger)
{
    private const int MaxErrorLength = 2000;

    /// <summary>The address an email is sent to; a document without one (a counter sale with no email) must not get here.</summary>
    private static string RecipientOf(TicketDocument doc) =>
        doc.CustomerEmail ?? throw new InvalidOperationException($"Order {doc.OrderId} has no email address.");

    /// <param name="sendingEnabled"><c>Email:Enabled</c>. When off the row is <see cref="OutgoingEmailStatus.NotSent"/> (final).</param>
    public OutgoingEmail Compose(TicketDocument doc, bool sendingEnabled, DateTimeOffset now)
    {
        var email = new OutgoingEmail
        {
            Id = Guid.CreateVersion7(now),
            OrderId = doc.OrderId,
            To = RecipientOf(doc),
            Language = doc.Language,
            Status = sendingEnabled ? OutgoingEmailStatus.Pending : OutgoingEmailStatus.NotSent,
            Attempts = 0,
            NextAttemptAt = now,
            CreatedAt = now,
        };

        try
        {
            var rendered = renderer.Render(doc);
            email.Subject = rendered.Subject;
            email.HtmlBody = rendered.HtmlBody;
            email.TextBody = rendered.TextBody;
        }
        catch (Exception e)
        {
            LogRenderFailed(logger, doc.OrderId, e);
            email.LastError = Truncate($"Rendering failed: {e.GetType().Name}: {e.Message}");
        }

        return email;
    }

    /// <summary>
    /// The outbox row of an order's cancellation notice; same Pending / NotSent rule and render-failure handling as
    /// <see cref="Compose"/>. <paramref name="doc"/> holds only the seats of the refund record
    /// <paramref name="refundId"/>, which the row is linked to.
    /// </summary>
    public OutgoingEmail ComposeCancellation(
        TicketDocument doc, Guid refundId, CancellationNotice notice, bool sendingEnabled, DateTimeOffset now)
    {
        var email = new OutgoingEmail
        {
            Id = Guid.CreateVersion7(now),
            OrderId = doc.OrderId,
            Kind = OutgoingEmailKind.Cancellation,
            RefundId = refundId,
            To = RecipientOf(doc),
            Language = doc.Language,
            Status = sendingEnabled ? OutgoingEmailStatus.Pending : OutgoingEmailStatus.NotSent,
            Attempts = 0,
            NextAttemptAt = now,
            CreatedAt = now,
        };

        try
        {
            var rendered = cancellationRenderer.Render(doc, notice);
            email.Subject = rendered.Subject;
            email.HtmlBody = rendered.HtmlBody;
            email.TextBody = rendered.TextBody;
        }
        catch (Exception e)
        {
            LogCancellationRenderFailed(logger, doc.OrderId, e);
            email.LastError = Truncate($"Rendering failed: {e.GetType().Name}: {e.Message}");
        }

        return email;
    }

    /// <summary>
    /// The outbox row of a time-change notice: <paramref name="doc"/> is the order after the move (live tickets, new
    /// time) and <paramref name="previousStartsAt"/> the start the customer last heard of. Same Pending / NotSent
    /// rule and render-failure handling as <see cref="Compose"/>.
    /// </summary>
    public OutgoingEmail ComposeRescheduled(
        TicketDocument doc, DateTimeOffset previousStartsAt, bool sendingEnabled, DateTimeOffset now)
    {
        var email = new OutgoingEmail
        {
            Id = Guid.CreateVersion7(now),
            OrderId = doc.OrderId,
            Kind = OutgoingEmailKind.Rescheduled,
            PreviousStartsAt = previousStartsAt,
            To = RecipientOf(doc),
            Language = doc.Language,
            Status = sendingEnabled ? OutgoingEmailStatus.Pending : OutgoingEmailStatus.NotSent,
            Attempts = 0,
            NextAttemptAt = now,
            CreatedAt = now,
        };

        try
        {
            var rendered = rescheduleRenderer.Render(doc, previousStartsAt);
            email.Subject = rendered.Subject;
            email.HtmlBody = rendered.HtmlBody;
            email.TextBody = rendered.TextBody;
        }
        catch (Exception e)
        {
            LogRescheduledRenderFailed(logger, doc.OrderId, e);
            email.LastError = Truncate($"Rendering failed: {e.GetType().Name}: {e.Message}");
        }

        return email;
    }

    internal static string Truncate(string error) => error.Length <= MaxErrorLength ? error : error[..MaxErrorLength];

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Rendering the confirmation email of order {OrderId} failed; stored without a body to retry later")]
    private static partial void LogRenderFailed(ILogger logger, Guid orderId, Exception exception);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Rendering the cancellation email of order {OrderId} failed; stored without a body to retry later")]
    private static partial void LogCancellationRenderFailed(ILogger logger, Guid orderId, Exception exception);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Rendering the time-change email of order {OrderId} failed; stored without a body to retry later")]
    private static partial void LogRescheduledRenderFailed(ILogger logger, Guid orderId, Exception exception);
}
