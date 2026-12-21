namespace Seatline.Api.Activity;

/// <summary>
/// One row of the append-only activity log: who did what to which subject. Rows are written in the same transaction
/// as the change they describe and are never updated or deleted.
/// </summary>
public sealed class ActivityEntry
{
    public Guid Id { get; set; }

    public DateTimeOffset At { get; set; }

    /// <summary>The staff user who acted; null when the system did.</summary>
    public Guid? ActorId { get; set; }

    /// <summary>The actor's display name when the action happened; empty for the system.</summary>
    public string ActorName { get; set; } = "";

    /// <summary>One of the <see cref="ActivityActions"/> codes.</summary>
    public string Action { get; set; } = "";

    public Guid? SubjectId { get; set; }

    /// <summary>What the subject was called at the time (title, tariff name, coupon code, order code).</summary>
    public string SubjectLabel { get; set; } = "";

    /// <summary>Action-specific details as camelCase JSON (<c>jsonb</c>).</summary>
    public string Data { get; set; } = "{}";
}
