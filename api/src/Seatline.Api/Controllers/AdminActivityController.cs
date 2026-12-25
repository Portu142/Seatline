using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Seatline.Api.Activity;
using Seatline.Api.Auth;
using Seatline.Api.Sales;

namespace Seatline.Api.Controllers;

/// <summary>The append-only log of who changed what.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.Admin)]
[Route("api/admin/activity")]
[Produces("application/json")]
public sealed class AdminActivityController(ActivityQueries activity) : ControllerBase
{
    /// <summary>
    /// Entries of the inclusive cinema days <c>from</c> to <c>to</c> (at most 366 days), newest first, 50 per page.
    /// <c>actor</c> is a user id or <c>system</c>; <c>category</c> is films, screenings, halls, tariffs, coupons,
    /// orders, emails, users or door; <c>before</c> is the <c>next</c> cursor of the previous page.
    /// </summary>
    [HttpGet]
    [ProducesResponseType<ActivityPageDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ActivityPageDto>> List(
        [BindRequired] DateOnly from,
        [BindRequired] DateOnly to,
        string? actor,
        string? category,
        string? before,
        CancellationToken ct)
    {
        if (!SalesRange.TryCreate(from, to, out var error))
        {
            return Bad("Invalid range.", error);
        }

        var system = string.Equals(actor, "system", StringComparison.Ordinal);
        Guid? actorId = null;
        if (!string.IsNullOrEmpty(actor) && !system)
        {
            if (!Guid.TryParse(actor, out var parsed))
            {
                return Bad("Invalid actor.", "The actor must be a user id or \"system\".");
            }

            actorId = parsed;
        }

        IReadOnlyList<string>? codes = null;
        if (!string.IsNullOrEmpty(category))
        {
            codes = ActivityActions.ForCategory(category);
            if (codes is null)
            {
                return Bad("Invalid category.", $"Unknown category \"{category}\".");
            }
        }

        ActivityQueries.Cursor? cursor = null;
        if (!string.IsNullOrEmpty(before))
        {
            if (!ActivityQueries.TryDecode(before, out var decoded))
            {
                return Bad("Invalid cursor.", "The before cursor is not valid.");
            }

            cursor = decoded;
        }

        return Ok(await activity.PageAsync(from, to, actorId, system, codes, cursor, ct));
    }

    private ObjectResult Bad(string title, string? detail) =>
        Problem(statusCode: StatusCodes.Status400BadRequest, title: title, detail: detail);
}
