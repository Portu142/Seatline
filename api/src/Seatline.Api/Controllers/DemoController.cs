using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Auth;
using Seatline.Api.Data;
using Seatline.Api.Demo;

namespace Seatline.Api.Controllers;

public sealed record DemoStatusDto(bool PublicDemo, int? ResetEveryHours, DateTimeOffset? NextResetAt);

/// <summary>Tells the web whether this is a public demo, and lets its owner reset it.</summary>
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

    /// <summary>
    /// Resets the public demo now. Needs the secret <c>Demo:ResetKey</c>; without one, or outside a public demo, the
    /// endpoint does not exist (404). A caller that hangs up does not stop the reset.
    /// </summary>
    [HttpPost("reset")]
    [EnableRateLimiting(AuthConstants.AuthRateLimitPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Reset(
        [FromHeader(Name = "X-Demo-Reset-Key")] string? key,
        [FromServices] DemoReset reset,
        [FromServices] IHostApplicationLifetime lifetime)
    {
        var demo = options.Value;
        if (!demo.Public || string.IsNullOrEmpty(demo.ResetKey))
        {
            return NotFound();
        }

        // Hashed first, so the comparison takes the same time whatever the length of what was sent.
        if (!CryptographicOperations.FixedTimeEquals(Hash(key ?? ""), Hash(demo.ResetKey)))
        {
            return Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Wrong reset key",
                detail: "Send the demo reset key in the X-Demo-Reset-Key header.");
        }

        await reset.RunNowAsync(lifetime.ApplicationStopping);
        return NoContent();
    }

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}
