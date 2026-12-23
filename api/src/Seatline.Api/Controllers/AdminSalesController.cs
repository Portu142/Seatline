using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Sales;

namespace Seatline.Api.Controllers;

/// <summary>Box office sales figures.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.Admin)]
[Route("api/admin")]
[Produces("application/json")]
public sealed class AdminSalesController(
    SalesQueries sales, OverviewQueries overview, SeatSalesQueries seats, RequestLanguage language) : ControllerBase
{
    /// <summary>Tickets sold and revenue of a day (default today, cinema time), in total and per Scheduled screening.</summary>
    [HttpGet("sales")]
    [ProducesResponseType<DaySalesDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DaySalesDto>> Day(DateOnly? date, CancellationToken ct) =>
        Ok(await sales.DayAsync(date, ct));

    /// <summary>
    /// Sales of the inclusive cinema days <c>from</c> to <c>to</c> (at most 366 days) and of the previous range of
    /// the same length: totals, and figures per day, film and time band.
    /// </summary>
    [HttpGet("overview")]
    [ProducesResponseType<OverviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<OverviewDto>> Overview(
        [BindRequired] DateOnly from, [BindRequired] DateOnly to, CancellationToken ct) =>
        SalesRange.TryCreate(from, to, out var error)
            ? Ok(await overview.RangeAsync(from, to, ct))
            : Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid range.", detail: error);

    /// <summary>
    /// How often each seat sold in the inclusive cinema days <c>from</c> to <c>to</c> (at most 366 days): the halls
    /// with screenings in them, and the seats of <c>auditoriumId</c> or, without it, of the first hall.
    /// </summary>
    [HttpGet("overview/seats")]
    [ProducesResponseType<SeatSalesDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<SeatSalesDto>> Seats(
        [BindRequired] DateOnly from, [BindRequired] DateOnly to, Guid? auditoriumId, CancellationToken ct) =>
        SalesRange.TryCreate(from, to, out var error)
            ? Ok(await seats.RangeAsync(from, to, auditoriumId, ct))
            : Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid range.", detail: error);

    /// <summary>The per-screening sales of the inclusive cinema days <c>from</c> to <c>to</c> as a CSV download, in the request language.</summary>
    [HttpGet("sales.csv")]
    [Produces("text/csv")]
    [ProducesResponseType<FileContentResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Csv(
        [BindRequired] DateOnly from, [BindRequired] DateOnly to, CancellationToken ct)
    {
        if (!SalesRange.TryCreate(from, to, out var error))
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid range.", detail: error);
        }

        var rows = await overview.ScreeningsAsync(from, to, ct);
        var bytes = SalesCsv.Write(rows, language.Spanish, overview.Zone);
        return File(bytes, "text/csv; charset=utf-8", $"seatline-sales-{from:yyyy-MM-dd}_{to:yyyy-MM-dd}.csv");
    }
}
