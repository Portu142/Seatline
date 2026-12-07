using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Seatline.Api.Auth;
using Seatline.Api.Sales;

namespace Seatline.Api.Controllers;

/// <summary>Box office sales figures.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.Admin)]
[Route("api/admin")]
[Produces("application/json")]
public sealed class AdminSalesController(SalesQueries sales) : ControllerBase
{
    /// <summary>Tickets sold and revenue of a day (default today, cinema time), in total and per Scheduled screening.</summary>
    [HttpGet("sales")]
    [ProducesResponseType<DaySalesDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DaySalesDto>> Day(DateOnly? date, CancellationToken ct) =>
        Ok(await sales.DayAsync(date, ct));
}
