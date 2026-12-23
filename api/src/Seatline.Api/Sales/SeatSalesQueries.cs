using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Data;

namespace Seatline.Api.Sales;

/// <summary>How often each seat of a hall sold, under the sale rule of <see cref="SaleRows"/>.</summary>
public sealed class SeatSalesQueries(AppDbContext db, IOptions<ScreeningOptions> options)
{
    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone);

    /// <summary>
    /// The seat sales of the inclusive cinema days <paramref name="from"/> to <paramref name="to"/> (valid per
    /// <see cref="SalesRange"/>). The seats are those of <paramref name="auditoriumId"/>, or of the first hall when it
    /// is missing or had no screenings in the range.
    /// </summary>
    public async Task<SeatSalesDto> RangeAsync(DateOnly from, DateOnly to, Guid? auditoriumId, CancellationToken ct)
    {
        var screenings = SaleRows.ScheduledBetween(
            db, CinemaDays.StartOfDay(from, _zone), CinemaDays.StartOfDay(to.AddDays(1), _zone));

        var found = await screenings
            .GroupBy(s => s.AuditoriumId)
            .Select(g => new { Id = g.Key, Screenings = g.Count() })
            .Join(
                db.Auditoriums,
                c => c.Id,
                a => a.Id,
                (c, a) => new { a.Id, a.Name, a.Lines, a.Columns, c.Screenings })
            .ToListAsync(ct);
        var halls = found.OrderBy(h => h.Name, HallNames.NaturalOrder).ToList();
        var listed = halls.Select(h => new SeatSalesHallDto(h.Id, h.Name, h.Screenings)).ToList();

        var chosen = halls.FirstOrDefault(h => h.Id == auditoriumId) ?? halls.FirstOrDefault();
        if (chosen is null)
        {
            return new SeatSalesDto(from, to, listed, null);
        }

        var seats = await db.Seats.AsNoTracking()
            .Where(s => s.AuditoriumId == chosen.Id)
            .OrderBy(s => s.Line)
            .ThenBy(s => s.Column)
            .ToListAsync(ct);
        var sold = await SaleRows.SoldBySeatAsync(db, screenings.Where(s => s.AuditoriumId == chosen.Id), ct);

        return new SeatSalesDto(from, to, listed, new HallSeatSalesDto(
            chosen.Id,
            chosen.Lines,
            chosen.Columns,
            chosen.Screenings,
            [
                .. seats.Select(s => new SeatSalesSeatDto(
                    s.Id, s.Row, s.Number, s.Line, s.Column, s.Kind.ToString(), sold.GetValueOrDefault(s.Id))),
            ]));
    }
}
