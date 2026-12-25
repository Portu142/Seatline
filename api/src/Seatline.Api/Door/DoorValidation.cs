using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Reservations;
using Seatline.Api.Tickets;

namespace Seatline.Api.Door;

/// <summary>
/// Validates a ticket code at the door of one screening. A ticket is accepted by a single conditional UPDATE (Valid
/// and of this screening → Used, with time and staff), so concurrent scans of one code accept it exactly once and no
/// lock is taken. Admissions made without a connection come in through <see cref="OfflineScans"/>, the only other path
/// that marks a ticket used. When the update changes nothing, the ticket is read
/// to explain why, in this order: unknown, cancelled, other screening, already used. A used
/// ticket whose <see cref="Ticket.UsedScanId"/> is the id sent is the same scan again (its answer was lost), so it is
/// answered as admitted. Before the door opens for the screening (<see cref="ScreeningOptions.DoorOpensMinutesBefore"/>)
/// nothing is accepted: a good ticket of this screening gets <see cref="NotValidReasons.NotOpenYet"/> with the opening
/// time and stays valid.
/// </summary>
public sealed class DoorValidation(
    AppDbContext db,
    TicketCodes codes,
    TimeProvider clock,
    IOccupancyNotifier occupancy,
    IOptions<ScreeningOptions> options,
    RequestLanguage language,
    ILogger<DoorValidation> logger)
{
    /// <summary>Rate-limit policy for door scans, partitioned per signed-in user.</summary>
    public const string RateLimitPolicy = "door";

    private const int MaxAttempts = 3;

    /// <summary>The verdict for <paramref name="code"/>; null when the screening does not exist or is not Scheduled.</summary>
    public async Task<TicketVerdictDto?> ValidateAsync(
        Guid screeningId, string code, Guid staffUserId, CancellationToken ct, Guid? scanId = null)
    {
        var startsAt = await db.Screenings
            .Where(s => s.Id == screeningId && s.Status == ScreeningStatus.Scheduled)
            .Select(s => (DateTimeOffset?)s.StartsAt)
            .SingleOrDefaultAsync(ct);
        if (startsAt is null)
        {
            return null;
        }

        var opensAt = startsAt.Value.AddMinutes(-options.Value.DoorOpensMinutesBefore);
        var notOpenUntil = clock.GetUtcNow() < opensAt ? opensAt : (DateTimeOffset?)null;

        // A scanner or a paste may add spaces or a line break around the code; the code itself is exact.
        if (!codes.TryVerify(code.Trim(), out var ticketId))
        {
            return NotValid(NotValidReasons.Forged);
        }

        for (var attempt = 1; ; attempt++)
        {
            if (await AcceptOrExplainAsync(screeningId, ticketId, staffUserId, scanId, notOpenUntil, ct) is { } verdict)
            {
                return verdict;
            }

            if (attempt == MaxAttempts)
            {
                throw new InvalidOperationException($"Ticket {ticketId} kept changing while it was being validated.");
            }
        }
    }

    /// <summary>
    /// One try: the atomic accept, or the reason it changed nothing. Null when the ticket reads as Valid and of this
    /// screening although the update missed it (it changed in between); the caller tries again. With
    /// <paramref name="notOpenUntil"/> set the door is not open yet: nothing is accepted, only explained.
    /// </summary>
    private async Task<TicketVerdictDto?> AcceptOrExplainAsync(
        Guid screeningId, Guid ticketId, Guid staffUserId, Guid? scanId, DateTimeOffset? notOpenUntil, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var accepted = notOpenUntil is not null ? 0 : await db.Tickets
            .Where(t => t.Id == ticketId && t.Status == TicketStatus.Valid && t.ScreeningId == screeningId)
            .ExecuteUpdateAsync(
                s => s.SetProperty(t => t.Status, TicketStatus.Used)
                    .SetProperty(t => t.UsedAt, now)
                    .SetProperty(t => t.UsedByUserId, staffUserId)
                    .SetProperty(t => t.UsedScanId, scanId),
                ct);

        if (accepted == 1)
        {
            // Committed (the update ran on its own): from here on it no longer matters whether the phone still listens.
            logger.LogInformation(
                "Ticket {TicketId} admitted to screening {ScreeningId} by {StaffUserId}.", ticketId, screeningId, staffUserId);
            await NotifyOccupancyAsync(screeningId);
            return await AdmittedAsync(ticketId, CancellationToken.None);
        }

        var spanish = language.Spanish;
        var ticket = await db.Tickets.AsNoTracking()
            .Where(t => t.Id == ticketId)
            .Join(db.Screenings, t => t.ScreeningId, s => s.Id, (t, s) => new
            {
                t.SeatId,
                t.Row,
                t.Number,
                t.Status,
                t.ScreeningId,
                t.UsedAt,
                t.UsedScanId,
                MovieTitle = spanish ? s.Movie.TitleEs ?? s.Movie.Title : s.Movie.Title,
                s.StartsAt,
                HallName = db.Auditoriums.Where(a => a.Id == s.AuditoriumId).Select(a => a.Name).First(),
                UsedBy = t.UsedReportedBy
                    ?? db.Users.Where(u => u.Id == t.UsedByUserId).Select(u => u.DisplayName).FirstOrDefault(),
            })
            .SingleOrDefaultAsync(ct);

        if (ticket is null)
        {
            return NotValid(NotValidReasons.Unknown);
        }

        var seatRef = new SeatRefDto(ticket.SeatId, ticket.Row, ticket.Number);
        if (ticket.Status == TicketStatus.Cancelled)
        {
            return NotValid(NotValidReasons.Cancelled, seatRef);
        }

        // Checked before "already used": a used ticket of another screening is still the wrong screening.
        if (ticket.ScreeningId != screeningId)
        {
            return NotValid(
                NotValidReasons.OtherScreening,
                seatRef,
                new OtherScreeningDto(ticket.MovieTitle, ticket.StartsAt, ticket.HallName));
        }

        if (ticket.Status == TicketStatus.Used)
        {
            return scanId is not null && ticket.UsedScanId == scanId
                ? await AdmittedAsync(ticketId, ct)
                : new TicketVerdictDto(TicketVerdicts.AlreadyUsed, null, seatRef, ticket.UsedAt, ticket.UsedBy, null);
        }

        return notOpenUntil is { } opensAt
            ? new TicketVerdictDto(TicketVerdicts.NotValid, NotValidReasons.NotOpenYet, seatRef, null, null, null, opensAt)
            : null;
    }

    /// <summary>The answer for a ticket already marked used by this scan. Its seat and type never change.</summary>
    private async Task<TicketVerdictDto> AdmittedAsync(Guid ticketId, CancellationToken ct)
    {
        var admitted = await db.Tickets.AsNoTracking()
            .Where(t => t.Id == ticketId)
            .Join(db.TicketTypes, t => t.TicketTypeId, tt => tt.Id, (t, tt) => new { t.SeatId, t.Row, t.Number, Type = tt })
            .SingleAsync(ct);
        return new TicketVerdictDto(
            TicketVerdicts.Valid,
            null,
            new SeatRefDto(admitted.SeatId, admitted.Row, admitted.Number),
            null,
            null,
            null,
            null,
            new VerdictTicketTypeDto(admitted.Type.NameIn(language.Spanish), admitted.Type.RequiresProof));
    }

    private static TicketVerdictDto NotValid(
        string reason, SeatRefDto? ticket = null, OtherScreeningDto? otherScreening = null) =>
        new(TicketVerdicts.NotValid, reason, ticket, null, null, otherScreening);

    private async Task NotifyOccupancyAsync(Guid screeningId)
    {
        // The ticket is already admitted: a failed notification must not turn that into an error for the door.
        try
        {
            await occupancy.NotifyAsync(screeningId, CancellationToken.None);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Notifying the occupancy of screening {ScreeningId} failed.", screeningId);
        }
    }
}
