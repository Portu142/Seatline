using Microsoft.AspNetCore.SignalR;
using Seatline.Api.Reservations;

namespace Seatline.Api.Door;

/// <summary>Tells the staff watching a screening's occupancy (and only them) that its counts changed.</summary>
public sealed class SignalROccupancyNotifier(IHubContext<SeatsHub> hub) : IOccupancyNotifier
{
    public Task NotifyAsync(Guid screeningId, CancellationToken ct) =>
        hub.Clients.Group(SeatsHub.OccupancyGroupName(screeningId)).SendAsync(
            SeatsHub.OccupancyChangedMessage, new { screeningId }, ct);
}
