using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Seatline.Api.Catalog;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

/// <summary>The headline proof: however many buyers race, a seat is never sold or held twice.</summary>
[Collection(ApiCollection.Name)]
public sealed class ConcurrencyTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ScreeningDto> NewScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
    }

    private static async Task<(HttpStatusCode Status, HoldDto? Hold)> TryHoldAsync(
        HttpClient client, Guid screeningId, IReadOnlyList<Guid> seatIds)
    {
        using var response = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest(seatIds), Ct);
        var hold = response.StatusCode == HttpStatusCode.Created
            ? await response.Content.ReadFromJsonAsync<HoldDto>(Ct)
            : null;
        return (response.StatusCode, hold);
    }

    [Fact]
    public async Task Fifty_users_racing_for_one_seat_exactly_one_wins()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 50);
        var seat = HallLayout.SeatId("E", 10);
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = users.Select(async user =>
        {
            await barrier.Task;
            return await TryHoldAsync(user.Client, screening.Id, [seat]);
        }).ToList();
        var clock = Stopwatch.StartNew();
        barrier.SetResult();
        var results = await Task.WhenAll(tasks);
        clock.Stop();

        Assert.Equal(1, results.Count(r => r.Status == HttpStatusCode.Created));
        Assert.Equal(49, results.Count(r => r.Status == HttpStatusCode.Conflict));
        var winner = results.Single(r => r.Status == HttpStatusCode.Created).Hold!;
        Assert.Contains(winner.Seats, s => s.Id == seat);
        var rows = await factory.WithDbAsync(db =>
            db.SeatReservations.CountAsync(r => r.ScreeningId == screening.Id && r.SeatId == seat, Ct));
        Assert.Equal(1, rows);
        TestContext.Current.SendDiagnosticMessage($"50 racers finished in {clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Three_hundred_buyers_never_exceed_200_seats()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 300);
        var allSeats = HallLayout.Seats().Select(s => s.Id).ToList();
        Assert.Equal(200, allSeats.Count);
        var random = new Random(42);
        var picks = users
            .Select(_ => (IReadOnlyList<Guid>)[.. allSeats.OrderBy(_ => random.Next()).Take(random.Next(1, 5))])
            .ToList();
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = users.Select(async (user, i) =>
        {
            await barrier.Task;
            return await TryHoldAsync(user.Client, screening.Id, picks[i]);
        }).ToList();
        var clock = Stopwatch.StartNew();
        barrier.SetResult();
        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.Contains(r.Status, new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }));
        var successes = results.Where(r => r.Status == HttpStatusCode.Created).Select(r => r.Hold!).ToList();
        Assert.NotEmpty(successes);

        foreach (var hold in successes)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            Assert.Equal(
                ConfirmOutcome.Sold,
                await scope.ServiceProvider.GetRequiredService<SeatReservationService>().ConfirmHoldAsync(hold.HoldId, Ct));
        }

        clock.Stop();
        var sold = await factory.WithDbAsync(db => db.SeatReservations
            .Where(r => r.ScreeningId == screening.Id && r.Status == ReservationStatus.Sold)
            .Select(r => r.SeatId)
            .ToListAsync(Ct));
        Assert.True(sold.Count <= 200);
        Assert.Equal(sold.Count, sold.Distinct().Count());
        Assert.Equal(successes.Sum(h => h.Seats.Count), sold.Count);
        var total = await factory.WithDbAsync(db =>
            db.SeatReservations.CountAsync(r => r.ScreeningId == screening.Id, Ct));
        Assert.Equal(sold.Count, total);
        TestContext.Current.SendDiagnosticMessage(
            $"300 buyers: {successes.Count} holds won, {sold.Count} seats sold, {clock.ElapsedMilliseconds} ms");
    }
}
