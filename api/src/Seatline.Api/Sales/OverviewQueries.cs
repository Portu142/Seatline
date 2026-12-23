using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Data;

namespace Seatline.Api.Sales;

/// <summary>Sales figures over a range of cinema days, built from the per-screening rows of <see cref="SaleRows"/>.</summary>
public sealed class OverviewQueries(AppDbContext db, IOptions<ScreeningOptions> options, RequestLanguage language)
{
    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone);

    /// <summary>The cinema time zone the days and start times are in.</summary>
    public TimeZoneInfo Zone => _zone;

    private sealed record Row(SaleScreening Screening, DateOnly Day, TimeSpan LocalStart, SoldCount Sold);

    /// <summary>The time band of a local start time: 0 before 17:00, 1 before 20:00, 2 before 22:30, 3 after.</summary>
    public static int Band(TimeSpan localStart) =>
        localStart < new TimeSpan(17, 0, 0) ? 0
        : localStart < new TimeSpan(20, 0, 0) ? 1
        : localStart < new TimeSpan(22, 30, 0) ? 2
        : 3;

    /// <summary>
    /// The overview of [<paramref name="from"/>, <paramref name="to"/>] (valid per <see cref="SalesRange"/>), compared
    /// with the previous range of the same length that ends the day before <paramref name="from"/>.
    /// </summary>
    public async Task<OverviewDto> RangeAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var length = SalesRange.Length(from, to);
        var previousFrom = from.AddDays(-length);

        var screenings = await SaleRows.ScreeningsBetween(
                db, CinemaDays.StartOfDay(previousFrom, _zone), CinemaDays.StartOfDay(to.AddDays(1), _zone), language.Spanish)
            .ToListAsync(ct);
        var sold = await SaleRows.SoldByScreeningAsync(db, [.. screenings.Select(s => s.Id)], ct);

        var rows = screenings.Select(s =>
        {
            var local = TimeZoneInfo.ConvertTime(s.StartsAt, _zone).DateTime;
            return new Row(
                s, DateOnly.FromDateTime(local), local.TimeOfDay,
                sold.GetValueOrDefault(s.Id) ?? new SoldCount(s.Id, 0, 0m, 0, 0m));
        }).ToList();
        var current = rows.Where(r => r.Day >= from).ToList();

        var days = Enumerable.Range(0, length).Select(i =>
        {
            var date = from.AddDays(i);
            var day = current.Where(r => r.Day == date).ToList();
            return new OverviewDayDto(
                date,
                day.Sum(r => r.Sold.Revenue - r.Sold.CounterRevenue),
                day.Sum(r => r.Sold.CounterRevenue),
                day.Sum(r => r.Sold.Sold),
                day.Sum(r => r.Screening.Capacity));
        }).ToList();

        var movies = current
            .GroupBy(r => r.Screening.MovieId)
            .Select(g => new OverviewMovieDto(
                g.Key,
                g.First().Screening.MovieTitle,
                g.Sum(r => r.Sold.Sold),
                g.Sum(r => r.Screening.Capacity),
                g.Sum(r => r.Sold.Revenue)))
            .OrderByDescending(m => (decimal)m.Tickets / m.Capacity)
            .ThenBy(m => m.Title, StringComparer.Ordinal)
            .ToList();

        var slots = current
            .GroupBy(r => (Weekday: Weekday(r.Day), Band: Band(r.LocalStart)))
            .OrderBy(g => g.Key.Weekday)
            .ThenBy(g => g.Key.Band)
            .Select(g => new OverviewSlotDto(
                g.Key.Weekday, g.Key.Band, g.Sum(r => r.Sold.Sold), g.Sum(r => r.Screening.Capacity), g.Count()))
            .ToList();

        return new OverviewDto(from, to, Totals(current), Totals(rows.Where(r => r.Day < from).ToList()), days, movies, slots);
    }

    /// <summary>One row per Scheduled screening starting in the inclusive days <paramref name="from"/> to <paramref name="to"/>, oldest first.</summary>
    public async Task<IReadOnlyList<ScreeningSalesDto>> ScreeningsAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var screenings = await SaleRows.ScreeningsBetween(
                db, CinemaDays.StartOfDay(from, _zone), CinemaDays.StartOfDay(to.AddDays(1), _zone), language.Spanish)
            .ToListAsync(ct);
        var sold = await SaleRows.SoldByScreeningAsync(db, [.. screenings.Select(s => s.Id)], ct);
        return [.. screenings.Select(s =>
        {
            var count = sold.GetValueOrDefault(s.Id) ?? new SoldCount(s.Id, 0, 0m, 0, 0m);
            return new ScreeningSalesDto(
                s.Id, s.MovieTitle, s.StartsAt, s.HallName, s.Capacity, count.Sold, count.Revenue, count.CounterSold, count.CounterRevenue);
        })];
    }

    private static PeriodTotalsDto Totals(IReadOnlyCollection<Row> rows) => new(
        rows.Sum(r => r.Sold.Revenue),
        rows.Sum(r => r.Sold.Sold),
        rows.Sum(r => r.Screening.Capacity),
        rows.Count,
        rows.Sum(r => r.Sold.CounterRevenue),
        rows.Sum(r => r.Sold.CounterSold));

    private static int Weekday(DateOnly day) => day.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)day.DayOfWeek;
}
