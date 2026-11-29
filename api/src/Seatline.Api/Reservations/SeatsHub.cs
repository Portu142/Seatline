using Microsoft.AspNetCore.SignalR;

namespace Seatline.Api.Reservations;

/// <summary>
/// Anonymous hub behind the live seat map: a client watches one screening at a time (or several) and receives
/// <see cref="SeatsHub.SeatsChangedMessage"/> whenever seats of it change state. The hub only manages groups;
/// the server pushes through <see cref="SignalRSeatChangeNotifier"/>.
/// </summary>
public sealed class SeatsHub : Hub
{
    public const string Route = "/hubs/seats";
    public const string SeatsChangedMessage = "SeatsChanged";

    public static string GroupName(Guid screeningId) => $"screening:{screeningId}";

    public Task Watch(Guid screeningId) => Groups.AddToGroupAsync(Context.ConnectionId, GroupName(screeningId));

    public Task Unwatch(Guid screeningId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(screeningId));
}
