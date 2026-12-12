using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;

namespace Seatline.Api.Controllers;

/// <summary>Box office sales at the counter of seats the staff member holds (through the public hold endpoint).</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.Admin)]
[Route("api/admin/counter-sales")]
[Produces("application/json")]
public sealed class CounterSalesController(CounterSaleService counter) : ControllerBase
{
    /// <summary>
    /// Sells the caller's hold, paid at the counter in cash or by card, and returns the order with its purchase code.
    /// The optional email gets the tickets in the chosen language. A bad payment method, email or seat selection is a
    /// 400; a hold that is not the caller's or has run out a 404; seats taken meanwhile, a coupon that cannot be used
    /// (with its <c>reason</c>) or a screening that is no longer on sale (<c>reason</c> <c>screening_started</c> or
    /// <c>screening_cancelled</c>) a 409.
    /// </summary>
    [HttpPost]
    [ProducesResponseType<CounterSaleDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Sell(CounterSaleRequest request, CancellationToken ct) =>
        await counter.SellAsync(User.GetUserId(), request, ct) switch
        {
            CounterSaleResult.Sold { Order: var order } => StatusCode(
                StatusCodes.Status201Created,
                new CounterSaleDto(
                    order.Id,
                    OrderCode.For(order.Id),
                    order.Amount,
                    [.. order.Seats
                        .OrderBy(s => s.Row).ThenBy(s => s.Number)
                        .Select(s => new AdminOrderSeatDto(s.Row, s.Number))])),
            CounterSaleResult.Invalid { Field: var field } => Invalid(field),
            CounterSaleResult.NotFound => HoldNotFound(),
            CounterSaleResult.Closed { Code: var code } => NotOnSale(code),
            CounterSaleResult.SeatsTaken => Conflict(
                "Seats not available.", "Some of these seats are no longer available.", reason: null),
            CounterSaleResult.CouponRejected { Reason: var reason } => Conflict("Coupon not accepted.", null, reason),
            var other => throw new InvalidOperationException($"Unexpected counter sale result {other.GetType().Name}."),
        };

    /// <summary>
    /// What selling the caller's hold would cost: the same body as the hold quote. The coupon's per-customer rule does
    /// not apply at the counter; a rejected coupon is reported in the body and the quote is priced without it.
    /// </summary>
    [HttpPost("quote")]
    [ProducesResponseType<QuoteDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Quote(CounterQuoteRequest request, CancellationToken ct) =>
        await counter.QuoteAsync(User.GetUserId(), request, ct) switch
        {
            PricingResult.Priced priced =>
                Ok(QuoteMapping.ToQuoteDto(priced, request.CouponCode, RequestLanguage.IsSpanish(Request))),
            PricingResult.NotFound => HoldNotFound(),
            PricingResult.Closed closed => NotOnSale(closed.Code),
            PricingResult.SeatNotInHold => Invalid("seats"),
            PricingResult.TypeUnavailable => Invalid("ticketType"),
            var other => throw new InvalidOperationException($"Unexpected pricing result {other.GetType().Name}."),
        };

    private ObjectResult HoldNotFound() => Problem(statusCode: StatusCodes.Status404NotFound, title: "Hold not found.");

    private ObjectResult Invalid(string field)
    {
        var problem = ProblemDetailsFactory.CreateProblemDetails(
            HttpContext, StatusCodes.Status400BadRequest, "Invalid counter sale.", detail: $"The {field} is not valid.");
        problem.Extensions["field"] = field;
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status400BadRequest };
    }

    private ObjectResult NotOnSale(string code) => Conflict(
        "Screening is not on sale.",
        code == CancelRefusals.ScreeningStarted ? "This screening has already started." : "This screening is cancelled.",
        code);

    private ObjectResult Conflict(string title, string? detail, string? reason)
    {
        var problem = ProblemDetailsFactory.CreateProblemDetails(
            HttpContext, StatusCodes.Status409Conflict, title, detail: detail);
        if (reason is not null)
        {
            problem.Extensions["reason"] = reason;
        }

        return new ObjectResult(problem) { StatusCode = StatusCodes.Status409Conflict };
    }
}
