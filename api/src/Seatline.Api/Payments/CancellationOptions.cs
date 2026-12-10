namespace Seatline.Api.Payments;

public sealed class CancellationOptions
{
    public const string SectionName = "Cancellations";

    /// <summary>
    /// How long before the screening starts customer cancellations close: a customer may cancel and get the full
    /// refund until then. Must not be negative. The web copy ("cancellations close 2 hours before the screening")
    /// assumes the default of 2 hours.
    /// </summary>
    public TimeSpan Window { get; init; } = TimeSpan.FromHours(2);
}
