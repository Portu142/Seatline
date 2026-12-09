using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Tickets;

namespace Seatline.Api.Controllers;

/// <summary>The caller's tickets and their QR codes.</summary>
[ApiController]
[Route("api/tickets")]
[Authorize]
public sealed class TicketsController(AppDbContext db, TicketCodes codes, QrImages qr, TimeProvider clock) : ControllerBase
{
    /// <summary>
    /// The caller's tickets: those of screenings that have not ended first (soonest first), then the past ones
    /// (latest first). Cancelled tickets stay in the list with their status.
    /// </summary>
    [HttpGet]
    [ProducesResponseType<TicketDto[]>(StatusCodes.Status200OK)]
    public async Task<ActionResult<TicketDto[]>> Mine(CancellationToken ct)
    {
        var userId = User.GetUserId();
        var now = clock.GetUtcNow();
        var spanish = RequestLanguage.IsSpanish(Request);
        var rows = await db.Tickets.AsNoTracking()
            .Join(
                db.Orders.Where(o => o.UserId == userId),
                t => t.OrderId,
                o => o.Id,
                (t, o) => new { Ticket = t, Order = o })
            .Join(db.Screenings, x => x.Ticket.ScreeningId, s => s.Id, (x, s) => new { x.Ticket, x.Order, Screening = s })
            .Join(
                db.Auditoriums,
                x => x.Screening.AuditoriumId,
                a => a.Id,
                (x, a) => new
                {
                    x.Ticket.Id,
                    x.Ticket.OrderId,
                    OrderPaidAt = x.Order.PaidAt ?? x.Order.CreatedAt,
                    x.Ticket.Status,
                    x.Ticket.Row,
                    x.Ticket.Number,
                    x.Ticket.TicketTypeId,
                    x.Ticket.PaidPrice,
                    ScreeningId = x.Screening.Id,
                    Title = spanish ? x.Screening.Movie.TitleEs ?? x.Screening.Movie.Title : x.Screening.Movie.Title,
                    x.Screening.StartsAt,
                    x.Screening.EndsAt,
                    HallName = a.Name,
                })
            .ToListAsync(ct);

        var typeNames = await db.TicketTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.NameIn(spanish), ct);
        var upcoming = rows.Where(r => r.EndsAt > now)
            .OrderBy(r => r.StartsAt).ThenBy(r => r.OrderId).ThenBy(r => r.Row, StringComparer.Ordinal).ThenBy(r => r.Number);
        var past = rows.Where(r => r.EndsAt <= now)
            .OrderByDescending(r => r.StartsAt).ThenBy(r => r.OrderId).ThenBy(r => r.Row, StringComparer.Ordinal).ThenBy(r => r.Number);
        return upcoming.Concat(past)
            .Select(r => new TicketDto(
                r.Id,
                r.OrderId,
                r.OrderPaidAt,
                r.Status.ToString(),
                r.Row,
                r.Number,
                new TicketScreeningDto(r.ScreeningId, r.Title, r.StartsAt, r.EndsAt, r.HallName),
                typeNames.GetValueOrDefault(r.TicketTypeId, ""),
                r.PaidPrice))
            .ToArray();
    }

    /// <summary>The QR of one of the caller's tickets as SVG. Any other ticket is a 404.</summary>
    [HttpGet("{id:guid}/qr.svg")]
    [Produces("image/svg+xml")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> QrSvg(Guid id, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var owned = await db.Tickets.AsNoTracking()
            .AnyAsync(t => t.Id == id && db.Orders.Any(o => o.Id == t.OrderId && o.UserId == userId), ct);
        return owned
            ? Content(qr.Svg(codes.Create(id)), "image/svg+xml")
            : Problem(statusCode: StatusCodes.Status404NotFound, title: "Ticket not found.");
    }
}
