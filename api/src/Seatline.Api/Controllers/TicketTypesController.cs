using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Pricing;

namespace Seatline.Api.Controllers;

/// <summary>Public list of the tariffs a customer can pick.</summary>
[ApiController]
[AllowAnonymous]
[Route("api/ticket-types")]
public sealed class TicketTypesController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<TicketTypeDto[]>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<TicketTypeDto>>> List(CancellationToken ct)
    {
        var spanish = RequestLanguage.IsSpanish(Request);
        var types = await db.TicketTypes.AsNoTracking()
            .Where(t => t.Active)
            .OrderBy(t => t.SortOrder).ThenBy(t => t.Name)
            .ToListAsync(ct);
        return types
            .Select(t => new TicketTypeDto(t.Id, t.NameIn(spanish), t.DiscountPercent, t.RequiresProof, t.IsDefault))
            .ToList();
    }
}
