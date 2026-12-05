using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Seatline.Api.Catalog;
using Seatline.Api.Door;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>Staff live updates: validators watching a screening's occupancy hear every change; the public map never hears the door.</summary>
[Collection(ApiCollection.Name)]
public sealed class OccupancyHubTests(SeatlineApiFactory factory)
{
    private const string Validator = "validator@seatline.dev";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record OccupancyChanged(Guid ScreeningId);

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private async Task<ScreeningDto> NewScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot(), 8.50m);
    }

    private HubConnection Connect(string? token, string path = "/hubs/seats") =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, path), options =>
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                if (token is not null)
                {
                    options.AccessTokenProvider = () => Task.FromResult<string?>(token);
                }
            })
            .Build();

    private async Task<(HubConnection Connection, Inbox Messages)> WatchOccupancyAsync(Guid screeningId)
    {
        var token = (await factory.LoginAsync(Validator)).AccessToken;
        var connection = Connect(token);
        var messages = new Inbox();
        connection.On<OccupancyChanged>("OccupancyChanged", m => messages.Add(m.ScreeningId.ToString()));
        await connection.StartAsync(Ct);
        await connection.InvokeAsync("WatchOccupancy", screeningId, Ct);
        return (connection, messages);
    }

    private sealed class Inbox
    {
        private readonly BlockingCollection<string> _items = new();

        public void Add(string message) => _items.Add(message);

        public string? Next(TimeSpan timeout) =>
            _items.TryTake(out var item, (int)timeout.TotalMilliseconds, Ct) ? item : null;
    }

    /// <summary>A new customer holds, checks out and pays (simulated) on the shared host; returns the order id.</summary>
    private async Task<Guid> BuyAsync(Guid screeningId, params string[] labels)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = users[0].Client;
        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var checkout = await client.PostAsync($"/api/holds/{hold.HoldId}/checkout", null, Ct);
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        var orderId = (await checkout.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;
        var pay = await client.PostAsync($"/api/payments/simulated/{orderId}/pay", null, Ct);
        Assert.True(pay.IsSuccessStatusCode);
        return orderId;
    }

    private Task<Ticket> TicketOfAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Tickets.AsNoTracking().FirstAsync(t => t.OrderId == orderId, Ct));

    private async Task ScanAsync(Guid screeningId, Guid ticketId)
    {
        using var door = await factory.CreateClientAsAsync(Validator);
        var code = factory.Services.GetRequiredService<TicketCodes>().Create(ticketId);
        var response = await door.PostAsJsonAsync("/api/door/validate", new ValidateTicketRequest(screeningId, code), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var verdict = (await response.Content.ReadFromJsonAsync<TicketVerdictDto>(Ct))!;
        Assert.Equal("Valid", verdict.Result);
    }

    [Fact]
    public async Task Validator_watching_occupancy_hears_a_scan()
    {
        var screening = await NewScreeningAsync();
        var ticket = await TicketOfAsync(await BuyAsync(screening.Id, "A1"));
        var (connection, messages) = await WatchOccupancyAsync(screening.Id);
        await using var _ = connection;

        await ScanAsync(screening.Id, ticket.Id);

        Assert.Equal(screening.Id.ToString(), messages.Next(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Validator_watching_occupancy_hears_a_purchase()
    {
        var screening = await NewScreeningAsync();
        var (connection, messages) = await WatchOccupancyAsync(screening.Id);
        await using var _ = connection;

        await BuyAsync(screening.Id, "A2");

        Assert.Equal(screening.Id.ToString(), messages.Next(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Validator_watching_occupancy_hears_an_admin_cancel()
    {
        var screening = await NewScreeningAsync();
        var (connection, messages) = await WatchOccupancyAsync(screening.Id);
        await using var _ = connection;

        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        (await admin.PostAsync($"/api/admin/screenings/{screening.Id}/cancel", null, Ct)).EnsureSuccessStatusCode();

        Assert.Equal(screening.Id.ToString(), messages.Next(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Second_device_hears_the_first_devices_scan()
    {
        var screening = await NewScreeningAsync();
        var ticket = await TicketOfAsync(await BuyAsync(screening.Id, "A3"));
        var (first, firstMessages) = await WatchOccupancyAsync(screening.Id);
        await using var _ = first;
        var (second, secondMessages) = await WatchOccupancyAsync(screening.Id);
        await using var __ = second;

        await ScanAsync(screening.Id, ticket.Id);

        Assert.Equal(screening.Id.ToString(), firstMessages.Next(TimeSpan.FromSeconds(10)));
        Assert.Equal(screening.Id.ToString(), secondMessages.Next(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Anonymous_cannot_watch_occupancy()
    {
        var screening = await NewScreeningAsync();
        await using var connection = Connect(token: null);
        await connection.StartAsync(Ct);

        await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("WatchOccupancy", screening.Id, Ct));
    }

    [Fact]
    public async Task Customer_cannot_watch_occupancy()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        var token = users[0].Client.DefaultRequestHeaders.Authorization!.Parameter;
        users[0].Client.Dispose();
        await using var connection = Connect(token);
        await connection.StartAsync(Ct);

        await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("WatchOccupancy", screening.Id, Ct));
    }

    [Fact]
    public async Task Public_seat_watchers_hear_nothing_from_the_door()
    {
        var screening = await NewScreeningAsync();
        var ticket = await TicketOfAsync(await BuyAsync(screening.Id, "A4"));
        await using var connection = Connect(token: null);
        var messages = new Inbox();
        connection.On<OccupancyChanged>("OccupancyChanged", m => messages.Add("OccupancyChanged"));
        connection.On<object>("SeatsChanged", _ => messages.Add("SeatsChanged"));
        await connection.StartAsync(Ct);
        await connection.InvokeAsync("Watch", screening.Id, Ct);

        await ScanAsync(screening.Id, ticket.Id);

        Assert.Null(messages.Next(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task Hub_accepts_the_token_from_the_query_string()
    {
        var screening = await NewScreeningAsync();
        var token = (await factory.LoginAsync(Validator)).AccessToken;
        await using var connection = Connect(token: null, path: $"/hubs/seats?access_token={Uri.EscapeDataString(token)}");
        await connection.StartAsync(Ct);

        await connection.InvokeAsync("WatchOccupancy", screening.Id, Ct);
    }

    [Fact]
    public async Task Token_in_the_query_string_is_ignored_outside_the_hub()
    {
        var token = (await factory.LoginAsync(Validator)).AccessToken;
        using var client = factory.CreateClient();

        var response = await client.GetAsync(
            $"/api/door/screenings?date=2026-12-04&access_token={Uri.EscapeDataString(token)}", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/door/screenings?date=2026-12-04", Ct)).StatusCode);
    }

    [Fact]
    public async Task Notifier_sends_occupancy_changed_to_staff_watchers()
    {
        var screening = await NewScreeningAsync();
        var (connection, messages) = await WatchOccupancyAsync(screening.Id);
        await using var _ = connection;

        await factory.Services.GetRequiredService<IOccupancyNotifier>().NotifyAsync(screening.Id, Ct);

        Assert.Equal(screening.Id.ToString(), messages.Next(TimeSpan.FromSeconds(10)));
    }
}
