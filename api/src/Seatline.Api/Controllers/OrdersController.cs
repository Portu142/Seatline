using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tickets;

namespace Seatline.Api.Controllers;

/// <summary>Checkout of a hold and reading the caller's orders.</summary>
[ApiController]
[Route("api")]
[Authorize]
public sealed class OrdersController(
    CheckoutService checkout,
    AppDbContext db,
    PaymentEventHandler payments,
    TimeProvider clock,
    IOptions<CancellationOptions> cancellation) : ControllerBase
{
    /// <summary>
    /// Starts the payment of a hold and returns where to pay. The optional body carries the purchase language ("en" or
    /// "es"; anything else or no body means "en"), which the confirmation email and the PDF use, the ticket type of each
    /// seat (a seat left out is General) and a coupon code. The server prices it. Calling it again for the same hold
    /// and selection returns the same order (updating its language while it is Pending); another selection replaces
    /// it. A coupon that cannot be used is a 409 with a <c>reason</c> (one of <see cref="CouponRejections"/>) and
    /// creates nothing. Rate limited per user like the quote, so the reasons cannot be used to guess codes.
    /// </summary>
    [HttpPost("holds/{holdId:guid}/checkout")]
    [EnableRateLimiting(HoldOptions.RateLimitPolicy)]
    [ProducesResponseType<CheckoutDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> Checkout(Guid holdId, [FromBody] CheckoutRequest? request, CancellationToken ct)
    {
        try
        {
            return await checkout.StartAsync(holdId, User.GetUserId(), request ?? new CheckoutRequest(null), ct) switch
            {
                CheckoutResult.Started started => Ok(new CheckoutDto(started.OrderId, started.PaymentUrl)),
                CheckoutResult.NotFound => Problem(statusCode: StatusCodes.Status404NotFound, title: "Hold not found."),
                CheckoutResult.Closed closed => Problem(
                    statusCode: StatusCodes.Status409Conflict, title: "Screening is not on sale.", detail: closed.Detail),
                CheckoutResult.SeatNotInHold => Problem(
                    statusCode: StatusCodes.Status400BadRequest, title: "Seat not in hold."),
                CheckoutResult.TypeUnavailable => Problem(
                    statusCode: StatusCodes.Status409Conflict, title: "Ticket type not available."),
                CheckoutResult.CouponRejected rejected => CouponNotAccepted(rejected.Reason),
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

    private ObjectResult CouponNotAccepted(string reason)
    {
        var problem = ProblemDetailsFactory.CreateProblemDetails(
            HttpContext, StatusCodes.Status409Conflict, "Coupon not accepted.");
        problem.Extensions["reason"] = reason;
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status409Conflict };
    }

    /// <summary>
    /// What the hold would cost with the chosen ticket types and coupon. Creates nothing and reserves no coupon use;
    /// a rejected coupon is reported in the body and the quote is priced without it.
    /// </summary>
    [HttpPost("holds/{holdId:guid}/quote")]
    [EnableRateLimiting(HoldOptions.RateLimitPolicy)]
    [ProducesResponseType<QuoteDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Quote(Guid holdId, [FromBody] PricingRequest? request, CancellationToken ct)
    {
        switch (await checkout.PriceAsync(holdId, User.GetUserId(), request ?? new PricingRequest(null, null), ct))
        {
            case PricingResult.Priced priced:
                var spanish = RequestLanguage.IsSpanish(Request);
                var couponCode = string.IsNullOrWhiteSpace(request?.CouponCode) ? null : CouponRules.Normalize(request.CouponCode);
                return Ok(new QuoteDto(
                    [.. priced.Breakdown.Seats.Select(s => new QuoteLineDto(
                        s.SeatId, s.Row, s.Number, s.TicketTypeId,
                        priced.Types[s.TicketTypeId].NameIn(spanish), s.ListPrice, s.PaidPrice))],
                    priced.Breakdown.Subtotal,
                    priced.Breakdown.Discount,
                    priced.Breakdown.Total,
                    couponCode,
                    priced.CouponRejection));
            case PricingResult.NotFound:
                return Problem(statusCode: StatusCodes.Status404NotFound, title: "Hold not found.");
            case PricingResult.Closed closed:
                return Problem(
                    statusCode: StatusCodes.Status409Conflict, title: "Screening is not on sale.", detail: closed.Detail);
            case PricingResult.SeatNotInHold:
                return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Seat not in hold.");
            case PricingResult.TypeUnavailable:
                return Problem(statusCode: StatusCodes.Status409Conflict, title: "Ticket type not available.");
            default:
                throw new InvalidOperationException("Unexpected pricing result.");
        }
    }

    /// <summary>One of the caller's orders.</summary>
    [HttpGet("orders/{id:guid}")]
    [ProducesResponseType<OrderDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<OrderDto>> Get(Guid id, CancellationToken ct) =>
        await ReadOrderAsync(id, ct) is { } order
            ? order
            : Problem(statusCode: StatusCodes.Status404NotFound, title: "Order not found.");

    /// <summary>
    /// Cancels tickets of one of the caller's Paid orders and refunds them, then returns the order. The optional body
    /// (<see cref="CancelOrderRequest"/>) names the tickets; without a body or tickets every remaining Valid ticket is
    /// cancelled. Allowed until <see cref="OrderDto.CancellableUntil"/>. An unknown or foreign order is a 404; a
    /// ticket that is not in the order a 400; any other refusal is a 409 whose <c>reason</c> is one of
    /// <see cref="CancelRefusals"/>. Repeated or parallel calls refund once. Rate limited per user like checkout.
    /// </summary>
    [HttpPost("orders/{id:guid}/cancel")]
    [EnableRateLimiting(HoldOptions.RateLimitPolicy)]
    [ProducesResponseType<OrderDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<OrderDto>> Cancel(Guid id, [FromBody] CancelOrderRequest? request, CancellationToken ct)
    {
        var refusal = await payments.CancelByCustomerAsync(id, User.GetUserId(), request?.TicketIds, ct);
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

        return await ReadOrderAsync(id, ct) is { } order
            ? order
            : Problem(statusCode: StatusCodes.Status404NotFound, title: "Order not found.");
    }

    private Task<OrderDto?> ReadOrderAsync(Guid id, CancellationToken ct) =>
        OrderQueries.GetDtoAsync(
            db, id, User.GetUserId(), RequestLanguage.IsSpanish(Request), clock, cancellation.Value.Window, ct);

    /// <summary>
    /// The PDF with one page per ticket of one of the caller's Paid orders, leaving out cancelled tickets (their QR is
    /// void at the door). Any other order is a 404.
    /// </summary>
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
            : File(
                TicketPdf.Render(document with
                {
                    Tickets = [.. document.Tickets.Where(t => t.Status != TicketStatus.Cancelled)],
                }),
                "application/pdf",
                TicketPdf.FileName(id));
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
            .Where(e => e.OrderId == id && e.Kind == OutgoingEmailKind.Confirmation && db.Orders.Any(o => o.Id == id && o.UserId == userId))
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
