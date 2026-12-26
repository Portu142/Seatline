using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Tickets;

namespace Seatline.Api.Door;

/// <summary>
/// The list a phone keeps to check a day's tickets when the server cannot answer: the screenings of the door's day,
/// cancelled ones included, and all their tickets. Three queries, whatever the number of tickets.
/// </summary>
public sealed class DoorTickets(
    AppDbContext db, OccupancyQueries occupancy, TicketCodes codes, TimeProvider clock, RequestLanguage language)
{
    public async Task<DoorTicketsDto> ListAsync(DateOnly? date, CancellationToken ct)
    {
        // Read before anything else, so a scan that starts while the list is read is newer than the list. One timed just
        // before this and committed after the tickets are read is missing here; the next list has it.
        var asOf = clock.GetUtcNow();
        var day = date ?? occupancy.DayOf(asOf);
        var screenings = await occupancy.DoorDayAsync(day, asOf, scheduledOnly: false, ct);
        var ids = screenings.Select(s => s.Id).ToList();

        // Through the orders because their index by screening covers every ticket; the one on tickets leaves the
        // cancelled out, and this is asked every minute by every phone at the door.
        var tickets = await db.Tickets.AsNoTracking()
            .Join(db.Orders.Where(o => ids.Contains(o.ScreeningId)), t => t.OrderId, o => o.Id, (t, o) => t)
            .LeftJoin(db.Users, t => t.UsedByUserId, u => u.Id, (t, u) => new
            {
                t.Id,
                t.ScreeningId,
                t.SeatId,
                t.Row,
                t.Number,
                t.Status,
                t.TicketTypeId,
                t.UsedAt,
                UsedBy = t.UsedReportedBy ?? u!.DisplayName,
                t.UsedScanId,
            })
            .ToListAsync(ct);
        var types = await db.TicketTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, ct);

        var sold = tickets.Where(t => t.Status != TicketStatus.Cancelled).ToLookup(t => t.ScreeningId);
        return new DoorTicketsDto(
            asOf,
            day,
            [.. screenings.Select(s => occupancy.ToDoorScreening(
                s, sold[s.Id].Count(), sold[s.Id].Count(t => t.Status == TicketStatus.Used)))],
            [.. tickets.Select(t => new DoorTicketDto(
                HashOf(codes.Create(t.Id)),
                t.ScreeningId,
                t.SeatId,
                t.Row,
                t.Number,
                t.Status.ToString(),
                types[t.TicketTypeId].NameIn(language.Spanish),
                types[t.TicketTypeId].RequiresProof,
                t.UsedAt,
                t.UsedBy,
                t.UsedScanId))]);
    }

    private static string HashOf(string code) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(code)));
}
