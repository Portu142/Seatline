using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Seatline.Api.Catalog;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class SeatsHubTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record SeatsChanged(Guid ScreeningId, IReadOnlyList<SeatStateChange> Seats);

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private async Task<ScreeningDto> NewScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot(), 8.50m);
    }

    private async Task<(HubConnection Connection, BlockingCollectionOfMessages Messages)> WatchAsync(Guid screeningId)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/seats"), options =>
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
            })
            .Build();
        var messages = new BlockingCollectionOfMessages();
        connection.On<SeatsChanged>("SeatsChanged", messages.Add);
        await connection.StartAsync(Ct);
        await connection.InvokeAsync("Watch", screeningId, Ct);
        return (connection, messages);
    }

    private sealed class BlockingCollectionOfMessages
    {
        private readonly BlockingCollection<SeatsChanged> _items = new();

        public void Add(SeatsChanged message) => _items.Add(message);

        public SeatsChanged? Next(TimeSpan timeout) => _items.TryTake(out var item, (int)timeout.TotalMilliseconds, Ct) ? item : null;
    }

    private static async Task<HoldDto> HoldOkAsync(HttpClient client, Guid screeningId, params string[] labels)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
    }

    [Fact]
    public async Task Watcher_receives_held_then_available_after_hold_and_release()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        var (connection, messages) = await WatchAsync(screening.Id);
        await using var _ = connection;

        var hold = await HoldOkAsync(users[0].Client, screening.Id, "A1", "A2");
        var held = messages.Next(TimeSpan.FromSeconds(10));
        Assert.NotNull(held);
        Assert.Equal(screening.Id, held.ScreeningId);
        Assert.Equal(
            new[] { (S("A1"), "held"), (S("A2"), "held") }.OrderBy(x => x.Item1),
            held.Seats.Select(s => (s.Id, s.State)).OrderBy(x => x.Id));

        var release = await users[0].Client.DeleteAsync($"/api/holds/{hold.HoldId}", Ct);
        Assert.True(release.IsSuccessStatusCode);
        var released = messages.Next(TimeSpan.FromSeconds(10));
        Assert.NotNull(released);
        Assert.All(released.Seats, s => Assert.Equal("available", s.State));
        Assert.Equal(2, released.Seats.Count);
    }

    [Fact]
    public async Task Watcher_receives_sold_after_a_payment()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        var hold = await HoldOkAsync(users[0].Client, screening.Id, "B1");
        var (connection, messages) = await WatchAsync(screening.Id);
        await using var _ = connection;

        var checkout = await users[0].Client.PostAsync($"/api/holds/{hold.HoldId}/checkout", null, Ct);
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        var order = (await checkout.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!;
        var pay = await users[0].Client.PostAsync($"/api/payments/simulated/{order.OrderId}/pay", null, Ct);
        Assert.True(pay.IsSuccessStatusCode);

        var sold = messages.Next(TimeSpan.FromSeconds(10));
        Assert.NotNull(sold);
        var seat = Assert.Single(sold.Seats);
        Assert.Equal((S("B1"), "sold"), (seat.Id, seat.State));
    }

    [Fact]
    public async Task Watcher_of_another_screening_receives_nothing()
    {
        var watched = await NewScreeningAsync();
        var other = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        var (connection, messages) = await WatchAsync(watched.Id);
        await using var _ = connection;

        await HoldOkAsync(users[0].Client, other.Id, "C1");

        Assert.Null(messages.Next(TimeSpan.FromSeconds(2)));
    }
}
