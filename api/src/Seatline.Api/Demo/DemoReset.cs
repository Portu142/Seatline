using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Data;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;

namespace Seatline.Api.Demo;

/// <summary>
/// Erases the public demo and seeds it again. It only ever touches a database that carries the <see cref="DemoState"/>
/// mark, and only while <c>Demo:Public</c> is on. One reset at a time, and never during the history seeding
/// (<see cref="RunAloneAsync{T}"/>). While running, requests are paused (<see cref="DemoPause"/>); the history is seeded
/// afterwards, in the background, by <see cref="DemoHistoryService"/>.
/// </summary>
public sealed partial class DemoReset(
    IServiceScopeFactory scopes,
    IOptions<DemoOptions> options,
    DemoPause pause,
    TimeProvider clock,
    ILogger<DemoReset> logger)
{
    /// <summary>Everything a visitor can change. A table in neither list fails a test until it is classified.</summary>
    public static readonly string[] ErasedTables =
    [
        "ActivityEntries",
        "OutgoingEmails",
        "OfflineConflicts",
        "Tickets",
        "Refunds",
        "OrderSeats",
        "Orders",
        "SeatReservations",
        "Screenings",
        "Seats",
        "Auditoriums",
        "Movies",
        "Coupons",
        "TicketTypes",
        "RefreshTokens",
        "AspNetUserTokens",
        "AspNetUserLogins",
        "AspNetUserClaims",
        "AspNetUserRoles",
        "AspNetUsers",
    ];

    /// <summary>The roles and the mark itself.</summary>
    public static readonly string[] KeptTables = ["AspNetRoles", "AspNetRoleClaims", "DemoState"];

    private const int MaxEraseAttempts = 3;

    // No CASCADE: a table that references these and was forgotten makes the statement fail instead of being emptied.
    private static readonly string TruncateSql =
        "TRUNCATE " + string.Join(", ", ErasedTables.Select(table => $"\"{table}\""));

    private readonly SemaphoreSlim _alone = new(1, 1);
    private readonly Channel<bool> _historyWanted =
        Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>A reset on demand that has not erased yet, so the timer retries it. Read and written under the lock.</summary>
    private bool _owed;

    public bool IsPublic => options.Value.Public;

    /// <summary>
    /// Resets the demo when its time has come (or a reset on demand failed before erasing), or else finishes a seeding
    /// that did not. Returns whether it erased. When only the history is unfinished it asks for it again, without pausing
    /// requests. Does nothing without the mark or with the mode off.
    /// </summary>
    public async Task<bool> RunIfDueAsync(CancellationToken ct)
    {
        if (!IsPublic)
        {
            return false;
        }

        return await RunAloneAsync(
            async () =>
            {
                var mark = await ReadMarkAsync(ct);
                if (mark is null)
                {
                    _owed = false;
                    return false;
                }

                var due = _owed || IsDue(mark);
                if (!due && !mark.SeedingPending)
                {
                    if (mark.HistoryPending)
                    {
                        _historyWanted.Writer.TryWrite(true);
                    }

                    return false;
                }

                using (pause.Begin())
                {
                    if (due && !await EraseAsync(onlyIfDue: !_owed, ct))
                    {
                        return false;
                    }

                    if (await SeedAsync(ct))
                    {
                        _historyWanted.Writer.TryWrite(true);
                    }

                    return due;
                }
            },
            ct);
    }

    /// <summary>
    /// Resets the demo now. Throws when it could not erase, or not seed everything; <see cref="RunIfDueAsync"/> then
    /// finishes the job.
    /// </summary>
    public async Task RunNowAsync(CancellationToken ct)
    {
        ThrowIfOff();
        await RunAloneAsync(
            async () =>
            {
                using (pause.Begin())
                {
                    _owed = true;
                    await EraseAsync(onlyIfDue: false, ct);
                    if (!await SeedAsync(ct))
                    {
                        throw new InvalidOperationException(
                            "The demo was erased but not everything could be seeded; it is retried within a minute.");
                    }

                    _historyWanted.Writer.TryWrite(true);
                    return true;
                }
            },
            ct);
    }

    /// <summary>
    /// The seeding of a start in public mode, after the reset if one is due. A reset that fails is left for the timer
    /// and the API serves the data it had; a seeding that throws stops the start, as without the mode.
    /// </summary>
    public Task StartAsync(CancellationToken ct) => RunAloneAsync(
        async () =>
        {
            if (await ReadMarkAsync(ct) is { } mark && IsDue(mark))
            {
                try
                {
                    await EraseAsync(onlyIfDue: true, ct);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    LogStartWithoutReset(logger, e);
                }
            }

            return await SeedAsync(ct);
        },
        ct);

    /// <summary>Runs <paramref name="work"/> while no reset and no other such work is running in this process.</summary>
    public async Task<T> RunAloneAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        await _alone.WaitAsync(ct);
        try
        {
            return await work();
        }
        finally
        {
            _alone.Release();
        }
    }

    /// <summary>Waits for a reset whose history is still to be seeded. False when there will never be one.</summary>
    public async Task<bool> WaitUntilHistoryWantedAsync(CancellationToken ct) =>
        IsPublic && await _historyWanted.Reader.ReadAsync(ct);

    private void ThrowIfOff()
    {
        if (!IsPublic)
        {
            throw new InvalidOperationException("Demo:Public is false, so nothing is erased.");
        }
    }

    private bool IsDue(DemoState mark) => clock.GetUtcNow() >= mark.LastResetAt.AddHours(options.Value.ResetHours);

    private async Task<DemoState?> ReadMarkAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().DemoStates.AsNoTracking()
            .SingleOrDefaultAsync(ct);
    }

    /// <summary>
    /// Empties the demo and puts the default tariffs and the demo halls back in one transaction, and notes that seeding
    /// is pending. A request that was already running can deadlock with it: then PostgreSQL ends one of the two, and if
    /// it is this one, it starts again.
    /// </summary>
    private async Task<bool> EraseAsync(bool onlyIfDue, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var erased = await EraseOnceAsync(onlyIfDue, ct);
                _owed = false;
                return erased;
            }
            catch (Exception e) when (attempt < MaxEraseAttempts && PostgresErrors.IsRetryableConflict(e))
            {
                LogEraseConflict(logger, attempt);
            }
        }
    }

    private async Task<bool> EraseOnceAsync(bool onlyIfDue, CancellationToken ct)
    {
        ThrowIfOff();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '10s'", ct);
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.DemoReset(), ct);

        // A change to a hall that is under way ends first, instead of colliding with the erase.
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HallChanges(), ct);

        // The mark decides here, inside the transaction that erases; what was read before may be out of date.
        var mark = (await db.DemoStates.FromSql($"""SELECT * FROM "DemoState" FOR UPDATE""").ToListAsync(ct))
            .SingleOrDefault()
            ?? throw new InvalidOperationException(
                "This database is not marked as a public demo (no DemoState row), so nothing was erased.");
        if (onlyIfDue && !IsDue(mark))
        {
            return false; // another instance did it meanwhile
        }

        await db.Database.ExecuteSqlRawAsync(TruncateSql, ct);
        db.TicketTypes.AddRange(DefaultTicketTypes.All());
        db.Auditoriums.AddRange(DemoHalls.All.Select(hall => hall.ToAuditorium()));
        mark.LastResetAt = clock.GetUtcNow();
        mark.SeedingPending = true;
        mark.HistoryPending = true;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        LogErased(logger);
        return true;
    }

    /// <summary>
    /// Seeds what a first start seeds, or tops it up. Seeding is pending afterwards unless all of it worked, so the timer
    /// completes it. Only while it was pending are missing seeded films and coupons added: at any other time a visitor
    /// removed or renamed them.
    /// </summary>
    private async Task<bool> SeedAsync(CancellationToken ct)
    {
        var pending = await ReadMarkAsync(ct) is { SeedingPending: true };
        await using var scope = scopes.CreateAsyncScope();
        var complete = await DatabaseInitializer.SeedDemoAsync(scope.ServiceProvider, ct, restoreMissing: pending);
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().DemoStates
            .ExecuteUpdateAsync(state => state.SetProperty(x => x.SeedingPending, !complete), ct);
        return complete;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Public demo erased; seeding it again")]
    private static partial void LogErased(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Erasing the public demo collided with a running request (attempt {Attempt}); trying again")]
    private static partial void LogEraseConflict(ILogger logger, int attempt);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "The public demo reset that was due at start failed; the API starts with the old data and retries within a minute")]
    private static partial void LogStartWithoutReset(ILogger logger, Exception exception);
}
