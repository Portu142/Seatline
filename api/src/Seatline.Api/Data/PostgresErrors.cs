using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Seatline.Api.Data;

public static class PostgresErrors
{
    public static bool IsUniqueViolation(DbUpdateException e) =>
        e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    /// <summary>A violation of that index, from a save or from a statement run on its own.</summary>
    public static bool IsUniqueViolationOf(Exception e, string index) =>
        (e as PostgresException ?? e.InnerException) is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
        } violation && violation.ConstraintName == index;

    /// <summary>A foreign key violation, from a save or from a statement run on its own.</summary>
    public static bool IsForeignKeyViolation(Exception e) =>
        (e as PostgresException ?? e.InnerException) is PostgresException
        {
            SqlState: PostgresErrorCodes.ForeignKeyViolation,
        };

    public static bool IsExclusionViolation(DbUpdateException e) =>
        e.InnerException is PostgresException { SqlState: PostgresErrorCodes.ExclusionViolation };

    /// <summary>
    /// Deadlock or serialization failure anywhere in the exception chain (EF's execution strategy may wrap it
    /// in an InvalidOperationException). Safe to retry the whole transaction.
    /// </summary>
    public static bool IsRetryableConflict(Exception e) =>
        HasState(e, PostgresErrorCodes.DeadlockDetected, PostgresErrorCodes.SerializationFailure);

    /// <summary>Something else kept a row locked for longer than <c>lock_timeout</c>.</summary>
    public static bool IsLockTimeout(Exception e) => HasState(e, PostgresErrorCodes.LockNotAvailable);

    private static bool HasState(Exception e, params ReadOnlySpan<string> states)
    {
        for (var current = e; current is not null; current = current.InnerException)
        {
            if (current is PostgresException postgres && states.Contains(postgres.SqlState))
            {
                return true;
            }
        }

        return false;
    }
}
