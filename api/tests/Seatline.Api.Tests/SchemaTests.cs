using Microsoft.EntityFrameworkCore;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class SchemaTests(SeatlineApiFactory factory)
{
    private static Movie NewMovie() => new()
    {
        Id = Guid.NewGuid(),
        Title = "Schema Test " + Guid.NewGuid().ToString("N")[..8],
        Synopsis = "Synopsis",
        DurationMinutes = 100,
        AgeRating = "PG",
        CreatedAt = DateTimeOffset.UtcNow,
    };

    private static Screening NewScreening(Guid movieId, DateTimeOffset startsAt, ScreeningStatus status = ScreeningStatus.Scheduled) => new()
    {
        Id = Guid.NewGuid(),
        MovieId = movieId,
        AuditoriumId = HallLayout.AuditoriumId,
        StartsAt = startsAt,
        EndsAt = startsAt.AddHours(2),
        Price = 9.50m,
        Status = status,
        CreatedAt = DateTimeOffset.UtcNow,
    };

    [Fact]
    public async Task Hall_has_200_seats_with_four_accessible()
    {
        var seats = await factory.WithDbAsync(db =>
            db.Seats.Where(s => s.AuditoriumId == HallLayout.AuditoriumId).ToListAsync(TestContext.Current.CancellationToken));

        Assert.Equal(200, seats.Count);
        var accessible = seats.Where(s => s.Kind == SeatKind.Accessible).Select(s => s.Row + s.Number).Order().ToArray();
        Assert.Equal(new[] { "J1", "J19", "J2", "J20" }, accessible);
    }

    [Fact]
    public async Task Database_rejects_two_reservations_for_the_same_seat_and_screening()
    {
        var ct = TestContext.Current.CancellationToken;
        var user = await factory.WithDbAsync(db => db.Users.FirstAsync(ct));
        var movie = NewMovie();
        var screening = NewScreening(movie.Id, factory.NextSlot());
        await factory.WithDbAsync(async db =>
        {
            db.Movies.Add(movie);
            db.Screenings.Add(screening);
            await db.SaveChangesAsync(ct);
        });

        SeatReservation Reservation() => new()
        {
            Id = Guid.NewGuid(),
            ScreeningId = screening.Id,
            SeatId = HallLayout.SeatId("A", 1),
            UserId = user.Id,
            HoldId = Guid.NewGuid(),
            Status = ReservationStatus.Held,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
            CreatedAt = DateTimeOffset.UtcNow,
        };

        await factory.WithDbAsync(async db =>
        {
            db.SeatReservations.Add(Reservation());
            await db.SaveChangesAsync(ct);
        });

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => factory.WithDbAsync(async db =>
        {
            db.SeatReservations.Add(Reservation());
            await db.SaveChangesAsync(ct);
        }));
        Assert.True(PostgresErrors.IsUniqueViolation(ex));
    }

    [Fact]
    public async Task Database_rejects_overlapping_scheduled_screenings()
    {
        var ct = TestContext.Current.CancellationToken;
        var movie = NewMovie();
        var start = factory.NextSlot();
        await factory.WithDbAsync(async db =>
        {
            db.Movies.Add(movie);
            db.Screenings.Add(NewScreening(movie.Id, start));
            await db.SaveChangesAsync(ct);
        });

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => factory.WithDbAsync(async db =>
        {
            db.Screenings.Add(NewScreening(movie.Id, start.AddHours(1)));
            await db.SaveChangesAsync(ct);
        }));
        Assert.True(PostgresErrors.IsExclusionViolation(ex));
    }

    [Fact]
    public async Task Cancelled_screenings_do_not_block_the_slot()
    {
        var ct = TestContext.Current.CancellationToken;
        var movie = NewMovie();
        var start = factory.NextSlot();
        await factory.WithDbAsync(async db =>
        {
            db.Movies.Add(movie);
            db.Screenings.Add(NewScreening(movie.Id, start, ScreeningStatus.Cancelled));
            db.Screenings.Add(NewScreening(movie.Id, start));
            await db.SaveChangesAsync(ct);
        });
    }
}
