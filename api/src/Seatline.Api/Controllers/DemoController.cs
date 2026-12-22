using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Data;
using Seatline.Api.Demo;

namespace Seatline.Api.Controllers;

public sealed record DemoStatusDto(bool PublicDemo, int? ResetEveryHours, DateTimeOffset? NextResetAt);

/// <summary>Tells the web whether this is a public demo.</summary>
[ApiController]
[AllowAnonymous]
[Route("api/demo")]
public sealed class DemoController(AppDbContext db, IOptions<DemoOptions> options) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<DemoStatusDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DemoStatusDto>> Status(CancellationToken ct)
    {
        var demo = options.Value;
        if (!demo.Public)
        {
            return new DemoStatusDto(false, null, null);
        }

        var lastReset = await db.DemoStates.Select(s => (DateTimeOffset?)s.LastResetAt).SingleOrDefaultAsync(ct);
        return new DemoStatusDto(true, demo.ResetHours, lastReset?.AddHours(demo.ResetHours));
    }
}
