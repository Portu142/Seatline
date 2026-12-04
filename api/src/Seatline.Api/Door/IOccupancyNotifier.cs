namespace Seatline.Api.Door;

/// <summary>Tells staff watching a screening's occupancy that its counts changed (they re-fetch them).</summary>
public interface IOccupancyNotifier
{
    Task NotifyAsync(Guid screeningId, CancellationToken ct);
}

/// <summary>Sends nothing (for hosts and tests without the staff occupancy channel).</summary>
public sealed class NullOccupancyNotifier : IOccupancyNotifier
{
    public Task NotifyAsync(Guid screeningId, CancellationToken ct) => Task.CompletedTask;
}
