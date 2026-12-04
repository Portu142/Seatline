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
public sealed class DoorController(DoorValidation validation) : ControllerBase
{
    /// <summary>
    /// Validates a scanned code for the chosen screening and, if it is a valid ticket of that screening, admits it
    /// (exactly once). Every verdict is a 200: <c>Valid</c>, <c>AlreadyUsed</c> or <c>NotValid</c> with a reason.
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
        var verdict = await validation.ValidateAsync(request.ScreeningId, request.Code, User.GetUserId(), ct);
        return verdict is null
            ? Problem(statusCode: StatusCodes.Status404NotFound, title: "Screening not found.")
            : verdict;
    }
}
