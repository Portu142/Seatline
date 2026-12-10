namespace Seatline.Api.Payments;

public sealed class CancellationOptions
{
    public const string SectionName = "Cancellations";

    /// <summary>How long after paying a customer may cancel an order and get the full refund.</summary>
    public TimeSpan Window { get; init; } = TimeSpan.FromHours(2);
}
