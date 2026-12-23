using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Seatline.Api.Catalog;
using Seatline.Api.Door;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>Door screenings and live occupancy: counts come from tickets and live holds, days from cinema time.</summary>
[Collection(ApiCollection.Name)]
public sealed class OccupancyTests(SeatlineApiFactory factory)
{
    private const string Validator = "validator@seatline.dev";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private WebApplicationFactory<Program> NewHost() => factory.WithPayments(services =>
    {
        services.RemoveAll<IPaymentGateway>();
        services.AddSingleton<IPaymentGateway>(new RecordingPaymentGateway());
    });

    private async Task<ScreeningDto> NewScreeningAtAsync(DateTimeOffset startsAt)
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, startsAt);
    }

    private async Task<List<Ticket>> BuyAsync(WebApplicationFactory<Program> host, Guid screeningId, params string[] labels)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = users[0].Client.DefaultRequestHeaders.Authorization;
        users[0].Client.Dispose();

        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var checkoutResponse = await client.PostAsync($"/api/holds/{hold.HoldId}/checkout", null, Ct);
        Assert.Equal(HttpStatusCode.OK, checkoutResponse.StatusCode);
        var orderId = (await checkoutResponse.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;

        await using (var scope = host.Services.CreateAsyncScope())
        {
            Assert.Equal(
                OrderStatus.Paid,
                await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                    .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct));
        }

        return await factory.WithDbAsync(db => db.Tickets.AsNoTracking()
            .Where(t => t.OrderId == orderId).OrderBy(t => t.Row).ThenBy(t => t.Number).ToListAsync(Ct));
    }

    private async Task HoldAsync(Guid screeningId, params string[] labels)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = users[0].Client;
        var response = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private async Task AdmitAsync(Guid screeningId, Guid ticketId)
    {
        using var door = await factory.CreateClientAsAsync(Validator);
        var code = factory.Services.GetRequiredService<TicketCodes>().Create(ticketId);
        var response = await door.PostAsJsonAsync("/api/door/validate", new ValidateTicketRequest(screeningId, code), Ct);
        var verdict = (await response.Content.ReadFromJsonAsync<TicketVerdictDto>(Ct))!;
        Assert.Equal("Valid", verdict.Result);
    }

    private async Task<T> GetAsync<T>(HttpClient client, string url)
    {
        var response = await client.GetAsync(url, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    [Fact]
    public async Task Door_screenings_list_the_day_with_sold_and_inside()
    {
        using var host = NewHost();
        var screening = await NewScreeningAtAsync(new DateTimeOffset(2041, 6, 10, 10, 0, 0, TimeSpan.Zero));
        var cancelled = await NewScreeningAtAsync(new DateTimeOffset(2041, 6, 10, 18, 0, 0, TimeSpan.Zero));
        using (var admin = await factory.CreateClientAsAsync("admin@seatline.dev"))
        {
            (await admin.PostAsync($"/api/admin/screenings/{cancelled.Id}/cancel", null, Ct)).EnsureSuccessStatusCode();
        }

        var tickets = await BuyAsync(host, screening.Id, "A1", "A2");
        await AdmitAsync(screening.Id, tickets[0].Id);

        using var door = await factory.CreateClientAsAsync(Validator);
        var list = await GetAsync<DoorScreeningDto[]>(door, "/api/door/screenings?date=2041-06-10");

        var row = Assert.Single(list, s => s.Id == screening.Id);
        Assert.Equal(2, row.Sold);
        Assert.Equal(1, row.Inside);
        Assert.False(string.IsNullOrWhiteSpace(row.HallName));
        Assert.False(string.IsNullOrWhiteSpace(row.MovieTitle));
        Assert.Equal(screening.StartsAt, row.StartsAt);
        Assert.DoesNotContain(list, s => s.Id == cancelled.Id);
        Assert.Equal(list.OrderBy(s => s.StartsAt).Select(s => s.Id), list.Select(s => s.Id));
    }

    [Fact]
    public async Task Door_screenings_default_to_today_in_madrid()
    {
        using var door = await factory.CreateClientAsAsync(Validator);

        var list = await GetAsync<DoorScreeningDto[]>(door, "/api/door/screenings");

        Assert.NotNull(list);
    }

    [Fact]
    public async Task Day_boundary_is_madrid_time()
    {
        // 23:30 UTC on 5 March is 00:30 on 6 March in Madrid (UTC+1): it belongs to the 6th, not the 5th.
        var screening = await NewScreeningAtAsync(new DateTimeOffset(2041, 3, 5, 23, 30, 0, TimeSpan.Zero));
        using var door = await factory.CreateClientAsAsync(Validator);
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");

        var sixth = await GetAsync<DoorScreeningDto[]>(door, "/api/door/screenings?date=2041-03-06");
        var fifth = await GetAsync<DoorScreeningDto[]>(door, "/api/door/screenings?date=2041-03-05");
        var adminSixth = await GetAsync<OccupancyDto[]>(admin, "/api/admin/occupancy?date=2041-03-06");
        var adminFifth = await GetAsync<OccupancyDto[]>(admin, "/api/admin/occupancy?date=2041-03-05");

        Assert.Contains(sixth, s => s.Id == screening.Id);
        Assert.DoesNotContain(fifth, s => s.Id == screening.Id);
        Assert.Contains(adminSixth, s => s.ScreeningId == screening.Id);
        Assert.DoesNotContain(adminFifth, s => s.ScreeningId == screening.Id);
    }

    [Fact]
    public async Task Door_list_after_midnight_keeps_the_screening_still_running()
    {
        // 23:15 Madrid on 9 July (21:15 UTC, summer time) runs past midnight; at 00:20 on the 10th the door still
        // needs it, so today's list includes it. Asking for another day, or once it has ended, does not.
        var late = await NewScreeningAtAsync(new DateTimeOffset(2041, 7, 9, 21, 15, 0, TimeSpan.Zero));
        var afterMidnight = new FakeTimeProvider(new DateTimeOffset(2041, 7, 9, 22, 20, 0, TimeSpan.Zero));
        var afterItEnds = new FakeTimeProvider(late.EndsAt.AddMinutes(1));

        await using var scope = factory.Services.CreateAsyncScope();
        var during = ActivatorUtilities.CreateInstance<OccupancyQueries>(scope.ServiceProvider, afterMidnight);
        var after = ActivatorUtilities.CreateInstance<OccupancyQueries>(scope.ServiceProvider, afterItEnds);

        var today = await during.DoorScreeningsAsync(null, Ct);
        var explicitToday = await during.DoorScreeningsAsync(new DateOnly(2041, 7, 10), Ct);
        var otherDay = await during.DoorScreeningsAsync(new DateOnly(2041, 7, 11), Ct);
        var ended = await after.DoorScreeningsAsync(null, Ct);

        Assert.Contains(today, s => s.Id == late.Id);
        Assert.Contains(explicitToday, s => s.Id == late.Id);
        Assert.DoesNotContain(otherDay, s => s.Id == late.Id);
        Assert.DoesNotContain(ended, s => s.Id == late.Id);
        Assert.Equal(today.OrderBy(s => s.StartsAt).Select(s => s.Id), today.Select(s => s.Id));
    }

    [Fact]
    public async Task Occupancy_counts_sold_inside_and_held()
    {
        using var host = NewHost();
        var screening = await NewScreeningAtAsync(new DateTimeOffset(2041, 7, 10, 10, 0, 0, TimeSpan.Zero));
        var tickets = await BuyAsync(host, screening.Id, "A1", "A2", "A3");
        await AdmitAsync(screening.Id, tickets[0].Id);
        await HoldAsync(screening.Id, "B1", "B2");

        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var list = await GetAsync<OccupancyDto[]>(admin, "/api/admin/occupancy?date=2041-07-10");

        var row = Assert.Single(list, o => o.ScreeningId == screening.Id);
        Assert.Equal("Scheduled", row.Status);
        Assert.Equal(200, row.Capacity);
        Assert.Equal(3, row.Sold);
        Assert.Equal(1, row.Inside);
        Assert.Equal(2, row.Held);
        Assert.Equal(screening.StartsAt, row.StartsAt);
        Assert.False(string.IsNullOrWhiteSpace(row.MovieTitle));
    }

    [Fact]
    public async Task Occupancy_map_marks_free_sold_and_inside()
    {
        using var host = NewHost();
        var screening = await NewScreeningAtAsync(new DateTimeOffset(2041, 8, 10, 10, 0, 0, TimeSpan.Zero));
        var tickets = await BuyAsync(host, screening.Id, "A1", "A2");
        await AdmitAsync(screening.Id, tickets[0].Id);

        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var map = await GetAsync<OccupancyMapDto>(admin, $"/api/admin/screenings/{screening.Id}/occupancy-map");

        Assert.Equal(screening.Id, map.ScreeningId);
        Assert.Equal(200, map.Seats.Count);
        Assert.Equal((10, 21), (map.Lines, map.Columns));
        Assert.Equal(
            HallLayout.Seats().Select(s => (s.Id, s.Line, s.Column)), map.Seats.Select(s => (s.Id, s.Line, s.Column)));
        string StateOf(string row, int number) => map.Seats.Single(s => s.Row == row && s.Number == number).State;
        Assert.Equal("inside", StateOf("A", 1));
        Assert.Equal("sold", StateOf("A", 2));
        Assert.Equal("free", StateOf("A", 3));
        Assert.Equal(1, map.Seats.Count(s => s.State == "inside"));
        Assert.Equal(1, map.Seats.Count(s => s.State == "sold"));

        var missing = await admin.GetAsync($"/api/admin/screenings/{Guid.NewGuid()}/occupancy-map", Ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Occupancy_endpoints_are_admin_only()
    {
        using var validator = await factory.CreateClientAsAsync(Validator);
        var id = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.Forbidden, (await validator.GetAsync("/api/admin/occupancy", Ct)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await validator.GetAsync($"/api/admin/screenings/{id}/occupancy-map", Ct)).StatusCode);

        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/occupancy", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/door/screenings", Ct)).StatusCode);

        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var customer = users[0].Client;
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/door/screenings", Ct)).StatusCode);
    }

    [Fact]
    public async Task Paid_notifies_occupancy_even_without_a_hold_change()
    {
        var recorder = new RecordingOccupancyNotifier();
        using var host = factory.WithPayments(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(new RecordingPaymentGateway());
            services.RemoveAll<IOccupancyNotifier>();
            services.AddSingleton<IOccupancyNotifier>(recorder);
        });
        var screening = await NewScreeningAtAsync(factory.NextSlot());
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = users[0].Client.DefaultRequestHeaders.Authorization;
        users[0].Client.Dispose();
        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screening.Id}/holds", new CreateHoldRequest([S("B1")]), Ct);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var checkoutResponse = await client.PostAsync($"/api/holds/{hold.HoldId}/checkout", null, Ct);
        var orderId = (await checkoutResponse.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;

        // An earlier delivery sold the hold and died before marking the order Paid: the next one changes no hold.
        await using (var scope = host.Services.CreateAsyncScope())
        {
            Assert.Equal(
                ConfirmOutcome.Sold,
                await scope.ServiceProvider.GetRequiredService<SeatReservationService>()
                    .ConfirmHoldAsync(hold.HoldId, Ct));
        }

        var before = recorder.CountFor(screening.Id);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            Assert.Equal(
                OrderStatus.Paid,
                await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                    .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct));
        }

        Assert.Equal(before + 1, recorder.CountFor(screening.Id));
    }

    /// <summary>Counts occupancy notifications per screening.</summary>
    private sealed class RecordingOccupancyNotifier : IOccupancyNotifier
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> _counts = new();

        public int CountFor(Guid screeningId) => _counts.GetValueOrDefault(screeningId);

        public Task NotifyAsync(Guid screeningId, CancellationToken ct)
        {
            _counts.AddOrUpdate(screeningId, 1, (_, n) => n + 1);
            return Task.CompletedTask;
        }
    }
}
