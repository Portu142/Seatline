namespace Seatline.Api.Reservations;

/// <summary>
/// Tells watchers of a screening's seat map which seats changed state. Called only after the change has
/// committed; callers treat failures as non-fatal (a client that misses a message re-fetches the map).
/// </summary>
public interface ISeatChangeNotifier
{
    Task NotifyAsync(Guid screeningId, IReadOnlyList<SeatStateChange> changes, CancellationToken ct);
}

/// <summary>Discards every change. Used until the live seat map hub exists.</summary>
public sealed class NullSeatChangeNotifier : ISeatChangeNotifier
{
    public Task NotifyAsync(Guid screeningId, IReadOnlyList<SeatStateChange> changes, CancellationToken ct) =>
        Task.CompletedTask;
}
