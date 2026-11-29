using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Auth;
using Seatline.Api.Data;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;

namespace Seatline.Api.Controllers;

/// <summary>Checkout of a hold and reading the caller's orders.</summary>
[ApiController]
[Route("api")]
[Authorize]
public sealed class OrdersController(CheckoutService checkout, AppDbContext db) : ControllerBase
{
    /// <summary>
    /// Starts the payment of a hold and returns where to pay. Calling it again for the same hold returns the same order.
    /// </summary>
    [HttpPost("holds/{holdId:guid}/checkout")]
    [ProducesResponseType<CheckoutDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> Checkout(Guid holdId, CancellationToken ct)
    {
        try
        {
            return await checkout.StartAsync(holdId, User.GetUserId(), ct) switch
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
    public async Task<ActionResult<OrderDto>> Get(Guid id, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var order = await db.Orders.AsNoTracking()
            .Where(o => o.Id == id && o.UserId == userId)
            .Select(o => new
            {
                o.Id,
                o.Status,
                o.Amount,
                o.RefundReason,
                o.ScreeningId,
                Seats = o.Seats.OrderBy(s => s.Row).ThenBy(s => s.Number)
                    .Select(s => new SeatRefDto(s.SeatId, s.Row, s.Number)).ToList(),
            })
            .FirstOrDefaultAsync(ct);
        if (order is null)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "Order not found.");
        }

        var screening = await db.Screenings.AsNoTracking()
            .Where(s => s.Id == order.ScreeningId)
            .Select(s => new OrderScreeningDto(s.Id, s.Movie.Title, s.StartsAt, s.EndsAt))
            .SingleAsync(ct);

        return new OrderDto(
            order.Id, order.Status.ToString(), order.Amount, "EUR", screening, order.Seats, order.RefundReason);
    }
}
