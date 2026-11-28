using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Seatline.Api.Data;

public static class PostgresErrors
{
    public static bool IsUniqueViolation(DbUpdateException e) =>
        e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    public static bool IsExclusionViolation(DbUpdateException e) =>
        e.InnerException is PostgresException { SqlState: PostgresErrorCodes.ExclusionViolation };
}
