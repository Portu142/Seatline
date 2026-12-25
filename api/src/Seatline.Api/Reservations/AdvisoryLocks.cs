using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Data;

namespace Seatline.Api.Reservations;

/// <summary>
/// Transaction-scoped PostgreSQL advisory locks used to serialize hold changes. Keys are stable 64-bit hashes,
/// identical across processes, so several API instances agree on them. A hash collision only adds waiting.
/// </summary>
public static class AdvisoryLocks
{
    /// <summary>One hold change at a time per user and screening.</summary>
    public static long HoldOwner(Guid userId, Guid screeningId) => Key("hold-owner", userId, screeningId);

    /// <summary>One hold change at a time per seat of a screening.</summary>
    public static long Seat(Guid screeningId, Guid seatId) => Key("seat", screeningId, seatId);

    /// <summary>
    /// One payment decision at a time per hold, across all of that hold's orders (taken by the payment event handler
    /// after it locks the order row), so two orders of one hold can never both end up Paid.
    /// </summary>
    public static long HoldPayment(Guid holdId) => Key("hold-payment", holdId, Guid.Empty);

    /// <summary>
    /// One checkout at a time per coupon, so its active uses are counted and set aside without a race. Taken only by
    /// checkout, after the hold-owner lock and never while an order row is locked.
    /// </summary>
    public static long Coupon(Guid couponId) => Key("coupon", couponId, Guid.Empty);

    /// <summary>
    /// One screening creation at a time per auditorium, so the overlap pre-check runs against committed rows instead
    /// of concurrent inserts deadlocking on the exclusion constraint. A change to the hall takes it too, so nobody
    /// schedules in a hall that is changing.
    /// </summary>
    public static long AuditoriumSchedule(Guid auditoriumId) => Key("auditorium-schedule", auditoriumId, Guid.Empty);

    /// <summary>
    /// One change to any hall at a time, so the rules about all of them (the last active one, how many, their names) are
    /// decided on committed rows. Taken before <see cref="AuditoriumSchedule"/> and before any row or table lock.
    /// Creating a screening does not take it.
    /// </summary>
    public static long HallChanges() => Key("hall-changes", Guid.Empty, Guid.Empty);

    /// <summary>
    /// One sending of an offline scan at a time, so two that carry the same id cannot both find it unused. Taken before
    /// any row lock, on a connection that locks nothing else.
    /// </summary>
    public static long OfflineScan(Guid scanId) => Key("offline-scan", scanId, Guid.Empty);

    /// <summary>One startup backfill of tickets and confirmation emails at a time, across API instances.</summary>
    public static long TicketBackfill() => Key("ticket-backfill", Guid.Empty, Guid.Empty);

    /// <summary>One account change at a time, so the actor reread under it cannot be out of date.</summary>
    public static long StaffChanges() => Key("staff-changes", Guid.Empty, Guid.Empty);

    /// <summary>One reset of the public demo at a time, across API instances.</summary>
    public static long DemoReset() => Key("demo-reset", Guid.Empty, Guid.Empty);

    /// <summary>Waits for the lock; it is released when the current transaction ends.</summary>
    public static async Task AcquireAsync(AppDbContext db, long key, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({key})", ct);

    private static long Key(string domain, Guid a, Guid b) =>
        BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"{domain}:{a:N}:{b:N}")));
}
