namespace Seatline.Api.Controllers;

public sealed record AdminCustomerDto(string Name, string Email);

public sealed record AdminOrderSeatDto(string Row, int Number);

/// <summary>One ticket of an order: <c>Status</c> is the <see cref="Tickets.TicketStatus"/> name.</summary>
public sealed record AdminOrderTicketDto(Guid Id, string Row, int Number, string Status, decimal PaidPrice);

/// <summary>
/// One order as the box office sees it. <see cref="Cancellable"/> follows the rules of the cancel itself; when it is
/// false, <see cref="NotCancellableReason"/> is the <see cref="Payments.CancelRefusals"/> code the cancel would answer
/// (<c>ticket_used</c> when no Valid ticket is left). <see cref="RefundedAmount"/> adds up every refund record of the
/// order, whatever its status. <see cref="Code"/> is the purchase code, <see cref="Channel"/> is <c>online</c> or
/// <c>counter</c>, <see cref="PaymentMethod"/> is set for counter orders only, and <see cref="Email"/> is the account
/// email online and the address given at the counter (null when none).
/// </summary>
public sealed record AdminOrderDto(
    Guid Id,
    string MovieTitle,
    DateTimeOffset StartsAt,
    string Auditorium,
    IReadOnlyList<AdminOrderSeatDto> Seats,
    decimal Total,
    string Status,
    string? RefundReason,
    bool Cancellable,
    string? NotCancellableReason,
    string Language,
    IReadOnlyList<AdminOrderTicketDto> Tickets,
    decimal RefundedAmount,
    string Code,
    string Channel,
    string? PaymentMethod,
    string? Email);

/// <summary>The customer behind an email (null when no account has it, and for code searches) and their latest orders, newest first.</summary>
public sealed record AdminOrderSearchDto(AdminCustomerDto? Customer, IReadOnlyList<AdminOrderDto> Orders);
