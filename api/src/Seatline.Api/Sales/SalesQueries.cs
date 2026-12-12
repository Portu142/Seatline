using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Payments;
using Seatline.Api.Tickets;

namespace Seatline.Api.Sales;

/// <summary>Box office sales per cinema day, read from tickets of Paid orders.</summary>
public sealed class SalesQueries(
    AppDbContext db, TimeProvider clock, IOptions<ScreeningOptions> options, RequestLanguage language)
{
    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone);

    private sealed record DayScreening(
        Guid Id, string MovieTitle, DateTimeOffset StartsAt, int Capacity);

    private sealed record SoldCount(Guid ScreeningId, int Sold, decimal Revenue, int CounterSold, decimal CounterRevenue);

    /// <summary>
    /// Scheduled screenings starting on the day (default today, cinema time), soonest first, with tickets sold and
    /// revenue (and the part sold at the counter; the sum of what the tickets were paid, after ticket types and coupons). Refunded orders, live holds and Cancelled tickets are not sales.
    /// </summary>
    public async Task<DaySalesDto> DayAsync(DateOnly? date, CancellationToken ct)
    {
        var day = date ?? CinemaDays.Today(clock.GetUtcNow(), _zone);
        var (from, to) = CinemaDays.Range(day, _zone);
        var spanish = language.Spanish;

        var screenings = await db.Screenings.AsNoTracking()
            .Where(s => s.StartsAt >= from && s.StartsAt < to && s.Status == ScreeningStatus.Scheduled)
            .OrderBy(s => s.StartsAt)
            .Join(
                db.Auditoriums,
                s => s.AuditoriumId,
                a => a.Id,
                (s, a) => new DayScreening(s.Id, spanish ? s.Movie.TitleEs ?? s.Movie.Title : s.Movie.Title, s.StartsAt, a.Rows * a.SeatsPerRow))
            .ToListAsync(ct);

        var ids = screenings.Select(s => s.Id).ToList();
        var sold = await db.Tickets.AsNoTracking()
            .Where(t => ids.Contains(t.ScreeningId) && t.Status != TicketStatus.Cancelled)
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

        var rows = screenings.Select(s =>
        {
            var row = sold.GetValueOrDefault(s.Id);
            return new ScreeningSalesDto(s.Id, s.MovieTitle, s.StartsAt, s.Capacity, row?.Sold ?? 0, row?.Revenue ?? 0m,
                row?.CounterSold ?? 0, row?.CounterRevenue ?? 0m);
        }).ToList();

        return new DaySalesDto(
            day, rows.Sum(r => r.TicketsSold), rows.Sum(r => r.Revenue), rows.Sum(r => r.Capacity), rows,
            rows.Sum(r => r.CounterTicketsSold), rows.Sum(r => r.CounterRevenue));
    }
}
