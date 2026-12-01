using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Seatline.Api.Auth;
using Seatline.Api.Data;
using Seatline.Api.Payments;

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
        await OrderQueries.GetDtoAsync(db, id, User.GetUserId(), ct) is { } order
            ? order
            : Problem(statusCode: StatusCodes.Status404NotFound, title: "Order not found.");
}
