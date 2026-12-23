using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Data;

namespace Seatline.Api.Sales;

/// <summary>Box office sales per cinema day, read from tickets of Paid orders.</summary>
public sealed class SalesQueries(
    AppDbContext db, TimeProvider clock, IOptions<ScreeningOptions> options, RequestLanguage language)
{
    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone);

    /// <summary>
    /// Scheduled screenings starting on the day (default today, cinema time), soonest first, with tickets sold and
    /// revenue (and the part sold at the counter; the sum of what the tickets were paid, after ticket types and coupons). Refunded orders, live holds and Cancelled tickets are not sales.
    /// </summary>
    public async Task<DaySalesDto> DayAsync(DateOnly? date, CancellationToken ct)
    {
        var day = date ?? CinemaDays.Today(clock.GetUtcNow(), _zone);
        var (from, to) = CinemaDays.Range(day, _zone);
        var spanish = language.Spanish;

        var screenings = await SaleRows.ScreeningsBetween(db, from, to, spanish).ToListAsync(ct);
        var sold = await SaleRows.SoldByScreeningAsync(db, [.. screenings.Select(s => s.Id)], ct);

        var rows = screenings.Select(s =>
        {
            var row = sold.GetValueOrDefault(s.Id);
            return new ScreeningSalesDto(s.Id, s.MovieTitle, s.StartsAt, s.HallName, s.Capacity, row?.Sold ?? 0, row?.Revenue ?? 0m,
                row?.CounterSold ?? 0, row?.CounterRevenue ?? 0m);
        }).ToList();

        return new DaySalesDto(
            day, rows.Sum(r => r.TicketsSold), rows.Sum(r => r.Revenue), rows.Sum(r => r.Capacity), rows,
            rows.Sum(r => r.CounterTicketsSold), rows.Sum(r => r.CounterRevenue));
    }
}
