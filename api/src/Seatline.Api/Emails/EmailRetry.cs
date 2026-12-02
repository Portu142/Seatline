namespace Seatline.Api.Emails;

/// <summary>The outbox sender's retry policy ("no email, no charge" gives up after about 30 minutes).</summary>
public static class EmailRetry
{
    /// <summary>Wait after failures 1 to 5 before the next attempt.</summary>
    public static readonly IReadOnlyList<TimeSpan> Delays =
    [
        TimeSpan.FromSeconds(30),
        TimeSpan.FromMinutes(2),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(10),
        TimeSpan.FromMinutes(15),
    ];

    /// <summary>Attempts in all; the failure of the last one marks the row Failed.</summary>
    public const int MaxAttempts = 6;

    /// <summary>How long a claimed row is reserved for the sender that claimed it.</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    /// <summary>Longest an SMTP exchange (connect, authenticate, send) may take before it counts as failed.</summary>
    public static readonly TimeSpan SmtpDeadline = TimeSpan.FromSeconds(45);

    /// <summary>
    /// A claimed row is only started while at least this much of its lease is left (more than
    /// <see cref="SmtpDeadline"/> plus rendering), so its lease cannot run out mid-send and let another instance send
    /// it too. A row with less left is skipped and claimed again once its lease has expired.
    /// </summary>
    public static readonly TimeSpan LeaseMargin = TimeSpan.FromMinutes(1);

    /// <summary>Rows claimed per poll.</summary>
    public const int BatchSize = 10;
}
