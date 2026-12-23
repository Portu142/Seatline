using Microsoft.EntityFrameworkCore;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Payments;
using Seatline.Api.Tickets;

namespace Seatline.Api.Sales;

/// <summary>A Scheduled screening with its film (in the request language) and the hall's stored name and seat count.</summary>
public sealed record SaleScreening(Guid Id, Guid MovieId, string MovieTitle, DateTimeOffset StartsAt, string HallName, int Capacity);

/// <summary>What a screening sold: Valid and Used tickets of Paid orders, and the part sold at the counter.</summary>
public sealed record SoldCount(Guid ScreeningId, int Sold, decimal Revenue, int CounterSold, decimal CounterRevenue);

/// <summary>
/// The one sale rule behind the box office day, the overview and the seat map: a sale is a ticket that is not
/// Cancelled, of a Paid order, of a Scheduled screening; revenue is what the tickets were paid; counter means the
/// order's provider.
/// </summary>
public static class SaleRows
{
    /// <summary>Scheduled screenings starting in [<paramref name="from"/>, <paramref name="to"/>).</summary>
    public static IQueryable<Screening> ScheduledBetween(AppDbContext db, DateTimeOffset from, DateTimeOffset to) =>
        db.Screenings.AsNoTracking()
            .Where(s => s.StartsAt >= from && s.StartsAt < to && s.Status == ScreeningStatus.Scheduled);

    /// <summary>The screenings of <see cref="ScheduledBetween"/> with their film and hall, soonest first.</summary>
    public static IQueryable<SaleScreening> ScreeningsBetween(
        AppDbContext db, DateTimeOffset from, DateTimeOffset to, bool spanish) =>
        ScheduledBetween(db, from, to)
            .OrderBy(s => s.StartsAt)
            .Join(
                db.Auditoriums,
                s => s.AuditoriumId,
                a => a.Id,
                (s, a) => new SaleScreening(
                    s.Id,
                    s.MovieId,
                    spanish ? s.Movie.TitleEs ?? s.Movie.Title : s.Movie.Title,
                    s.StartsAt,
                    a.Name,
                    a.Capacity));

    /// <summary>The sale figures of each given screening that sold anything.</summary>
    public static Task<Dictionary<Guid, SoldCount>> SoldByScreeningAsync(
        AppDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var wanted = ids.ToList();
        return SoldTickets(db)
            .Where(t => wanted.Contains(t.ScreeningId))
            .GroupBy(t => t.ScreeningId)
            .Select(g => new SoldCount(
                g.Key,
                g.Count(),
                g.Sum(t => t.PaidPrice),
                g.Count(t => t.Counter),
                g.Where(t => t.Counter).Sum(t => t.PaidPrice)))
            .ToDictionaryAsync(c => c.ScreeningId, ct);
    }

    /// <summary>In how many of the given screenings each seat was sold; a seat never sold is absent.</summary>
    public static Task<Dictionary<Guid, int>> SoldBySeatAsync(
        AppDbContext db, IQueryable<Screening> screenings, CancellationToken ct) =>
        SoldTickets(db)
            .Join(screenings, t => t.ScreeningId, s => s.Id, (t, s) => t.SeatId)
            .GroupBy(seatId => seatId)
            .Select(g => new { SeatId = g.Key, Sold = g.Count() })
            .ToDictionaryAsync(c => c.SeatId, c => c.Sold, ct);

    private static IQueryable<SoldTicket> SoldTickets(AppDbContext db) =>
        db.Tickets.AsNoTracking()
            .Where(t => t.Status != TicketStatus.Cancelled)
            .Join(
                db.Orders.Where(o => o.Status == OrderStatus.Paid),
                t => t.OrderId,
                o => o.Id,
                (t, o) => new SoldTicket
                {
                    ScreeningId = t.ScreeningId,
                    SeatId = t.SeatId,
                    PaidPrice = t.PaidPrice,
                    Counter = o.Provider == PaymentProviders.Counter,
                });

    /// <summary>A ticket that is not Cancelled, of a Paid order; its screening's status is the caller's filter.</summary>
    private sealed record SoldTicket
    {
        public Guid ScreeningId { get; init; }

        public Guid SeatId { get; init; }

        public decimal PaidPrice { get; init; }

        public bool Counter { get; init; }
    }
}
