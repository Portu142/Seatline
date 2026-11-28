using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Seatline.Api.Data;

public static class PostgresErrors
{
    public static bool IsUniqueViolation(DbUpdateException e) =>
        e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    public static bool IsExclusionViolation(DbUpdateException e) =>
        e.InnerException is PostgresException { SqlState: PostgresErrorCodes.ExclusionViolation };

    /// <summary>
    /// Deadlock or serialization failure anywhere in the exception chain (EF's execution strategy may wrap it
    /// in an InvalidOperationException). Safe to retry the whole transaction.
    /// </summary>
    public static bool IsRetryableConflict(Exception e)
    {
        for (var current = e; current is not null; current = current.InnerException)
        {
            if (current is PostgresException
                {
                    SqlState: PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure,
                })
            {
                return true;
            }
        }

        return false;
    }
}
