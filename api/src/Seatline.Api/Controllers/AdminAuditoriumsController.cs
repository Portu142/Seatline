using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;

namespace Seatline.Api.Controllers;

/// <summary>
/// Box office management of the halls. A refusal is a 409 with a <c>reason</c>: <c>name_taken</c>,
/// <c>has_screenings</c>, <c>has_upcoming_screenings</c>, <c>last_active</c> or <c>too_many</c>.
/// </summary>
[ApiController]
[Authorize(Policy = AuthPolicies.Admin)]
[Route("api/admin/auditoriums")]
[Produces("application/json")]
public sealed class AdminAuditoriumsController(HallChanges halls) : ControllerBase
{
    /// <summary>Every hall, inactive ones included, in the natural order of their names.</summary>
    [HttpGet]
    [ProducesResponseType<HallDto[]>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<HallDto>>> List(CancellationToken ct) => Ok(await halls.ListAsync(ct));

    [HttpGet("{id:guid}")]
    [ProducesResponseType<HallDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<HallDto>> Get(Guid id, CancellationToken ct) =>
        await halls.FindAsync(id, ct) is { } hall ? hall : Refused(HallRefusal.NotFound);

    /// <summary>
    /// Creates an active hall. The empty lines and columns around the plan are removed and the seats are named here.
    /// 409 <c>name_taken</c> or <c>too_many</c>.
    /// </summary>
    [HttpPost]
    [ProducesResponseType<HallDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<HallDto>> Create(SaveHallRequest request, CancellationToken ct)
    {
        var (name, plan) = await ReadAsync(request, ct);
        if (plan is null)
        {
            return ValidationProblem(ModelState);
        }

        var result = await halls.CreateAsync(User, name, plan, ct);
        return result is { Refusal: null, Hall: { } hall }
            ? CreatedAtAction(nameof(Get), new { id = hall.Id }, hall)
            : Answer(result);
    }

    /// <summary>
    /// Saves the name and the plan, both or neither. A changed plan gets new seats, so it is refused once the hall has
    /// had a screening (409 <c>has_screenings</c>); the name cannot change while it has upcoming ones (409
    /// <c>has_upcoming_screenings</c>). Also 409 <c>name_taken</c>.
    /// </summary>
    [HttpPut("{id:guid}")]
    [ProducesResponseType<HallDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<HallDto>> Update(Guid id, SaveHallRequest request, CancellationToken ct)
    {
        var (name, plan) = await ReadAsync(request, ct);
        return plan is null
            ? ValidationProblem(ModelState)
            : Answer(await halls.UpdateAsync(User, id, name, plan, ct));
    }

    /// <summary>Closes the hall to new screenings; those already scheduled go on. 409 <c>last_active</c>.</summary>
    [HttpPost("{id:guid}/deactivate")]
    [ProducesResponseType<HallDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<HallDto>> Deactivate(Guid id, CancellationToken ct) =>
        Answer(await halls.SetActiveAsync(User, id, false, ct));

    [HttpPost("{id:guid}/activate")]
    [ProducesResponseType<HallDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<HallDto>> Activate(Guid id, CancellationToken ct) =>
        Answer(await halls.SetActiveAsync(User, id, true, ct));

    /// <summary>Deletes a hall that never had a screening. 409 <c>has_screenings</c> or <c>last_active</c>.</summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
        (await halls.DeleteAsync(User, id, ct)).Refusal is { } refusal ? Refused(refusal) : NoContent();

    /// <summary>The name as stored and the plan trimmed; without a plan, every broken rule is in the model state.</summary>
    private async Task<(string Name, HallPlan? Plan)> ReadAsync(SaveHallRequest request, CancellationToken ct)
    {
        var name = await halls.ComposeAsync(HallNames.Normalize(request.Name), ct);
        if (HallNames.Check(name) is { } nameError)
        {
            ModelState.AddModelError(nameof(SaveHallRequest.Name), nameError);
        }

        if (!HallPlan.TryParse(request.Plan, out var plan, out var planError))
        {
            ModelState.AddModelError(nameof(SaveHallRequest.Plan), planError);
        }

        return (name, ModelState.IsValid ? plan : null);
    }

    private ActionResult<HallDto> Answer(HallResult result) =>
        result.Refusal is { } refusal ? Refused(refusal) : result.Hall!;

    private ObjectResult Refused(HallRefusal refusal) => refusal switch
    {
        HallRefusal.NotFound => Problem(statusCode: StatusCodes.Status404NotFound, title: "Hall not found."),
        HallRefusal.NameTaken => Conflict(
            "name_taken", "Hall name taken.", "Another hall already has this name."),
        HallRefusal.HasScreenings => Conflict(
            "has_screenings", "Hall has screenings.",
            "A hall that has or had screenings keeps its plan and cannot be deleted. It can be deactivated."),
        HallRefusal.HasUpcomingScreenings => Conflict(
            "has_upcoming_screenings", "Hall has upcoming screenings.",
            "Its name cannot change until its upcoming screenings are over."),
        HallRefusal.LastActive => Conflict(
            "last_active", "Last active hall.", "The cinema needs at least one active hall."),
        HallRefusal.TooMany => Conflict(
            "too_many", "Too many halls.", $"A cinema can have at most {HallChanges.MaxHalls} halls."),
        _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, null),
    };

    private ObjectResult Conflict(string reason, string title, string detail)
    {
        var problem = ProblemDetailsFactory.CreateProblemDetails(
            HttpContext, StatusCodes.Status409Conflict, title, detail: detail);
        problem.Extensions["reason"] = reason;
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status409Conflict };
    }
}
