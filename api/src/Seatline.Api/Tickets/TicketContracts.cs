namespace Seatline.Api.Tickets;

public sealed record TicketScreeningDto(
    Guid Id, string MovieTitle, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string HallName);

/// <summary>
/// <see cref="Status"/> is the <see cref="TicketStatus"/> name; <see cref="OrderPaidAt"/> is when the order was
/// paid, so the app can tell apart several orders for one screening. <see cref="TicketTypeName"/> is in the request
/// language and <see cref="Price"/> what the seat cost (after any coupon).
/// </summary>
public sealed record TicketDto(
    Guid Id,
    Guid OrderId,
    DateTimeOffset OrderPaidAt,
    string Status,
    string Row,
    int Number,
    TicketScreeningDto Screening,
    string TicketTypeName = "",
    decimal Price = 0);

/// <summary>
/// The stored confirmation email as the in-app viewer shows it. <see cref="Html"/> carries each QR as a
/// <c>data:image/png;base64</c> URI; <see cref="Status"/> is the <see cref="Emails.OutgoingEmailStatus"/> name.
/// </summary>
public sealed record OrderEmailDto(
    string To, string Subject, string Html, string Status, DateTimeOffset? SentAt, string AttachmentName);
