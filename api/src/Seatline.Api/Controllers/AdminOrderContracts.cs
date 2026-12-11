namespace Seatline.Api.Controllers;

public sealed record AdminCustomerDto(string Name, string Email);

public sealed record AdminOrderSeatDto(string Row, int Number);

/// <summary>
/// One order as the box office sees it. <see cref="Cancellable"/> follows the rules of the cancel itself; when it is
/// false, <see cref="NotCancellableReason"/> is the <see cref="Payments.CancelRefusals"/> code the cancel would answer.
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
    string Language);

/// <summary>The customer behind an email (null when no account has it) and their latest orders, newest first.</summary>
public sealed record AdminOrderSearchDto(AdminCustomerDto? Customer, IReadOnlyList<AdminOrderDto> Orders);
