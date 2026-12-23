using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Activity;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Demo;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Tickets;

namespace Seatline.Api.Controllers;

/// <summary>Box office lookup and cancellation of a customer's orders.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.Admin)]
[Route("api/admin/orders")]
[Produces("application/json")]
public sealed class AdminOrdersController(
    AppDbContext db, PaymentEventHandler payments, DemoPrivacy privacy, TimeProvider clock) : ControllerBase
{
    private const int MaxOrders = 50;

    /// <summary>
    /// The Paid, Refunding and Refunded orders (newest first, at most 50) found by exactly one of two searches.
    /// <c>email</c>: the account's online orders plus counter orders whose address matches (exact after trimming,
    /// case-insensitive); the customer is null when no account has the email. <c>code</c>: the orders (any channel)
    /// whose purchase code is this (<see cref="OrderCode"/>, any case); no customer. Neither, both, a blank email or
    /// a malformed code is a 400.
    /// </summary>
    [HttpGet]
    [ProducesResponseType<AdminOrderSearchDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<AdminOrderSearchDto>> Search(
        [FromQuery] string? email, [FromQuery] string? code, CancellationToken ct)
    {
        var hasEmail = !string.IsNullOrWhiteSpace(email);
        var hasCode = !string.IsNullOrWhiteSpace(code);
        if (hasEmail == hasCode)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Email or code is required.");
        }

        var listed = db.Orders.AsNoTracking()
            .Where(o => o.Status == OrderStatus.Paid || o.Status == OrderStatus.Refunding
                || o.Status == OrderStatus.Refunded);
        AdminCustomerDto? customer = null;
        if (hasCode)
        {
            if (!OrderCode.TryNormalize(code, out var normalizedCode))
            {
                return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The purchase code is not valid.");
            }

            // The code is the tail of the id's text form (hex digits, lower case in PostgreSQL).
            var tail = normalizedCode.ToLowerInvariant();
            listed = listed.Where(o => o.Id.ToString().EndsWith(tail));
        }
        else
        {
            var trimmed = email!.Trim();
            var normalized = trimmed.ToUpperInvariant();
            var lower = trimmed.ToLowerInvariant();
            var user = await db.Users.AsNoTracking()
                .Where(u => u.NormalizedEmail == normalized)
                .Select(u => new { u.Id, u.DisplayName, u.Email })
                .FirstOrDefaultAsync(ct);
            customer = user is null ? null : new AdminCustomerDto(user.DisplayName, privacy.Show(user.Email) ?? "");
            var userId = user?.Id;
            listed = listed.Where(o => (userId != null && o.UserId == userId)
                || (o.Provider == PaymentProviders.Counter && o.CustomerEmail != null
                    && o.CustomerEmail.Trim().ToLower() == lower));
        }

        var ids = await listed
            .OrderByDescending(o => o.CreatedAt)
            .ThenByDescending(o => o.Id)
            .Select(o => o.Id)
            .Take(MaxOrders)
            .ToListAsync(ct);
        return new AdminOrderSearchDto(customer, await ReadAsync(ids, RequestLanguage.IsSpanish(Request), ct));
    }

    /// <summary>
    /// The tickets PDF of any Paid order, counter or online (cancelled tickets left out, as for the customer). Any
    /// other order is a 404.
    /// </summary>
    [HttpGet("{id:guid}/tickets.pdf")]
    [Produces("application/pdf")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> TicketsPdf(Guid id, [FromServices] TicketDocuments documents, CancellationToken ct)
    {
        var paid = await db.Orders.AsNoTracking().AnyAsync(o => o.Id == id && o.Status == OrderStatus.Paid, ct);
        var document = paid ? await documents.LoadAsync(id, ct) : null;
        return document is null
            ? Problem(statusCode: StatusCodes.Status404NotFound, title: "Order not found.")
            : File(
                TicketPdf.Render(document with
                {
                    Tickets = [.. document.Tickets.Where(t => t.Status != TicketStatus.Cancelled)],
                }),
                "application/pdf",
                TicketPdf.FileName(id));
    }

    /// <summary>
    /// Cancels tickets of one order and refunds them (until its screening starts; no 2-hour window), then returns the
    /// updated row. The optional body (<see cref="CancelOrderRequest"/>) names the tickets; without a body or tickets
    /// every remaining Valid ticket is cancelled. An unknown order is a 404; a ticket that is not in the order a 400;
    /// any other refusal is a 409 whose <c>reason</c> is one of <see cref="CancelRefusals"/>. Repeated or parallel
    /// calls refund once.
    /// </summary>
    [HttpPost("{id:guid}/cancel")]
    [ProducesResponseType<AdminOrderDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AdminOrderDto>> Cancel(
        Guid id, [FromBody] CancelOrderRequest? request, CancellationToken ct)
    {
        var actor = await ActivityLog.ActorAsync(db, User, ct);
        var refusal = await payments.CancelByBoxOfficeAsync(id, request?.TicketIds, actor, ct);
        if (refusal == CancelRefusals.NotFound)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "Order not found.");
        }

        if (refusal == CancelRefusals.UnknownTicket)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Ticket not in this order.");
        }

        if (refusal is not null)
        {
            var problem = ProblemDetailsFactory.CreateProblemDetails(
                HttpContext, StatusCodes.Status409Conflict, "Order cannot be cancelled.");
            problem.Extensions["reason"] = refusal;
            return new ObjectResult(problem) { StatusCode = StatusCodes.Status409Conflict };
        }

        return (await ReadAsync([id], RequestLanguage.IsSpanish(Request), ct)).FirstOrDefault() is { } order
            ? order
            : Problem(statusCode: StatusCodes.Status404NotFound, title: "Order not found.");
    }

    /// <summary>The rows for these orders, in the order of <paramref name="ids"/>, the film title in Spanish when <paramref name="spanish"/>.</summary>
    private async Task<List<AdminOrderDto>> ReadAsync(List<Guid> ids, bool spanish, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var rows = await db.Orders.AsNoTracking()
            .Where(o => ids.Contains(o.Id))
            .Select(o => new
            {
                o.Id,
                o.Status,
                o.Amount,
                o.RefundReason,
                o.Language,
                o.Provider,
                o.PaymentMethod,
                Email = o.Provider == PaymentProviders.Counter
                    ? o.CustomerEmail
                    : db.Users.Where(u => u.Id == o.UserId).Select(u => u.Email).FirstOrDefault(),
                Seats = o.Seats.OrderBy(s => s.Row).ThenBy(s => s.Number)
                    .Select(s => new AdminOrderSeatDto(s.Row, s.Number)).ToList(),
                Screening = db.Screenings.Where(s => s.Id == o.ScreeningId)
                    .Select(s => new
                    {
                        Title = spanish ? s.Movie.TitleEs ?? s.Movie.Title : s.Movie.Title,
                        s.StartsAt,
                        s.Status,
                        Auditorium = db.Auditoriums.Where(a => a.Id == s.AuditoriumId).Select(a => a.Name).First(),
                    })
                    .First(),
            })
            .ToListAsync(ct);
        var tickets = (await db.Tickets.AsNoTracking()
                .Where(t => ids.Contains(t.OrderId))
                .OrderBy(t => t.Row).ThenBy(t => t.Number)
                .Select(t => new { t.OrderId, t.Id, t.Row, t.Number, t.Status, t.PaidPrice })
                .ToListAsync(ct))
            .ToLookup(t => t.OrderId);
        var refunded = await db.Refunds.AsNoTracking()
            .Where(r => ids.Contains(r.OrderId))
            .GroupBy(r => r.OrderId)
            .Select(g => new { OrderId = g.Key, Amount = g.Sum(r => r.Amount) })
            .ToDictionaryAsync(g => g.OrderId, g => g.Amount, ct);
        var confirming = await db.OutgoingEmails.AsNoTracking()
            .Where(e => ids.Contains(e.OrderId) && e.Kind == OutgoingEmailKind.Confirmation
                && (e.Status == OutgoingEmailStatus.Pending || e.Status == OutgoingEmailStatus.Failed))
            .Select(e => e.OrderId)
            .Distinct()
            .ToListAsync(ct);

        var now = clock.GetUtcNow();
        var byId = rows.ToDictionary(r => r.Id);
        return [.. ids.Where(byId.ContainsKey).Select(id =>
        {
            var r = byId[id];
            // The cancel's own order of refusals: not Paid, the screening, the confirmation, no Valid ticket left.
            var orderTickets = tickets[id].ToList();
            var reason = r.Status != OrderStatus.Paid ? CancelRefusals.NotPaid
                : CancelRules.BoxOfficeRefusal(r.Screening.Status, r.Screening.StartsAt, now)
                    ?? (confirming.Contains(id) ? CancelRefusals.Confirming : null)
                    ?? (orderTickets.Any(t => t.Status == TicketStatus.Valid) ? null : CancelRefusals.TicketUsed);
            return new AdminOrderDto(
                r.Id, r.Screening.Title, r.Screening.StartsAt, r.Screening.Auditorium, r.Seats, r.Amount,
                r.Status.ToString(), r.RefundReason, reason is null, reason, r.Language,
                [.. orderTickets.Select(t => new AdminOrderTicketDto(t.Id, t.Row, t.Number, t.Status.ToString(), t.PaidPrice))],
                refunded.GetValueOrDefault(id),
                OrderCode.For(id), r.Provider == PaymentProviders.Counter ? "counter" : "online",
                r.PaymentMethod, privacy.Show(r.Email));
        })];
    }
}
