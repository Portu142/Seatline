using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Seatline.Api.Auth;

namespace Seatline.Api.Reservations;

/// <summary>
/// Hub behind the live seat map and the staff occupancy views. Anyone may watch a screening's seats and receives
/// <see cref="SeatsHub.SeatsChangedMessage"/> whenever seats of it change state. Staff (policy
/// <see cref="AuthPolicies.Door"/>) may also watch a screening's occupancy and receive
/// <see cref="SeatsHub.OccupancyChangedMessage"/> whenever its counts change (they re-fetch them); door activity is
/// sent only to that staff group, never to the public one. The hub only manages groups; the server pushes through
/// <see cref="SignalRSeatChangeNotifier"/> and <see cref="Door.SignalROccupancyNotifier"/>.
/// </summary>
public sealed class SeatsHub : Hub
{
    public const string Route = "/hubs/seats";
    public const string SeatsChangedMessage = "SeatsChanged";
    public const string OccupancyChangedMessage = "OccupancyChanged";

    public static string GroupName(Guid screeningId) => $"screening:{screeningId}";

    public static string OccupancyGroupName(Guid screeningId) => $"occupancy:{screeningId}";

    public Task Watch(Guid screeningId) => Groups.AddToGroupAsync(Context.ConnectionId, GroupName(screeningId));

    public Task Unwatch(Guid screeningId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(screeningId));

    [Authorize(Policy = AuthPolicies.Door)]
    public Task WatchOccupancy(Guid screeningId) =>
        Groups.AddToGroupAsync(Context.ConnectionId, OccupancyGroupName(screeningId));

    [Authorize(Policy = AuthPolicies.Door)]
    public Task UnwatchOccupancy(Guid screeningId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, OccupancyGroupName(screeningId));
}
