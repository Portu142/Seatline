using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Seatline.Api.Catalog;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class SweeperTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sweeper_deletes_only_expired_holds()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
        var users = await TestUsers.CreateCustomersAsync(factory, 3);
        var now = DateTimeOffset.UtcNow;

        SeatReservation Row(int user, string row, int number, ReservationStatus status, DateTimeOffset? expiresAt) => new()
        {
            Id = Guid.NewGuid(),
            ScreeningId = screening.Id,
            SeatId = HallLayout.SeatId(row, number),
            UserId = users[user].UserId,
            HoldId = Guid.NewGuid(),
            Status = status,
            ExpiresAt = expiresAt,
            CreatedAt = now,
        };

        var expired = Row(0, "H", 1, ReservationStatus.Held, now.AddMinutes(-1));
        var live = Row(1, "H", 2, ReservationStatus.Held, now.AddMinutes(5));
        var sold = Row(2, "H", 3, ReservationStatus.Sold, null);
        await factory.WithDbAsync(async db =>
        {
            db.SeatReservations.AddRange(expired, live, sold);
            await db.SaveChangesAsync(Ct);
        });
        var sweeper = factory.Services.GetServices<IHostedService>().OfType<ExpiredHoldsSweeper>().Single();

        var removed = await sweeper.SweepOnceAsync(Ct);

        Assert.True(removed >= 1);
        var remaining = await factory.WithDbAsync(db => db.SeatReservations
            .Where(r => r.ScreeningId == screening.Id)
            .Select(r => r.Id)
            .ToListAsync(Ct));
        Assert.Equal(new[] { live.Id, sold.Id }.Order(), remaining.Order());
        Assert.DoesNotContain(expired.Id, remaining);
    }
}
