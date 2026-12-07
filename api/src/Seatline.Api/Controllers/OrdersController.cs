using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Tickets;

namespace Seatline.Api.Controllers;

/// <summary>Checkout of a hold and reading the caller's orders.</summary>
[ApiController]
[Route("api")]
[Authorize]
public sealed class OrdersController(CheckoutService checkout, AppDbContext db) : ControllerBase
{
    /// <summary>
    /// Starts the payment of a hold and returns where to pay. Calling it again for the same hold returns the same order.
    /// The optional body carries the purchase language ("en" or "es"; anything else or no body means "en"), which the
    /// confirmation email and the PDF use; a repeated checkout updates it while the order is still Pending.
    /// </summary>
    [HttpPost("holds/{holdId:guid}/checkout")]
    [ProducesResponseType<CheckoutDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> Checkout(Guid holdId, [FromBody] CheckoutRequest? request, CancellationToken ct)
    {
        try
        {
            return await checkout.StartAsync(holdId, User.GetUserId(), request?.Language, ct) switch
            {
                CheckoutResult.Started started => Ok(new CheckoutDto(started.OrderId, started.PaymentUrl)),
                CheckoutResult.NotFound => Problem(statusCode: StatusCodes.Status404NotFound, title: "Hold not found."),
                CheckoutResult.Closed closed => Problem(
                    statusCode: StatusCodes.Status409Conflict, title: "Screening is not on sale.", detail: closed.Detail),
                var other => throw new InvalidOperationException($"Unexpected checkout result {other.GetType().Name}."),
            };
        }
        catch (PaymentUnavailableException)
        {
            return Problem(
                statusCode: StatusCodes.Status502BadGateway,
                title: "Payment unavailable.",
                detail: "The payment provider could not be reached. Try again in a moment.");
        }
    }

    /// <summary>One of the caller's orders.</summary>
    [HttpGet("orders/{id:guid}")]
    [ProducesResponseType<OrderDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<OrderDto>> Get(Guid id, CancellationToken ct) =>
        await OrderQueries.GetDtoAsync(db, id, User.GetUserId(), RequestLanguage.IsSpanish(Request), ct) is { } order
            ? order
            : Problem(statusCode: StatusCodes.Status404NotFound, title: "Order not found.");

    /// <summary>The PDF with one page per ticket of one of the caller's Paid orders. Any other order is a 404.</summary>
    [HttpGet("orders/{id:guid}/tickets.pdf")]
    [Produces("application/pdf")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> TicketsPdf(Guid id, [FromServices] TicketDocuments documents, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var owned = await db.Orders.AsNoTracking()
            .AnyAsync(o => o.Id == id && o.UserId == userId && o.Status == OrderStatus.Paid, ct);
        var document = owned ? await documents.LoadAsync(id, ct) : null;
        return document is null
            ? Problem(statusCode: StatusCodes.Status404NotFound, title: "Order not found.")
            : File(TicketPdf.Render(document), "application/pdf", TicketPdf.FileName(id));
    }

    /// <summary>
    /// The confirmation email stored for one of the caller's orders, with each QR placeholder replaced by a
    /// <c>data:image/png;base64</c> URI. A 404 until the order has an outbox row with a rendered body (also for orders
    /// of other users).
    /// </summary>
    [HttpGet("orders/{id:guid}/email")]
    [ProducesResponseType<OrderEmailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<OrderEmailDto>> Email(
        Guid id, [FromServices] TicketDocuments documents, [FromServices] QrImages qr, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var email = await db.OutgoingEmails.AsNoTracking()
            .Where(e => e.OrderId == id && db.Orders.Any(o => o.Id == id && o.UserId == userId))
            .Select(e => new { e.To, e.Subject, e.HtmlBody, e.Status, e.SentAt })
            .FirstOrDefaultAsync(ct);
        if (email is not { Subject: { } subject, HtmlBody: { } html })
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "Email not found.");
        }

        var document = await documents.LoadAsync(id, ct);
        if (document is not null)
        {
            foreach (var ticket in document.Tickets)
            {
                var image = $"data:image/png;base64,{Convert.ToBase64String(qr.Png(ticket.Code))}";
                html = html.Replace(TicketEmailRenderer.QrPlaceholder(ticket.Id), image, StringComparison.Ordinal);
            }
        }

        return new OrderEmailDto(email.To, subject, html, email.Status.ToString(), email.SentAt, TicketPdf.FileName(id));
    }
}
