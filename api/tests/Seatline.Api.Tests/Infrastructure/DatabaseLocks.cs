using Microsoft.EntityFrameworkCore;

namespace Seatline.Api.Tests.Infrastructure;

/// <summary>Sees who waits for a database lock, so a race test can line requests up behind one it holds.</summary>
public static class DatabaseLocks
{
    /// <summary>
    /// Returns once <paramref name="waiters"/> sessions wait for the advisory lock <paramref name="key"/>. Fails when
    /// that never happens or when one of <paramref name="requests"/> finishes first, so without having waited.
    /// </summary>
    public static async Task WaitForAdvisoryWaitersAsync(
        this SeatlineApiFactory factory, long key, int waiters, params Task[] requests)
    {
        var ct = TestContext.Current.CancellationToken;
        for (var i = 0; ; i++)
        {
            // A bigint key is stored as two halves, with objsubid 1.
            var waiting = await factory.WithDbAsync(db => db.Database
                .SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM pg_locks
                    WHERE locktype = 'advisory' AND NOT granted AND objsubid = 1
                        AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                        AND ((classid::bigint << 32) | objid::bigint) = {key}
                    """)
                .SingleAsync(ct));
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
