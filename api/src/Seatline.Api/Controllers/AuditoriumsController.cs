using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Catalog;
using Seatline.Api.Data;

namespace Seatline.Api.Controllers;

/// <summary>Public hall layout.</summary>
[ApiController]
[AllowAnonymous]
[Route("api/auditoriums")]
public sealed class AuditoriumsController(AppDbContext db) : ControllerBase
{
    /// <summary>Every hall, inactive ones included, in the natural order of their names.</summary>
    [HttpGet]
    [ProducesResponseType<AuditoriumDto[]>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AuditoriumDto>>> List(CancellationToken ct)
    {
        var halls = await db.Auditoriums.AsNoTracking().Include(a => a.Seats).ToListAsync(ct);
        return halls
            .OrderBy(a => a.Name, HallNames.NaturalOrder)
            .Select(a => new AuditoriumDto(
                a.Id,
                a.Name,
                a.Lines,
                a.Columns,
                a.Capacity,
                a.Active,
                a.Seats
                    .OrderBy(s => s.Row, StringComparer.Ordinal)
                    .ThenBy(s => s.Number)
                    .Select(s => new SeatDto(s.Id, s.Row, s.Number, s.Line, s.Column, s.Kind.ToString()))
                    .ToList()))
            .ToList();
    }
}
