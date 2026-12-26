using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Reservations;
using Seatline.Api.Tickets;

namespace Seatline.Api.Door;

/// <summary>
/// Door and box office views of a screening's attendance: <c>sold</c> = Valid + Used tickets, <c>inside</c> = Used
/// tickets, <c>held</c> = live holds. Counts are grouped over the day's screenings, never per screening.
/// </summary>
public sealed class OccupancyQueries(
    AppDbContext db, TimeProvider clock, IOptions<ScreeningOptions> options, RequestLanguage language)
{
    public const string Free = "free";
    public const string Sold = "sold";
    public const string Inside = "inside";

    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone);

    /// <summary>A screening of a day, before its tickets are counted.</summary>
    public sealed record DayScreening(
        Guid Id,
        string MovieTitle,
        DateTimeOffset StartsAt,
        DateTimeOffset EndsAt,
        ScreeningStatus Status,
        string HallName,
        int Capacity);

    private sealed record TicketCounts(Guid ScreeningId, int Sold, int Inside);

    private sealed record HeldCounts(Guid ScreeningId, int Held);

    /// <summary>
    /// Scheduled screenings starting on the day (default today) in cinema time, soonest first. For today it also keeps
    /// a screening that started before midnight and is still running, so the door can admit latecomers after 00:00.
    /// </summary>
    public async Task<IReadOnlyList<DoorScreeningDto>> DoorScreeningsAsync(DateOnly? date, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var screenings = await DoorDayAsync(date ?? DayOf(now), now, scheduledOnly: true, ct);
        var tickets = await TicketCountsAsync(screenings, ct);
        return [.. screenings.Select(s =>
        {
            tickets.TryGetValue(s.Id, out var counts);
            return ToDoorScreening(s, counts?.Sold ?? 0, counts?.Inside ?? 0);
        })];
    }

    /// <summary>The cinema's calendar day at <paramref name="now"/>.</summary>
    public DateOnly DayOf(DateTimeOffset now) => CinemaDays.Today(now, _zone);

    /// <summary>The screenings the door has on <paramref name="day"/>: its own and, if it is today, any still running.</summary>
    public Task<List<DayScreening>> DoorDayAsync(
        DateOnly day, DateTimeOffset now, bool scheduledOnly, CancellationToken ct) =>
        DayAsync(day, now, scheduledOnly, ct, includeStillRunning: true);

    public DoorScreeningDto ToDoorScreening(DayScreening s, int sold, int inside) => new(
        s.Id,
        s.MovieTitle,
        s.StartsAt,
        s.EndsAt,
        s.StartsAt.AddMinutes(-options.Value.DoorOpensMinutesBefore),
        s.HallName,
        sold,
        inside,
        s.Status == ScreeningStatus.Cancelled);

    /// <summary>Every screening (cancelled included) starting on the day with capacity, sold, inside and held.</summary>
    public async Task<IReadOnlyList<OccupancyDto>> DayOccupancyAsync(DateOnly? date, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var screenings = await DayAsync(date ?? DayOf(now), now, scheduledOnly: false, ct);
        var tickets = await TicketCountsAsync(screenings, ct);
        var held = await HeldCountsAsync(screenings, ct);
        return [.. screenings.Select(s =>
        {
            tickets.TryGetValue(s.Id, out var counts);
            return new OccupancyDto(
                s.Id,
                s.MovieTitle,
                s.StartsAt,
                s.EndsAt,
                s.Status.ToString(),
                s.HallName,
                s.Capacity,
                counts?.Sold ?? 0,
                counts?.Inside ?? 0,
                held.GetValueOrDefault(s.Id));
        })];
    }

    /// <summary>The hall's seats as free, sold (ticket not yet scanned) or inside (scanned). Null for an unknown screening.</summary>
    public async Task<OccupancyMapDto?> MapAsync(Guid screeningId, CancellationToken ct)
    {
        var hall = await db.Screenings.AsNoTracking()
            .Where(s => s.Id == screeningId)
            .Join(db.Auditoriums, s => s.AuditoriumId, a => a.Id, (s, a) => new { a.Id, a.Lines, a.Columns })
            .FirstOrDefaultAsync(ct);
        if (hall is null)
        {
            return null;
        }

        var seats = await db.Seats.AsNoTracking()
            .Where(s => s.AuditoriumId == hall.Id)
            .OrderBy(s => s.Row).ThenBy(s => s.Number)
            .ToListAsync(ct);
        var ticketStatus = await db.Tickets.AsNoTracking()
            .Where(t => t.ScreeningId == screeningId && t.Status != TicketStatus.Cancelled)
            .Select(t => new { t.SeatId, t.Status })
            .ToDictionaryAsync(t => t.SeatId, t => t.Status, ct);

        var states = seats.Select(seat => new OccupancySeatDto(
            seat.Id,
            seat.Row,
            seat.Number,
            seat.Line,
            seat.Column,
            seat.Kind.ToString(),
            !ticketStatus.TryGetValue(seat.Id, out var status) ? Free : status == TicketStatus.Used ? Inside : Sold));
        return new OccupancyMapDto(screeningId, hall.Lines, hall.Columns, [.. states]);
    }

    private async Task<List<DayScreening>> DayAsync(
        DateOnly day, DateTimeOffset now, bool scheduledOnly, CancellationToken ct, bool includeStillRunning = false)
    {
        var (from, to) = CinemaDays.Range(day, _zone);
        // Only today can have a screening that began yesterday and has not ended yet.
        var runningSince = includeStillRunning && day == DayOf(now);
        var spanish = language.Spanish;

        return await db.Screenings.AsNoTracking()
            .Where(s => ((s.StartsAt >= from && s.StartsAt < to) || (runningSince && s.StartsAt < from && s.EndsAt > now))
                && (!scheduledOnly || s.Status == ScreeningStatus.Scheduled))
            .OrderBy(s => s.StartsAt)
            .Join(
                db.Auditoriums,
                s => s.AuditoriumId,
                a => a.Id,
                (s, a) => new DayScreening(
                    s.Id, spanish ? s.Movie.TitleEs ?? s.Movie.Title : s.Movie.Title, s.StartsAt, s.EndsAt, s.Status, a.Name, a.Capacity))
            .ToListAsync(ct);
    }

    private async Task<Dictionary<Guid, TicketCounts>> TicketCountsAsync(
        IReadOnlyList<DayScreening> screenings, CancellationToken ct)
    {
        var ids = screenings.Select(s => s.Id).ToList();
        return await db.Tickets.AsNoTracking()
            .Where(t => ids.Contains(t.ScreeningId) && t.Status != TicketStatus.Cancelled)
            .GroupBy(t => t.ScreeningId)
            .Select(g => new TicketCounts(g.Key, g.Count(), g.Count(t => t.Status == TicketStatus.Used)))
            .ToDictionaryAsync(c => c.ScreeningId, ct);
    }

    private async Task<Dictionary<Guid, int>> HeldCountsAsync(IReadOnlyList<DayScreening> screenings, CancellationToken ct)
    {
        var ids = screenings.Select(s => s.Id).ToList();
        var now = clock.GetUtcNow();
        return await db.SeatReservations.AsNoTracking()
            .Where(r => ids.Contains(r.ScreeningId) && r.Status == ReservationStatus.Held && r.ExpiresAt > now)
            .GroupBy(r => r.ScreeningId)
            .Select(g => new HeldCounts(g.Key, g.Count()))
            .ToDictionaryAsync(c => c.ScreeningId, c => c.Held, ct);
    }
}
