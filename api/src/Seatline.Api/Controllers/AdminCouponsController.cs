using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Activity;
using Seatline.Api.Auth;
using Seatline.Api.Data;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;

namespace Seatline.Api.Controllers;

/// <summary>Box office management of discount coupons.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.Admin)]
[Route("api/admin/coupons")]
public sealed partial class AdminCouponsController(AppDbContext db, CouponRules rules, TimeProvider clock) : ControllerBase
{
    [GeneratedRegex("^[A-Z0-9-]{3,20}$")]
    private static partial Regex CodePattern();

    [HttpGet]
    [ProducesResponseType<AdminCouponDto[]>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AdminCouponDto>>> List(CancellationToken ct)
    {
        var coupons = await db.Coupons.AsNoTracking().OrderBy(c => c.Code).ToListAsync(ct);
        var uses = await rules.ActiveUses().AsNoTracking()
            .GroupBy(o => o.CouponId!.Value)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        return coupons.Select(c => ToDto(c, uses.GetValueOrDefault(c.Id))).ToList();
    }

    [HttpPost]
    [ProducesResponseType<AdminCouponDto>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AdminCouponDto>> Create(CouponRequest request, CancellationToken ct)
    {
        if (Validate(request) is not { } terms)
        {
            return ValidationProblem(ModelState);
        }

        if (await db.Coupons.AnyAsync(c => c.Code == terms.Code, ct))
        {
            return DuplicateProblem();
        }

        var coupon = new Coupon
        {
            Id = Guid.NewGuid(),
            Active = true,
            CreatedAt = clock.GetUtcNow(),
        };
        Apply(coupon, terms, request);
        db.Coupons.Add(coupon);
        ActivityLog.Add(
            db, await ActivityLog.ActorAsync(db, User, ct), ActivityActions.CouponCreated, coupon.Id, coupon.Code, null, coupon.CreatedAt);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (PostgresErrors.IsUniqueViolation(e))
        {
            return DuplicateProblem();
        }

        return CreatedAtAction(nameof(List), null, ToDto(coupon, 0));
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType<AdminCouponDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AdminCouponDto>> Update(Guid id, CouponRequest request, CancellationToken ct)
    {
        if (Validate(request) is not { } terms)
        {
            return ValidationProblem(ModelState);
        }

        var coupon = await db.Coupons.FindAsync([id], ct);
        if (coupon is null)
        {
            return NotFoundProblem();
        }

        var uses = await rules.ActiveUses(id).CountAsync(ct);
        if (uses > 0 && (coupon.Code != terms.Code || coupon.Kind != terms.Kind || coupon.Value != terms.Value))
        {
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Coupon terms are locked.",
                detail: "The code, kind and value cannot change once the coupon has been used.");
        }

        if (coupon.Code != terms.Code && await db.Coupons.AnyAsync(c => c.Code == terms.Code, ct))
        {
            return DuplicateProblem();
        }

        var before = Snapshot(coupon);
        Apply(coupon, terms, request);
        var changes = Diff(before, Snapshot(coupon));
        if (changes.Count > 0)
        {
            ActivityLog.Add(
                db, await ActivityLog.ActorAsync(db, User, ct), ActivityActions.CouponUpdated, coupon.Id, coupon.Code, new { changes }, clock.GetUtcNow());
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (PostgresErrors.IsUniqueViolation(e))
        {
            return DuplicateProblem();
        }

        return ToDto(coupon, uses);
    }

    [HttpPost("{id:guid}/deactivate")]
    [ProducesResponseType<AdminCouponDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<ActionResult<AdminCouponDto>> Deactivate(Guid id, CancellationToken ct) => SetActiveAsync(id, false, ct);

    [HttpPost("{id:guid}/activate")]
    [ProducesResponseType<AdminCouponDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<ActionResult<AdminCouponDto>> Activate(Guid id, CancellationToken ct) => SetActiveAsync(id, true, ct);

    private async Task<ActionResult<AdminCouponDto>> SetActiveAsync(Guid id, bool active, CancellationToken ct)
    {
        var coupon = await db.Coupons.FindAsync([id], ct);
        if (coupon is null)
        {
            return NotFoundProblem();
        }

        coupon.Active = active;
        if (db.Entry(coupon).Property(c => c.Active).IsModified)
        {
            ActivityLog.Add(
                db,
                await ActivityLog.ActorAsync(db, User, ct),
                active ? ActivityActions.CouponActivated : ActivityActions.CouponDeactivated,
                coupon.Id,
                coupon.Code,
                null,
                clock.GetUtcNow());
        }

        await db.SaveChangesAsync(ct);
        return ToDto(coupon, await rules.ActiveUses(id).CountAsync(ct));
    }

    private ObjectResult NotFoundProblem() =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "Coupon not found.");

    private ObjectResult DuplicateProblem() =>
        Problem(statusCode: StatusCodes.Status409Conflict, title: "Coupon code already exists.");

    private sealed record Terms(string Code, CouponKind Kind, decimal Value);

    /// <summary>Normalizes then validates; on failure fills <see cref="ControllerBase.ModelState"/> and returns null.</summary>
    private Terms? Validate(CouponRequest request)
    {
        var code = CouponRules.Normalize(request.Code ?? "");
        if (!CodePattern().IsMatch(code))
        {
            ModelState.AddModelError(nameof(CouponRequest.Code), "Code must be 3 to 20 letters, digits or hyphens.");
        }

        var parsed = ParseKind(request.Kind);
        if (parsed is not { } kind)
        {
            ModelState.AddModelError(nameof(CouponRequest.Kind), "Kind must be Percent or Amount.");
        }
        else if (kind == CouponKind.Percent && (request.Value != decimal.Truncate(request.Value) || request.Value is < 1 or > 90))
        {
            ModelState.AddModelError(nameof(CouponRequest.Value), "A percentage must be a whole number from 1 to 90.");
        }
        else if (kind == CouponKind.Amount
            && (request.Value is < 0.50m or > 50.00m || decimal.Round(request.Value, 2) != request.Value))
        {
            ModelState.AddModelError(nameof(CouponRequest.Value), "An amount must be from 0.50 to 50.00 euros.");
        }

        return ModelState.IsValid
            ? new Terms(code, parsed!.Value, request.Value)
            : null;
    }

    /// <summary>Only the two names, any case; no numbers and no comma lists.</summary>
    private static CouponKind? ParseKind(string? kind) => kind?.Trim().ToLowerInvariant() switch
    {
        "percent" => CouponKind.Percent,
        "amount" => CouponKind.Amount,
        _ => null,
    };

    private sealed record Fields(string Code, string Kind, decimal Value, int MaxUses, DateOnly? ExpiresOn);

    private static Fields Snapshot(Coupon c) => new(c.Code, c.Kind.ToString(), c.Value, c.MaxUses, c.ExpiresOn);

    private static IReadOnlyList<ActivityChange> Diff(Fields before, Fields after) =>
        ActivityLog.Diff(
            ("code", before.Code, after.Code, false),
            ("kind", before.Kind, after.Kind, false),
            ("value", before.Value, after.Value, false),
            ("maxUses", before.MaxUses, after.MaxUses, false),
            ("expiresOn", before.ExpiresOn?.ToString("yyyy-MM-dd"), after.ExpiresOn?.ToString("yyyy-MM-dd"), false));

    private static void Apply(Coupon coupon, Terms terms, CouponRequest request)
    {
        coupon.Code = terms.Code;
        coupon.Kind = terms.Kind;
        coupon.Value = terms.Value;
        coupon.MaxUses = request.MaxUses;
        coupon.ExpiresOn = request.ExpiresOn;
    }

    private static AdminCouponDto ToDto(Coupon c, int uses) =>
        new(c.Id, c.Code, c.Kind.ToString(), c.Value, c.MaxUses, uses, c.ExpiresOn, c.Active);
}
