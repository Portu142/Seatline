using Seatline.Api.Tickets;

namespace Seatline.Api.Emails;

/// <summary>
/// Builds the outbox row of an order's confirmation email. Never throws: rendering must not block the Paid
/// transaction, so a render failure leaves the body empty with the error in <see cref="OutgoingEmail.LastError"/>,
/// and the sender renders again on each attempt ("no email, no charge").
/// </summary>
public sealed partial class TicketEmailComposer(ITicketEmailRenderer renderer, ILogger<TicketEmailComposer> logger)
{
    private const int MaxErrorLength = 2000;

    /// <param name="sendingEnabled"><c>Email:Enabled</c>. When off the row is <see cref="OutgoingEmailStatus.NotSent"/> (final).</param>
    public OutgoingEmail Compose(TicketDocument doc, bool sendingEnabled, DateTimeOffset now)
    {
        var email = new OutgoingEmail
        {
            Id = Guid.CreateVersion7(now),
            OrderId = doc.OrderId,
            To = doc.CustomerEmail,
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

    internal static string Truncate(string error) => error.Length <= MaxErrorLength ? error : error[..MaxErrorLength];

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Rendering the confirmation email of order {OrderId} failed; stored without a body to retry later")]
    private static partial void LogRenderFailed(ILogger logger, Guid orderId, Exception exception);
}
