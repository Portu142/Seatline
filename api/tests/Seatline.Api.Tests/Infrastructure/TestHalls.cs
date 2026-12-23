using Microsoft.EntityFrameworkCore;
using Seatline.Api.Catalog;

namespace Seatline.Api.Tests.Infrastructure;

/// <summary>
/// Halls for one test. <see cref="CleanAsync"/> deletes every hall made since <see cref="StartAsync"/>, with its
/// screenings, and puts the others back as active as they were: other tests on the shared database expect Hall 1 alone.
/// </summary>
public sealed class TestHalls(SeatlineApiFactory factory)
{
    public static readonly IReadOnlyList<string> SmallPlan = ["SS_SS", "AS_SS"];

    private Dictionary<Guid, bool> _before = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask StartAsync() =>
        _before = await factory.WithDbAsync(db => db.Auditoriums.ToDictionaryAsync(a => a.Id, a => a.Active, Ct));

    public async ValueTask CleanAsync() => await factory.WithDbAsync(async db =>
    {
        var kept = _before.Keys.ToList();
        await db.SeatReservations.Where(r => !kept.Contains(r.Seat.AuditoriumId)).ExecuteDeleteAsync(CancellationToken.None);
        await db.Screenings.Where(s => !kept.Contains(s.AuditoriumId)).ExecuteDeleteAsync(CancellationToken.None);
        await db.Auditoriums.Where(a => !kept.Contains(a.Id)).ExecuteDeleteAsync(CancellationToken.None);
        foreach (var active in new[] { true, false })
        {
            var ids = _before.Where(h => h.Value == active).Select(h => h.Key).ToList();
            await db.Auditoriums.Where(a => ids.Contains(a.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.Active, active), CancellationToken.None);
        }
    });

    public static Auditorium New(string name, bool active = true)
    {
        Assert.True(HallPlan.TryParse(SmallPlan, out var plan, out var error), error);
        return new Auditorium
        {
            Id = Guid.NewGuid(),
            Name = name,
            Lines = plan.Lines,
            Columns = plan.Columns,
            Capacity = plan.Capacity,
            Active = active,
            Seats =
            [
                .. plan.Seats.Select(s => new Seat
                {
                    Id = Guid.NewGuid(), Row = s.Row, Number = s.Number, Line = s.Line, Column = s.Column, Kind = s.Kind,
                }),
            ],
        };
    }

    public async Task<Guid> AddAsync(string name, bool active = true)
    {
        var hall = New(name, active);
        await factory.WithDbAsync(async db =>
        {
            db.Auditoriums.Add(hall);
            await db.SaveChangesAsync(Ct);
        });
        return hall.Id;
    }

    /// <summary>Leaves these halls as the only active ones.</summary>
    public Task ActivateOnlyAsync(params Guid[] ids) => factory.WithDbAsync(db =>
        db.Auditoriums.ExecuteUpdateAsync(s => s.SetProperty(a => a.Active, a => ids.Contains(a.Id)), Ct));

    /// <summary>Adds halls until the cinema has <paramref name="count"/>.</summary>
    public async Task FillToAsync(int count)
    {
        for (var i = await factory.WithDbAsync(db => db.Auditoriums.CountAsync(Ct)); i < count; i++)
        {
            await AddAsync($"Filler {i}");
        }
    }

    public Task<Guid> AddScreeningAsync(
        Guid hallId, DateTimeOffset startsAt, DateTimeOffset endsAt, ScreeningStatus status = ScreeningStatus.Scheduled) =>
        factory.WithDbAsync(async db =>
        {
            var screening = NewScreening(hallId, startsAt, endsAt, status);
            db.Screenings.Add(screening);
            await db.SaveChangesAsync(Ct);
            return screening.Id;
        });

    /// <summary>A screening of a film of its own.</summary>
    public static Screening NewScreening(
        Guid hallId, DateTimeOffset startsAt, DateTimeOffset endsAt, ScreeningStatus status = ScreeningStatus.Scheduled) =>
        new()
        {
            Id = Guid.NewGuid(),
            Movie = new Movie
            {
                Title = $"Hall film {Guid.NewGuid():N}",
                Synopsis = "Synopsis",
                DurationMinutes = 100,
                AgeRating = "12",
                CreatedAt = DateTimeOffset.UtcNow,
            },
            AuditoriumId = hallId,
            StartsAt = startsAt,
            EndsAt = endsAt,
            Price = 8.50m,
            Status = status,
            CreatedAt = DateTimeOffset.UtcNow,
        };
}
