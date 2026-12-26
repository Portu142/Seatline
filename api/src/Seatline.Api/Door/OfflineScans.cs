using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using Seatline.Api.Activity;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Reservations;
using Seatline.Api.Tickets;

namespace Seatline.Api.Door;

/// <summary>
/// Receives the admissions a phone made without a connection. The people are already inside, so a scan is never refused
/// for its time or its order: it marks the ticket used or, if it should not have been let in, is kept as an
/// <see cref="OfflineConflict"/> with its activity line. Each scan has a transaction of its own that holds its ticket's
/// row, which is also what an online check of the ticket waits for.
///
/// A scan is looked up by its id before the status of anything, so sending it again, or after an online check whose
/// answer was lost, finds what it did the first time. Sendings that share an id go one after the other
/// (<see cref="LockIdsAsync"/>).
/// </summary>
public sealed class OfflineScans(
    AppDbContext db,
    IServiceScopeFactory scopes,
    TicketCodes codes,
    TimeProvider clock,
    IOccupancyNotifier occupancy,
    IOptions<ScreeningOptions> options,
    RequestLanguage language,
    ILogger<OfflineScans> logger)
{
    /// <summary>Rate-limit policy for sendings, partitioned per signed-in user.</summary>
    public const string RateLimitPolicy = "offline-scans";

    public const int MaxPerSending = 200;

    private const int MaxAttempts = 3;
    private const int MaxConnectionFailuresInARow = 2;

    /// <summary>
    /// The phone waits 30 seconds for the whole sending. After this long no other ticket is waited for: what is left has
    /// no result, and the phone sends it again.
    /// </summary>
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(20);

    /// <summary>How long a ticket that something else keeps locked is waited for while others may be free.</summary>
    private static readonly TimeSpan FirstWait = TimeSpan.FromMilliseconds(100);

    /// <summary>And once the free ones are done.</summary>
    private static readonly TimeSpan LastWait = TimeSpan.FromSeconds(5);

    /// <summary>The longest code an online check takes.</summary>
    private const int MaxCodeLength = 256;

    private const int MaxNameLength = 100;

    /// <summary>Stands for somebody else whose name the phone did not give.</summary>
    private const string Unnamed = "?";

    /// <summary>
    /// Sendings at a time in this process. Each holds a connection while it needs another, so without a limit many at
    /// once could take the whole pool and wait for each other.
    /// </summary>
    private static readonly SemaphoreSlim Turns = new(4, 4);

    /// <summary>What a scan came to; <see cref="Recorded"/> when this sending is the one that wrote it.</summary>
    private sealed record Outcome(OfflineScanResultDto Result, Guid? AdmittedTo = null, bool Recorded = false);

    /// <summary>
    /// The results in the order of the scans. A scan that fails unexpectedly is left out, so there can be fewer results
    /// than scans, and the phone keeps it and sends it again; when none could be handled the failure is thrown. Those of
    /// tickets that are locked are left for the end, so they do not hold up the rest. If the phone hangs up it stops
    /// between two scans.
    /// </summary>
    public async Task<IReadOnlyList<OfflineScanResultDto>> ReceiveAsync(
        IReadOnlyList<OfflineScanDto> scans, Guid senderId, CancellationToken ct)
    {
        await Turns.WaitAsync(ct);
        try
        {
            return await ReceiveInTurnAsync(scans, senderId, ct);
        }
        finally
        {
            Turns.Release();
        }
    }

    private async Task<IReadOnlyList<OfflineScanResultDto>> ReceiveInTurnAsync(
        IReadOnlyList<OfflineScanDto> scans, Guid senderId, CancellationToken ct)
    {
        var ids = scans.Select(s => s.Id).Distinct().ToArray();
        await using var scope = scopes.CreateAsyncScope();
        await using var locks = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var held = await locks.Database.BeginTransactionAsync(ct);
        await LockIdsAsync(locks, ids, ct);

        var sender = new ActivityActor(senderId, await NameOfAsync(senderId, ct));

        // One read of the whole table for the sending, since no index has the scan ids. It stays true: other sendings
        // of these ids wait, and this one adds its own.
        var used = await db.Tickets
            .Where(t => t.UsedScanId != null && ids.Contains(t.UsedScanId.Value))
            .Select(t => t.UsedScanId!.Value)
            .ToHashSetAsync(ct);

        var results = new OfflineScanResultDto?[scans.Count];
        var admittedTo = new HashSet<Guid>();
        var sentFor = new Dictionary<(Guid Id, string Name), List<Guid>>();
        Exception? failure = null;
        var connectionFailures = 0;
        var started = Stopwatch.GetTimestamp();
        try
        {
            var locked = new List<int>();
            var lockedCodes = new HashSet<string>();
            for (var i = 0; i < scans.Count && !IsGone(); i++)
            {
                // Two scans of a ticket keep their order: the first one is who went in.
                var code = scans[i].Code.Trim();
                if (lockedCodes.Contains(code) || !await HandleAsync(i, FirstWait, mayWait: true))
                {
                    lockedCodes.Add(code);
                    locked.Add(i);
                }
            }

            foreach (var i in locked)
            {
                var left = Budget - Stopwatch.GetElapsedTime(started);
                if (left < FirstWait || IsGone())
                {
                    logger.LogWarning(
                        "Offline scans left for the next sending, their tickets are locked: {ScanIds}.",
                        string.Join(", ", locked.Skip(locked.IndexOf(i)).Select(l => scans[l].Id)));
                    break;
                }

                await HandleAsync(i, left < LastWait ? left : LastWait, mayWait: false);
            }
        }
        finally
        {
            // Whatever was recorded is committed, so this is done even if the phone is gone.
            await LogSentForAsync(sender, sentFor);
            await NotifyOccupancyAsync(admittedTo);
        }

        OfflineScanResultDto[] handled = [.. results.OfType<OfflineScanResultDto>()];
        return handled.Length == 0 && failure is not null
            ? throw new InvalidOperationException("None of the offline scans could be handled.", failure)
            : handled;

        // Two in a row are taken for a database that is gone: the next ones would fail too, each after its own wait.
        bool IsGone() => connectionFailures == MaxConnectionFailuresInARow;

        // False when the ticket is locked and the scan can wait for the end.
        async Task<bool> HandleAsync(int index, TimeSpan lockWait, bool mayWait)
        {
            ct.ThrowIfCancellationRequested();
            var scan = scans[index];
            var reportedBy = scan.ScannedById == senderId ? null : ReportedName(scan.ScannedByName);
            Outcome outcome;
            try
            {
                outcome = await ReceiveOneAsync(scan, sender, reportedBy, used, lockWait);
            }
            catch (Exception e) when (mayWait && PostgresErrors.IsLockTimeout(e))
            {
                failure = e;
                connectionFailures = 0;
                return false;
            }
            catch (Exception e)
            {
                logger.LogError(e, "Receiving the offline scan {ScanId} failed.", scan.Id);
                failure = e;

                // A ticket that something else keeps locked is not one of them: the database said so.
                connectionFailures = IsConnectionFailure(e) ? connectionFailures + 1 : 0;
                return true;
            }

            connectionFailures = 0;
            results[index] = outcome.Result;
            if (outcome.AdmittedTo is { } screeningId)
            {
                used.Add(scan.Id);
                admittedTo.Add(screeningId);
            }

            if (outcome.Recorded && reportedBy is not null)
            {
                var person = (scan.ScannedById, reportedBy);
                if (!sentFor.TryGetValue(person, out var recorded))
                {
                    sentFor[person] = recorded = [];
                }

                recorded.Add(scan.Id);
            }

            return true;
        }
    }

    /// <summary>
    /// Holds the ids until the transaction of <paramref name="locks"/> ends. That is a connection of its own: each scan
    /// commits by itself on the other one, and locks of a session do not work through a transaction pooler.
    /// </summary>
    private static async Task LockIdsAsync(AppDbContext locks, Guid[] ids, CancellationToken ct)
    {
        // In key order, the one every sending follows, so two of them cannot wait for each other.
        var keys = ids.Select(AdvisoryLocks.OfflineScan).Distinct().Order().ToArray();
        await locks.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(key) FROM unnest({keys}) AS key", ct);
    }

    private async Task<Outcome> ReceiveOneAsync(
        OfflineScanDto scan, ActivityActor sender, string? reportedBy, HashSet<Guid> used, TimeSpan lockWait)
    {
        // An all-zero id is a missing one: it could not be told from the next.
        if (scan.Id == Guid.Empty || scan.Code.Length > MaxCodeLength || !codes.TryVerify(scan.Code.Trim(), out var ticketId))
        {
            return Rejected(scan, reportedBy ?? sender.Name);
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await RecordAsync(scan, ticketId, sender, reportedBy, used, lockWait);
            }
            catch (Exception e) when (attempt < MaxAttempts && PostgresErrors.IsRetryableConflict(e))
            {
                logger.LogInformation("The offline scan {ScanId} collided (attempt {Attempt}); trying again.", scan.Id, attempt);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>
    /// Finds what the scan did before or records it, in one transaction. It is not tied to the request: a scan half done
    /// is worth finishing, and it is short.
    /// </summary>
    private async Task<Outcome> RecordAsync(
        OfflineScanDto scan,
        Guid ticketId,
        ActivityActor sender,
        string? reportedBy,
        HashSet<Guid> used,
        TimeSpan lockWait)
    {
        var scannedBy = reportedBy ?? sender.Name;
        await using var transaction = await db.Database.BeginTransactionAsync(CancellationToken.None);
        var timeout = $"{(int)lockWait.TotalMilliseconds}ms";
        await db.Database.ExecuteSqlAsync($"SELECT set_config('lock_timeout', {timeout}, true)", CancellationToken.None);
        var ticket = (await db.Tickets
            .FromSql($"""SELECT * FROM "Tickets" WHERE "Id" = {ticketId} FOR UPDATE""")
            .ToListAsync(CancellationToken.None))
            .SingleOrDefault();
        if (ticket is null)
        {
            return Rejected(scan, scannedBy);
        }

        var screening = await db.Screenings.AsNoTracking()
            .Where(s => s.Id == ticket.ScreeningId)
            .Select(s => new { s.Status, s.StartsAt, s.Movie.Title, s.Movie.TitleEs })
            .SingleAsync(CancellationToken.None);
        var usedBy = ticket.UsedAt is null
            ? null
            : ticket.UsedReportedBy ?? await NameOfAsync(ticket.UsedByUserId, CancellationToken.None);

        OfflineScanResultDto Result(string result, DateTimeOffset scannedAt, string by, bool withEntry = false) => new(
            scan.Id,
            result,
            new SeatRefDto(ticket.SeatId, ticket.Row, ticket.Number),
            language.Spanish ? screening.TitleEs ?? screening.Title : screening.Title,
            scannedAt,
            by,
            withEntry ? ticket.UsedAt : null,
            withEntry ? usedBy : null);

        // The id first. It is this scan only for the same ticket and screening; otherwise it belongs to another one.
        var ofThisScreening = ticket.ScreeningId == scan.ScreeningId;
        if (ticket.UsedScanId == scan.Id && ofThisScreening)
        {
            return new Outcome(Result(OfflineScanResults.Admitted, ticket.UsedAt!.Value, usedBy!));
        }

        var known = await db.OfflineConflicts.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == scan.Id, CancellationToken.None);
        if (known is not null && known.TicketId == ticket.Id && known.ScreeningId == scan.ScreeningId)
        {
            return new Outcome(Result(ResultOf(known.Kind), known.ScannedAt, known.ScannedBy, withEntry: true));
        }

        if (known is not null || used.Contains(scan.Id))
        {
            return RejectedTicket("its id belongs to another scan");
        }

        // The same order as an online check: cancelled, other screening, already used.
        var cancelled = ticket.Status == TicketStatus.Cancelled || screening.Status == ScreeningStatus.Cancelled;
        if (!cancelled && !ofThisScreening)
        {
            return RejectedTicket("the ticket is of another screening");
        }

        var now = clock.GetUtcNow();
        var scannedAt = Corrected(
            scan.ScannedAt, screening.StartsAt.AddMinutes(-options.Value.DoorOpensMinutesBefore), now);
        if (!cancelled && ticket.Status == TicketStatus.Valid)
        {
            ticket.Status = TicketStatus.Used;
            ticket.UsedAt = scannedAt;
            ticket.UsedByUserId = sender.Id;
            ticket.UsedScanId = scan.Id;
            ticket.UsedReportedBy = reportedBy;
            await SaveAsync();
            logger.LogInformation(
                "Ticket {TicketId} admitted offline to screening {ScreeningId}, sent by {StaffUserId}.",
                ticket.Id, ticket.ScreeningId, sender.Id);
            return new Outcome(
                Result(OfflineScanResults.Admitted, scannedAt, scannedBy), ticket.ScreeningId, Recorded: true);
        }

        var line = new Dictionary<string, object?>
        {
            ["row"] = ticket.Row,
            ["number"] = ticket.Number,
            ["scannedAt"] = scannedAt,
            ["scannedBy"] = scannedBy,
            ["usedAt"] = ticket.UsedAt,
            ["usedBy"] = usedBy,
        };
        if (!ofThisScreening)
        {
            // Where the person was let in. The phone says which, so it may be none.
            var scanned = await db.Screenings.AsNoTracking()
                .Where(s => s.Id == scan.ScreeningId)
                .Select(s => new { s.Movie.Title, s.StartsAt })
                .SingleOrDefaultAsync(CancellationToken.None);
            line["scannedScreening"] = new
            {
                id = scan.ScreeningId,
                movieTitle = scanned?.Title,
                startsAt = scanned?.StartsAt,
            };
        }

        var kind = cancelled ? OfflineConflictKinds.Cancelled : OfflineConflictKinds.Repeated;
        db.OfflineConflicts.Add(new OfflineConflict
        {
            Id = scan.Id,
            TicketId = ticket.Id,
            ScreeningId = scan.ScreeningId,
            Kind = kind,
            ScannedAt = scannedAt,
            ScannedBy = scannedBy,
            SentByUserId = sender.Id!.Value,
            ReceivedAt = now,
        });
        ActivityLog.Add(
            db,
            sender,
            cancelled ? ActivityActions.DoorCancelled : ActivityActions.DoorRepeated,
            ticket.ScreeningId,
            screening.Title,
            line,
            now);
        await SaveAsync();
        return new Outcome(Result(ResultOf(kind), scannedAt, scannedBy, withEntry: true), Recorded: true);

        // Somebody may be inside with this ticket and nothing else says so: the log is its only trace.
        Outcome RejectedTicket(string reason)
        {
            logger.LogWarning(
                "Offline scan {ScanId} of ticket {TicketId}, sent by {StaffUserId}, rejected: {Reason}.",
                scan.Id, ticket.Id, sender.Id, reason);
            return new Outcome(Result(OfflineScanResults.Rejected, scan.ScannedAt, scannedBy));
        }

        async Task SaveAsync()
        {
            await db.SaveChangesAsync(CancellationToken.None);
            await transaction.CommitAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// The time to record: one in the future becomes <paramref name="now"/> and one before the door opened becomes the
    /// opening, unless that is still to come (the screening was moved after the scan). Cut to the microseconds the
    /// database keeps, so the first answer is the same as the next ones.
    /// </summary>
    private static DateTimeOffset Corrected(DateTimeOffset scannedAt, DateTimeOffset opensAt, DateTimeOffset now)
    {
        var time = scannedAt > now ? now : scannedAt;
        if (time < opensAt && opensAt <= now)
        {
            time = opensAt;
        }

        return new DateTimeOffset(time.UtcTicks - (time.UtcTicks % TimeSpan.TicksPerMicrosecond), TimeSpan.Zero);
    }

    /// <summary>The name the phone gave, made to fit its column: no control characters and no half of a character.</summary>
    private static string ReportedName(string name)
    {
        var clean = string.Concat(name.Where(c => !char.IsControl(c))).Trim();
        if (clean.Length > MaxNameLength)
        {
            clean = clean[..(char.IsHighSurrogate(clean[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength)].TrimEnd();
        }

        return clean.Length == 0 ? Unnamed : clean;
    }

    private static string ResultOf(string conflictKind) =>
        conflictKind == OfflineConflictKinds.Cancelled ? OfflineScanResults.Cancelled : OfflineScanResults.Repeated;

    private static Outcome Rejected(OfflineScanDto scan, string scannedBy) =>
        new(new OfflineScanResultDto(
            scan.Id, OfflineScanResults.Rejected, null, null, scan.ScannedAt, scannedBy, null, null));

    /// <summary>The database could not be reached or did not answer, as opposed to refusing a statement.</summary>
    private static bool IsConnectionFailure(Exception e)
    {
        for (var current = e; current is not null; current = current.InnerException)
        {
            if (current is NpgsqlException)
            {
                return current is not PostgresException;
            }
        }

        return false;
    }

    private async Task<string> NameOfAsync(Guid? userId, CancellationToken ct) =>
        await db.Users.Where(u => u.Id == userId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct) ?? "";

    /// <summary>
    /// One line per person whose scans this sending recorded. They are committed already and each names that person, so
    /// failing to write the summary does not fail the sending: the log then names the scans. Known limit: if the process
    /// dies between the scans and this, the summary is lost, since sending them again records nothing new.
    /// </summary>
    private async Task LogSentForAsync(ActivityActor sender, Dictionary<(Guid Id, string Name), List<Guid>> sentFor)
    {
        if (sentFor.Count == 0)
        {
            return;
        }

        try
        {
            var now = clock.GetUtcNow();
            foreach (var ((_, name), recorded) in sentFor)
            {
                ActivityLog.Add(db, sender, ActivityActions.DoorSentFor, null, name, new { count = recorded.Count }, now);
            }

            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception e)
        {
            logger.LogError(
                e,
                "The activity line of the offline scans sent by {StaffUserId} for others was not saved. Scans: {ScanIds}.",
                sender.Id,
                string.Join(", ", sentFor.Values.SelectMany(recorded => recorded)));
        }
    }

    private async Task NotifyOccupancyAsync(IEnumerable<Guid> screeningIds)
    {
        foreach (var screeningId in screeningIds)
        {
            try
            {
                await occupancy.NotifyAsync(screeningId, CancellationToken.None);
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Notifying the occupancy of screening {ScreeningId} failed.", screeningId);
            }
        }
    }
}
