namespace Seatline.Api.Emails;

public enum OutgoingEmailStatus
{
    /// <summary>Waiting for the sender (also when it could not be rendered yet: the body is then null).</summary>
    Pending,

    /// <summary>The SMTP server accepted it.</summary>
    Sent,

    /// <summary>Every attempt failed; the order is cancelled and refunded ("no email, no charge").</summary>
    Failed,

    /// <summary>Sending was switched off when it was written. Final: it is never sent later.</summary>
    NotSent,

    /// <summary>The order was cancelled before this email was sent. Final: the sender never picks it up.</summary>
    Withdrawn,
}

/// <summary>Which email of an order an outbox row is.</summary>
public enum OutgoingEmailKind
{
    /// <summary>The ticket email, written when the order is paid.</summary>
    Confirmation,

    /// <summary>
    /// The cancellation notice, used both when the customer cancels the order and when a screening is cancelled.
    /// </summary>
    Cancellation,

    /// <summary>
    /// The time-change notice, written when an admin moves a screening that has buyers. An order may have several
    /// (one per move not yet sent), so unlike the other kinds it is not unique per order.
    /// </summary>
    Rescheduled,
}

/// <summary>
/// The transactional outbox row of an order's email: the confirmation, written in the same transaction that sets the
/// order Paid, the cancellation notice, or a time-change notice. One confirmation per order and one cancellation per
/// order and <see cref="RefundId"/>; any number of time-change notices. The HTML holds one
/// <see cref="TicketEmailRenderer.QrPlaceholder"/> per ticket where its QR image goes; the sender and the viewer
/// replace it.
/// </summary>
public sealed class OutgoingEmail
{
    public Guid Id { get; set; }

    public Guid OrderId { get; set; }

    public OutgoingEmailKind Kind { get; set; } = OutgoingEmailKind.Confirmation;

    /// <summary>The refund a <see cref="OutgoingEmailKind.Cancellation"/> row reports; null for a confirmation.</summary>
    public Guid? RefundId { get; set; }

    /// <summary>
    /// For a <see cref="OutgoingEmailKind.Rescheduled"/> row, the start the customer last heard of (shown as the
    /// "before" time of the notice); null for the other kinds.
    /// </summary>
    public DateTimeOffset? PreviousStartsAt { get; set; }

    public string To { get; set; } = "";

    public string? Subject { get; set; }

    public string? HtmlBody { get; set; }

    public string? TextBody { get; set; }

    public string Language { get; set; } = "en";

    public OutgoingEmailStatus Status { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset NextAttemptAt { get; set; }

    public DateTimeOffset? LeaseUntil { get; set; }

    public string? LastError { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? SentAt { get; set; }
}
