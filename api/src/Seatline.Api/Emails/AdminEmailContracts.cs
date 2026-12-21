namespace Seatline.Api.Emails;

/// <summary>
/// An outbox email that failed or is being retried. <see cref="Kind"/> is confirmation or cancellation;
/// <see cref="State"/> is failed or retrying; <see cref="Outcome"/> says what it means for the customer: refunded (a
/// failed confirmation whose order was cancelled and refunded), kept (a failed confirmation whose order stands),
/// notTold (a cancellation notice that never arrived) or retrying.
/// </summary>
public sealed record AdminEmailDto(
    Guid Id,
    DateTimeOffset CreatedAt,
    string To,
    string Kind,
    string State,
    int Attempts,
    int MaxAttempts,
    DateTimeOffset? NextAttemptAt,
    string? LastError,
    Guid OrderId,
    string OrderCode,
    string Outcome);

/// <summary>One page of <see cref="AdminEmailDto"/>, newest first; <see cref="FailedNotices"/> counts every failed cancellation notice.</summary>
public sealed record AdminEmailPageDto(IReadOnlyList<AdminEmailDto> Emails, string? Next, int FailedNotices);

/// <summary>The number of cancellation notices that could not be delivered.</summary>
public sealed record FailedNoticesDto(int FailedNotices);
