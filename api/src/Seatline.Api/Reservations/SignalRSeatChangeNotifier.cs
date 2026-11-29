using Microsoft.AspNetCore.SignalR;

namespace Seatline.Api.Reservations;

/// <summary>Pushes seat changes to every client watching the screening.</summary>
public sealed class SignalRSeatChangeNotifier(IHubContext<SeatsHub> hub) : ISeatChangeNotifier
{
    public Task NotifyAsync(Guid screeningId, IReadOnlyList<SeatStateChange> changes, CancellationToken ct) =>
        hub.Clients.Group(SeatsHub.GroupName(screeningId)).SendAsync(
            SeatsHub.SeatsChangedMessage, new { screeningId, seats = changes }, ct);
}
