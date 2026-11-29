using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Seatline.Api.Auth;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;

namespace Seatline.Api.Controllers;

/// <summary>Seat maps and seat holds.</summary>
[ApiController]
[Route("api")]
public sealed class HoldsController(
    SeatReservationService reservations, CheckoutService checkout, OrderLifecycle orders) : ControllerBase
{
    /// <summary>Every seat of the screening: available, held or sold. Signed-in users see which holds are theirs.</summary>
    [HttpGet("screenings/{id:guid}/seats")]
    [AllowAnonymous]
    [ProducesResponseType<SeatMapDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SeatMapDto>> SeatMap(Guid id, CancellationToken ct)
    {
        Guid? userId = User.TryGetUserId(out var parsed) ? parsed : null;
        var map = await reservations.GetSeatMapAsync(id, userId, ct);
        return map is null
            ? Problem(statusCode: StatusCodes.Status404NotFound, title: "Screening not found.")
            : map;
    }

    /// <summary>
    /// Holds the chosen seats for a few minutes: all of them or none. Replaces the caller's previous hold
    /// on this screening.
    /// </summary>
    [HttpPost("screenings/{id:guid}/holds")]
    [Authorize]
    [EnableRateLimiting(HoldOptions.RateLimitPolicy)]
    [ProducesResponseType<HoldDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Hold(Guid id, CreateHoldRequest request, CancellationToken ct)
    {
        var result = await reservations.HoldAsync(id, User.GetUserId(), request.SeatIds, ct);
        if (result is HoldResult.Success { ReplacedHoldIds: var replaced })
        {
            // The replaced holds' payment pages must close. The hold change has committed, so no reservation lock is
            // held here. Best effort and not tied to the request: the sweeper closes anything missed.
            foreach (var replacedHoldId in replaced)
            {
                await orders.ExpirePendingForHoldAsync(replacedHoldId, CancellationToken.None);
            }
        }

        return result switch
        {
            HoldResult.Success success => StatusCode(StatusCodes.Status201Created, success.Hold),
            HoldResult.NotFound => Problem(statusCode: StatusCodes.Status404NotFound, title: "Screening not found."),
            HoldResult.Invalid invalid => Problem(
                statusCode: StatusCodes.Status400BadRequest, title: "Invalid seat selection.", detail: invalid.Detail),
            HoldResult.Closed closed => Problem(
                statusCode: StatusCodes.Status409Conflict, title: "Screening is not on sale.", detail: closed.Detail),
            HoldResult.Conflict conflict => SeatsTaken(conflict.Taken),
            _ => throw new InvalidOperationException($"Unexpected hold result {result.GetType().Name}."),
        };
    }

    /// <summary>The caller's live hold on the screening and its pending order, if any. 204 when there is none.</summary>
    [HttpGet("screenings/{id:guid}/my-hold")]
    [Authorize]
    [ProducesResponseType<MyHoldDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult<MyHoldDto>> MyHold(Guid id, CancellationToken ct) =>
        await checkout.GetMyHoldAsync(id, User.GetUserId(), ct) is { } hold ? hold : NoContent();

    /// <summary>Releases one of the caller's holds.</summary>
    [HttpDelete("holds/{holdId:guid}")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Release(Guid holdId, CancellationToken ct)
    {
        if (!await reservations.ReleaseAsync(holdId, User.GetUserId(), ct))
        {
            // Not the caller's hold (or already gone): its orders are not touched here; the sweeper handles them.
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "Hold not found.");
        }

        // After the release committed (no reservation lock held). Best effort, as for a replaced hold.
        await orders.ExpirePendingForHoldAsync(holdId, CancellationToken.None);
        return NoContent();
    }

    private ObjectResult SeatsTaken(IReadOnlyList<SeatRefDto> taken)
    {
        var detail = taken.Count switch
        {
            0 => "Some of these seats are no longer available.",
            1 => $"Seat {taken[0].ToLabel()} is no longer available.",
            _ => $"Seats {string.Join(", ", taken.Select(s => s.ToLabel()))} are no longer available.",
        };
        var problem = ProblemDetailsFactory.CreateProblemDetails(
            HttpContext, StatusCodes.Status409Conflict, "Seats not available.", detail: detail);
        problem.Extensions["takenSeatIds"] = taken.Select(s => s.Id).ToArray();
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status409Conflict };
    }
}
