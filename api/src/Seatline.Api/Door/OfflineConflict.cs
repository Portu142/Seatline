namespace Seatline.Api.Door;

/// <summary>
/// An admission made at the door without a connection that turned out to be wrong when the server received it. Its key
/// is the id of the scan, so receiving the same scan again finds it instead of adding another. The ticket stays as it was.
/// </summary>
public sealed class OfflineConflict
{
    /// <summary>The scan, as identified by the phone.</summary>
    public Guid Id { get; set; }

    public Guid TicketId { get; set; }

    /// <summary>The screening the door was admitting.</summary>
    public Guid ScreeningId { get; set; }

    /// <summary>One of <see cref="OfflineConflictKinds"/>.</summary>
    public string Kind { get; set; } = "";

    public DateTimeOffset ScannedAt { get; set; }

    /// <summary>Who scanned it, as the phone named them.</summary>
    public string ScannedBy { get; set; } = "";

    /// <summary>The signed-in account that sent it, which may be somebody else.</summary>
    public Guid SentByUserId { get; set; }

    public DateTimeOffset ReceivedAt { get; set; }
}

public static class OfflineConflictKinds
{
    /// <summary>The ticket had already been used by another scan.</summary>
    public const string Repeated = "repeated";

    /// <summary>The ticket or its screening was cancelled.</summary>
    public const string Cancelled = "cancelled";
}
