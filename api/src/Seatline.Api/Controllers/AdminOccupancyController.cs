using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Seatline.Api.Auth;
using Seatline.Api.Door;

namespace Seatline.Api.Controllers;

/// <summary>Box office live occupancy.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.Admin)]
[Route("api/admin")]
[Produces("application/json")]
public sealed class AdminOccupancyController(OccupancyQueries occupancy) : ControllerBase
{
    /// <summary>Screenings of a day (default today, cinema time) with capacity, sold, inside and held counts.</summary>
    [HttpGet("occupancy")]
    [ProducesResponseType<OccupancyDto[]>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<OccupancyDto>>> Day(DateOnly? date, CancellationToken ct) =>
        Ok(await occupancy.DayOccupancyAsync(date, ct));

    /// <summary>Every seat of the screening as free, sold or inside.</summary>
    [HttpGet("screenings/{id:guid}/occupancy-map")]
    [ProducesResponseType<OccupancyMapDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<OccupancyMapDto>> Map(Guid id, CancellationToken ct)
    {
        var map = await occupancy.MapAsync(id, ct);
        return map is null
            ? Problem(statusCode: StatusCodes.Status404NotFound, title: "Screening not found.")
            : map;
    }
}
