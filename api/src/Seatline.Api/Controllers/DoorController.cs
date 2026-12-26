using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Seatline.Api.Auth;
using Seatline.Api.Door;

namespace Seatline.Api.Controllers;

/// <summary>Ticket validation at the door: validators and admins.</summary>
[ApiController]
[Route("api/door")]
[Authorize(Policy = AuthPolicies.Door)]
[Produces("application/json")]
public sealed class DoorController(
    DoorValidation validation, OccupancyQueries occupancy, DoorTickets tickets, OfflineScans offlineScans) : ControllerBase
{
    /// <summary>Scheduled screenings of a day (default today, cinema time) with sold and inside counts.</summary>
    [HttpGet("screenings")]
    [ProducesResponseType<DoorScreeningDto[]>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyList<DoorScreeningDto>>> Screenings(
        [DoorDay] DateOnly? date, CancellationToken ct) =>
        Ok(await occupancy.DoorScreeningsAsync(date, ct));

    /// <summary>
    /// What a phone needs to check a day's tickets (default today, cinema time) without a connection: the day's
    /// screenings, cancelled ones included, and their tickets, each with the hash of its code instead of the code.
    /// </summary>
    [HttpGet("tickets")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DoorTicketsDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<DoorTicketsDto>> Tickets([DoorDay] DateOnly? date, CancellationToken ct) =>
        await tickets.ListAsync(date, ct);

    /// <summary>
    /// Validates a scanned code for the chosen screening and, if it is a valid ticket of that screening, admits it
    /// (exactly once; the same <c>scanId</c> sent again is the same admission). Every verdict is a 200: <c>Valid</c>,
    /// <c>AlreadyUsed</c> or <c>NotValid</c> with a reason.
    /// </summary>
    [HttpPost("validate")]
    [EnableRateLimiting(DoorValidation.RateLimitPolicy)]
    [ProducesResponseType<TicketVerdictDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TicketVerdictDto>> Validate(ValidateTicketRequest request, CancellationToken ct)
    {
        if (request.ScanId == Guid.Empty)
        {
            ModelState.AddModelError(nameof(ValidateTicketRequest.ScanId), "ScanId must not be all zeros.");
            return ValidationProblem(ModelState);
        }

        var verdict = await validation.ValidateAsync(
            request.ScreeningId!.Value, request.Code, User.GetUserId(), ct, request.ScanId);
        return verdict is null
            ? Problem(statusCode: StatusCodes.Status404NotFound, title: "Screening not found.")
            : verdict;
    }

    /// <summary>
    /// Receives the admissions a phone made without a connection, 1 to 200 (validators and admins; any of them can send
    /// another's). Answers their results in order: <c>Admitted</c>, <c>Repeated</c>, <c>Cancelled</c> or
    /// <c>Rejected</c>. A 200 can have fewer results than scans: one that could not be handled now has none, and the
    /// phone must keep it and send it again. Match them by id. If none could be handled it is a 500. Sending the same
    /// scans again changes nothing and gives the same results.
    /// </summary>
    [HttpPost("offline-scans")]
    [EnableRateLimiting(OfflineScans.RateLimitPolicy)]
    [ProducesResponseType<OfflineScanResultDto[]>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<IReadOnlyList<OfflineScanResultDto>>> SendOfflineScans(
        [MinLength(1), MaxLength(OfflineScans.MaxPerSending)] OfflineScanDto[] scans, CancellationToken ct)
    {
        if (scans.Any(scan => scan is null))
        {
            ModelState.AddModelError(nameof(scans), "A scan must not be null.");
            return ValidationProblem(ModelState);
        }

        return Ok(await offlineScans.ReceiveAsync(scans, User.GetUserId(), ct));
    }
}
