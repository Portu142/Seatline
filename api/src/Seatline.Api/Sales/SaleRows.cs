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
/// The one sale rule behind the box office day and the overview: a sale is a ticket that is not Cancelled, of a Paid
/// order, of a Scheduled screening; revenue is what the tickets were paid; counter means the order's provider.
/// </summary>
public static class SaleRows
{
    /// <summary>Scheduled screenings starting in [<paramref name="from"/>, <paramref name="to"/>), soonest first.</summary>
    public static IQueryable<SaleScreening> ScreeningsBetween(
        AppDbContext db, DateTimeOffset from, DateTimeOffset to, bool spanish) =>
        db.Screenings.AsNoTracking()
            .Where(s => s.StartsAt >= from && s.StartsAt < to && s.Status == ScreeningStatus.Scheduled)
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
        return db.Tickets.AsNoTracking()
            .Where(t => wanted.Contains(t.ScreeningId) && t.Status != TicketStatus.Cancelled)
            .Join(
                db.Orders.Where(o => o.Status == OrderStatus.Paid),
                t => t.OrderId,
                o => o.Id,
                (t, o) => new { t.ScreeningId, t.PaidPrice, Counter = o.Provider == PaymentProviders.Counter })
            .GroupBy(t => t.ScreeningId)
            .Select(g => new SoldCount(
                g.Key,
                g.Count(),
                g.Sum(t => t.PaidPrice),
                g.Count(t => t.Counter),
                g.Where(t => t.Counter).Sum(t => t.PaidPrice)))
            .ToDictionaryAsync(c => c.ScreeningId, ct);
    }
}
