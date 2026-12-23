using Microsoft.EntityFrameworkCore;
using Seatline.Api.Data;

namespace Seatline.Api.Tests.Infrastructure;

/// <summary>Sees who waits for a database lock, so a race test can line requests up behind one it holds.</summary>
public static class DatabaseLocks
{
    /// <summary>
    /// Returns once <paramref name="waiters"/> sessions wait for the advisory lock <paramref name="key"/>. Fails when
    /// that never happens or when one of <paramref name="requests"/> finishes first, so without having waited.
    /// </summary>
    public static Task WaitForAdvisoryWaitersAsync(
        this SeatlineApiFactory factory, long key, int waiters, params Task[] requests) =>
        factory.WithDbAsync(db => WaitForAdvisoryWaitersAsync(db, key, waiters, requests));

    /// <summary>The same, in the database of <paramref name="db"/>.</summary>
    public static Task WaitForAdvisoryWaitersAsync(AppDbContext db, long key, int waiters, params Task[] requests) =>
        // A bigint key is stored as two halves, with objsubid 1.
        WaitForAsync(
            db,
            $"""
            SELECT count(*)::int AS "Value" FROM pg_locks
            WHERE locktype = 'advisory' AND NOT granted AND objsubid = 1
                AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                AND ((classid::bigint << 32) | objid::bigint) = {key}
            """,
            waiters,
            requests);

    /// <summary>Returns once a session waits for something that the open transaction of <paramref name="holder"/> holds.</summary>
    public static async Task WaitUntilBlockedByAsync(this SeatlineApiFactory factory, AppDbContext holder, Task request)
    {
        var pid = await holder.Database.SqlQuery<int>($"""SELECT pg_backend_pid() AS "Value" """)
            .SingleAsync(TestContext.Current.CancellationToken);
        await factory.WithDbAsync(db => WaitForAsync(
            db,
            $"""SELECT count(*)::int AS "Value" FROM pg_stat_activity WHERE {pid} = ANY(pg_blocking_pids(pid))""",
            1,
            request));
    }

    private static async Task WaitForAsync(AppDbContext db, FormattableString count, int waiters, params Task[] requests)
    {
        var ct = TestContext.Current.CancellationToken;
        for (var i = 0; ; i++)
        {
            var waiting = await db.Database.SqlQuery<int>(count).SingleAsync(ct);
            if (waiting == waiters)
            {
                return;
            }

            Assert.False(requests.Any(r => r.IsCompleted), "A request finished without waiting for the lock.");
            Assert.True(i < 500, $"{waiting} of {waiters} requests waited for the lock.");
            await Task.Delay(20, ct);
        }
    }
}
