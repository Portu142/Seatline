using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Activity;
using Seatline.Api.Auth;
using Seatline.Api.Data;
using Seatline.Api.Pricing;

namespace Seatline.Api.Controllers;

/// <summary>Box office management of ticket types (tariffs).</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.Admin)]
[Route("api/admin/ticket-types")]
public sealed class AdminTicketTypesController(AppDbContext db, TimeProvider clock) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<AdminTicketTypeDto[]>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AdminTicketTypeDto>>> List(CancellationToken ct) =>
        await db.TicketTypes.AsNoTracking()
            .OrderBy(t => t.SortOrder).ThenBy(t => t.Name)
            .Select(t => new AdminTicketTypeDto(
                t.Id, t.Name, t.NameEs, t.DiscountPercent, t.RequiresProof, t.IsDefault, t.Active, t.SortOrder))
            .ToListAsync(ct);

    [HttpPost]
    [ProducesResponseType<AdminTicketTypeDto>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<AdminTicketTypeDto>> Create(TicketTypeRequest request, CancellationToken ct)
    {
        if (NameError(request) is { } error)
        {
            return error;
        }

        var type = new TicketType
        {
            Id = Guid.NewGuid(),
            IsDefault = false,
            Active = true,
            CreatedAt = clock.GetUtcNow(),
        };
        Apply(type, request);
        db.TicketTypes.Add(type);
        ActivityLog.Add(
            db, await ActivityLog.ActorAsync(db, User, ct), ActivityActions.TariffCreated, type.Id, type.Name, null, type.CreatedAt);
        await db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(List), null, ToDto(type));
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType<AdminTicketTypeDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AdminTicketTypeDto>> Update(Guid id, TicketTypeRequest request, CancellationToken ct)
    {
        if (NameError(request) is { } error)
        {
            return error;
        }

        var type = await db.TicketTypes.FindAsync([id], ct);
        if (type is null)
        {
            return NotFoundProblem();
        }

        if (type.IsDefault && request.DiscountPercent != 0)
        {
            return DefaultFixedProblem();
        }

        var before = Snapshot(type);
        Apply(type, request);
        var changes = Diff(before, Snapshot(type));
        if (changes.Count > 0)
        {
            ActivityLog.Add(
                db, await ActivityLog.ActorAsync(db, User, ct), ActivityActions.TariffUpdated, type.Id, type.Name, new { changes }, clock.GetUtcNow());
        }

        await db.SaveChangesAsync(ct);
        return ToDto(type);
    }

    [HttpPost("{id:guid}/deactivate")]
    [ProducesResponseType<AdminTicketTypeDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AdminTicketTypeDto>> Deactivate(Guid id, CancellationToken ct)
    {
        var type = await db.TicketTypes.FindAsync([id], ct);
        if (type is null)
        {
            return NotFoundProblem();
        }

        if (type.IsDefault)
        {
            return DefaultFixedProblem();
        }

        type.Active = false;
        await RecordActiveAsync(type, ActivityActions.TariffDeactivated, ct);
        await db.SaveChangesAsync(ct);
        return ToDto(type);
    }

    [HttpPost("{id:guid}/activate")]
    [ProducesResponseType<AdminTicketTypeDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminTicketTypeDto>> Activate(Guid id, CancellationToken ct)
    {
        var type = await db.TicketTypes.FindAsync([id], ct);
        if (type is null)
        {
            return NotFoundProblem();
        }

        type.Active = true;
        await RecordActiveAsync(type, ActivityActions.TariffActivated, ct);
        await db.SaveChangesAsync(ct);
        return ToDto(type);
    }

    private async Task RecordActiveAsync(TicketType type, string action, CancellationToken ct)
    {
        if (db.Entry(type).Property(t => t.Active).IsModified)
        {
            ActivityLog.Add(db, await ActivityLog.ActorAsync(db, User, ct), action, type.Id, type.Name, null, clock.GetUtcNow());
        }
    }

    private ObjectResult NotFoundProblem() =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "Ticket type not found.");

    private ObjectResult DefaultFixedProblem() =>
        Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Default ticket type is fixed.",
            detail: "The default ticket type has no discount and cannot be deactivated.");

    /// <summary>A name of only spaces passes the length attributes but is no name.</summary>
    private ActionResult? NameError(TicketTypeRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.Name))
        {
            return null;
        }

        ModelState.AddModelError(nameof(TicketTypeRequest.Name), "Name is required.");
        return ValidationProblem(ModelState);
    }

    private sealed record Fields(string Name, string NameEs, int DiscountPercent, bool RequiresProof, int SortOrder);

    private static Fields Snapshot(TicketType t) => new(t.Name, t.NameEs, t.DiscountPercent, t.RequiresProof, t.SortOrder);

    private static IReadOnlyList<ActivityChange> Diff(Fields before, Fields after) =>
        ActivityLog.Diff(
            ("name", before.Name, after.Name, false),
            ("nameEs", before.NameEs, after.NameEs, false),
            ("discountPercent", before.DiscountPercent, after.DiscountPercent, false),
            ("requiresProof", before.RequiresProof, after.RequiresProof, false),
            ("sortOrder", before.SortOrder, after.SortOrder, false));

    private static void Apply(TicketType type, TicketTypeRequest request)
    {
        type.Name = request.Name.Trim();
        type.NameEs = request.NameEs?.Trim() ?? "";
        type.DiscountPercent = request.DiscountPercent;
        type.RequiresProof = request.RequiresProof;
        type.SortOrder = request.SortOrder;
    }

    private static AdminTicketTypeDto ToDto(TicketType t) =>
        new(t.Id, t.Name, t.NameEs, t.DiscountPercent, t.RequiresProof, t.IsDefault, t.Active, t.SortOrder);
}
