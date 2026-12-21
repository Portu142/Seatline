using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Seatline.Api.Activity;
using Seatline.Api.Auth;
using Seatline.Api.Data;
using Seatline.Api.Emails;
using Seatline.Api.Tickets;

namespace Seatline.Api.Controllers;

/// <summary>The emails that failed or are being retried, and the retry of a failed cancellation notice.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.Admin)]
[Route("api/admin/emails")]
[Produces("application/json")]
public sealed class AdminEmailsController(AdminEmailQueries emails, AppDbContext db) : ControllerBase
{
    /// <summary>
    /// Every Failed email and every Pending one that has been tried, newest first, 50 per page; <c>before</c> is the
    /// <c>next</c> cursor of the previous page (a malformed one is a 400). <c>failedNotices</c> counts every failed
    /// cancellation notice, not only this page's.
    /// </summary>
    [HttpGet]
    [ProducesResponseType<AdminEmailPageDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<AdminEmailPageDto>> List(string? before, CancellationToken ct)
    {
        AdminEmailQueries.Cursor? cursor = null;
        if (!string.IsNullOrEmpty(before))
        {
            if (!AdminEmailQueries.TryDecode(before, out var decoded))
            {
                return Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Invalid cursor.",
                    detail: "The before cursor is not valid.");
            }

            cursor = decoded;
        }

        return Ok(await emails.PageAsync(cursor, ct));
    }

    /// <summary>How many cancellation notices could not be delivered (for the badge of the tab).</summary>
    [HttpGet("count")]
    [ProducesResponseType<FailedNoticesDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<FailedNoticesDto>> Count(CancellationToken ct) =>
        new FailedNoticesDto(await emails.FailedNoticesAsync(ct));

    /// <summary>The stored email of any kind and state with its QR images; 404 when unknown or never rendered.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<OrderEmailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<OrderEmailDto>> View(
        Guid id, [FromServices] TicketDocuments documents, [FromServices] QrImages qr, CancellationToken ct) =>
        await emails.ViewAsync(id, documents, qr, ct) is { } email
            ? email
            : Problem(statusCode: StatusCodes.Status404NotFound, title: "Email not found.");

    /// <summary>
    /// Queues a Failed cancellation notice again (204). An unknown id is a 404; any other refusal a 409 whose
    /// <c>reason</c> is <c>email_not_failed</c>, <c>not_a_cancellation</c> or <c>email_disabled</c> (sending is off).
    /// </summary>
    [HttpPost("{id:guid}/retry")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Retry(Guid id, CancellationToken ct)
    {
        var actor = await ActivityLog.ActorAsync(db, User, ct);
        var refusal = await emails.RetryAsync(id, actor, ct);
        if (refusal is null)
        {
            return NoContent();
        }

        if (refusal == EmailRetryRefusals.NotFound)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "Email not found.");
        }

        var problem = ProblemDetailsFactory.CreateProblemDetails(
            HttpContext, StatusCodes.Status409Conflict, "Email cannot be retried.");
        problem.Extensions["reason"] = refusal;
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status409Conflict };
    }
}
